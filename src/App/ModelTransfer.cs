using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal record RelocationEntry(string SourcePath,string TargetPath,string BackupPath,string Platform,string Name,
        int FileCount,long TotalBytes,string ManifestSha256,string Stage,DateTime Utc);
    readonly HistoryFile<RelocationEntry> aiRelocationLog=new(AppSettings.AppDataDirectory(Workflow.Local),"ai-relocations.json");

    internal static bool Transferable(AiRadarItem x)=>x is {Kind:"model",Expected:{HasIdentity:true},Reviewable:true,
        IsDirectory:false,Linked:false,CloudOnly:false,ExternalLink:false,SharedBlobCount:0,OtherModelRefs:0,Blocks.Length:<128,
        OllamaBlobs.Length:0,SizeBytes:>0}&&x.Path==x.Expected.Path&&x.SizeBytes==x.Expected.Length+x.Blocks.Sum(b=>b.Length)&&
        (x.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)||x.Path.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))&&
        x.Blocks.All(b=>b.HasIdentity&&!b.CloudOnly&&!b.Directory&&Path.GetDirectoryName(b.Path)==Path.GetDirectoryName(x.Path)&&
            (Path.GetExtension(b.Path).Equals(Path.GetExtension(x.Path),StringComparison.OrdinalIgnoreCase)||b.Path.EndsWith(".index.json",StringComparison.OrdinalIgnoreCase)))&&
        !x.Platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase)&&!x.Platform.Contains("Hugging",StringComparison.OrdinalIgnoreCase)&&
        !x.Path.Split('\\').Any(s=>new[]{"blobs","snapshots",".ollama","huggingface"}.Contains(s,StringComparer.OrdinalIgnoreCase));

    internal static bool Relocatable(AiRadarItem x)=>x is {Kind:"model",Reviewable:true,IsDirectory:true,Linked:false,
        CloudOnly:false,ExternalLink:false,SharedBlobCount:0,OtherModelRefs:0,OllamaBlobs.Length:0,SizeBytes:>0}&&
        !string.IsNullOrWhiteSpace(x.Path)&&
        !x.Platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase)&&
        !x.Platform.Contains("Docker",StringComparison.OrdinalIgnoreCase)&&
        FileGuard.SupportsJunction(x.Path)&&FileGuard.SafeDirectory(x.Path);

    static bool IsSubPath(string candidate,string parent){
        string a=FileGuard.NormalizePath(candidate).TrimEnd('\\')+"\\";
        string b=FileGuard.NormalizePath(parent).TrimEnd('\\')+"\\";
        return a.StartsWith(b,StringComparison.OrdinalIgnoreCase);
    }

    static List<(string Relative,ScanEntry Entry)> EnumerateRelocationFiles(string rootDir,CancellationToken token){
        const int MaxFiles=4096;
        const int MaxDepth=16;
        var list=new List<(string Relative,ScanEntry Entry)>();
        var stack=new Stack<(string Dir,int Depth)>();
        string cleanRoot=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(rootDir));
        stack.Push((cleanRoot,0));
        while(stack.Count>0){
            token.ThrowIfCancellationRequested();
            var (dir,depth)=stack.Pop();
            if(depth>MaxDepth)throw new IOException("relocationDepthExceeded");
            if(!FileGuard.SafeDirectory(dir))throw new IOException("relocationUnsafeDirectory");
            string nativeDir=FileGuard.NativePath(dir);
            foreach(var sub in Directory.EnumerateDirectories(nativeDir)){
                token.ThrowIfCancellationRequested();
                var attr=File.GetAttributes(sub);
                if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("relocationNestedReparse");
                stack.Push((FileGuard.StripExtendedPrefix(sub),depth+1));
            }
            foreach(var file in Directory.EnumerateFiles(nativeDir)){
                token.ThrowIfCancellationRequested();
                if(list.Count>=MaxFiles)throw new IOException("relocationFileLimit");
                var entry=FileGuard.Capture(FileGuard.StripExtendedPrefix(file),false,true);
                if(!entry.HasIdentity||entry.CloudOnly)
                    throw new IOException("relocationUnsafeFile");
                string rel=Path.GetRelativePath(cleanRoot,FileGuard.StripExtendedPrefix(entry.Path));
                list.Add((rel,entry));
            }
        }
        list.Sort((a,b)=>StringComparer.Ordinal.Compare(a.Relative,b.Relative));
        return list;
    }

    static string ComputeManifestHash(IEnumerable<(string Relative,long Length,string Sha256)> items){
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var (rel,len,hash) in items.OrderBy(x=>x.Relative,StringComparer.Ordinal)){
            byte[] line=System.Text.Encoding.UTF8.GetBytes($"{rel}|{len}|{hash}\n");
            sha.AppendData(line);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    internal static bool VerifyDirectoryManifest(string rootDir,string expectedManifestSha256,int expectedFiles,CancellationToken token){
        if(!FileGuard.SafeDirectory(rootDir))return false;
        try{
            var files=EnumerateRelocationFiles(rootDir,token);
            if(files.Count!=expectedFiles)return false;
            var hashes=new List<(string Relative,long Length,string Sha256)>(files.Count);
            byte[] buf=new byte[131072];
            foreach(var (rel,entry) in files){
                token.ThrowIfCancellationRequested();
                using var opened=FileGuard.OpenVerifiedRead(entry,true,true);
                using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                int n;
                while((n=opened.Stream.Read(buf))>0){token.ThrowIfCancellationRequested();sha.AppendData(buf,0,n);}
                hashes.Add((rel,entry.Length,Convert.ToBase64String(sha.GetHashAndReset())));
            }
            return string.Equals(ComputeManifestHash(hashes),expectedManifestSha256,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }

    static string CopyDirectoryVerified(string sourceDir,string stagingDir,List<(string Relative,ScanEntry Entry)> files,
        long totalBytes,CancellationToken token,IProgress<object> progress){
        Directory.CreateDirectory(FileGuard.NativePath(stagingDir));
        var manifest=new List<(string Relative,long Length,string Sha256)>(files.Count);
        byte[] buffer=new byte[131072];
        long done=0,start=Environment.TickCount64,last=start;
        foreach(var (rel,entry) in files){
            token.ThrowIfCancellationRequested();
            string dstPath=Path.Combine(stagingDir,rel);
            string dstParent=Path.GetDirectoryName(dstPath);
            if(!string.IsNullOrEmpty(dstParent))Directory.CreateDirectory(FileGuard.NativePath(dstParent));
            using var source=FileGuard.OpenVerifiedRead(entry,true,true);
            if(entry.Links!=1||entry.Streams!=StreamState.DefaultOnly)throw new IOException("relocationUnsafeFile");
            bool hasMeta=FileGuard.TryGetBasicInfo(source.Stream.SafeFileHandle,out var srcMeta);
            using var handle=FileGuard.CreateExclusiveNewFile(dstPath);
            using var output=new FileStream(handle,FileAccess.ReadWrite,1);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            string Read(Stream input,Stream target){
                int n;
                while((n=input.Read(buffer))>0){
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer,0,n);
                    target?.Write(buffer,0,n);
                    done+=n;
                    long now=Environment.TickCount64;
                    if(now-last>=180){
                        last=now;
                        double speed=Math.Max(1d,done*1000d/Math.Max(1L,now-start));
                        progress?.Report(new JObj {["done"]=done,["total"]=totalBytes*2,["speed"]=speed,["eta"]=Math.Ceiling((totalBytes*2-done)/speed),["verify"]=target==null});
                    }
                }
                return Convert.ToBase64String(hash.GetHashAndReset());
            }
            string digest=Read(source.Stream,output);
            output.Flush(true);
            output.Position=0;
            if(output.Length!=entry.Length||Read(output,null)!=digest)throw new IOException("relocationVerifyMismatch");
            if(hasMeta)FileGuard.TryApplyBasicInfo(output.SafeFileHandle,srcMeta,includeReadOnly:false);
            manifest.Add((rel,entry.Length,digest));
        }
        return ComputeManifestHash(manifest);
    }

    internal static (string Id,RelocationEntry Entry) RelocateDirectory(string sourceDir,string destinationParent,string platform,string name,
        long freeBytes,bool createJunction,HistoryFile<RelocationEntry> journal,CancellationToken token,
        string[] protectedRoots=null,IProgress<object> progress=null,bool keepBackup=false){
        sourceDir=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(sourceDir)).TrimEnd('\\');
        destinationParent=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(destinationParent)).TrimEnd('\\');
        ValidateFolder(sourceDir,protectedRoots);
        ValidateFolder(destinationParent,protectedRoots);
        if(IsSubPath(destinationParent,sourceDir)||IsSubPath(sourceDir,destinationParent))throw new IOException("relocationOverlap");
        if(createJunction&&!FileGuard.SupportsJunction(sourceDir))throw new IOException("junctionUnsupportedFilesystem");

        var files=EnumerateRelocationFiles(sourceDir,token);
        long totalBytes=files.Sum(f=>f.Entry.Length);
        if(files.Count==0||totalBytes<=0||totalBytes>freeBytes)throw new IOException("relocationSpaceOrEmpty");

        string folderName=Path.GetFileName(sourceDir);
        if(string.IsNullOrWhiteSpace(folderName))throw new IOException("relocationInvalidName");
        string targetDir=Path.Combine(destinationParent,folderName);
        if(FileGuard.PathExists(targetDir))throw new IOException("relocationTargetExists");

        string id=Guid.NewGuid().ToString("N");
        string stagingDir=targetDir+"."+id+".staging";
        string backupDir=sourceDir+"."+id+".orig";
        string nativeSource=FileGuard.NativePath(sourceDir);
        string nativeTarget=FileGuard.NativePath(targetDir);
        string nativeStaging=FileGuard.NativePath(stagingDir);
        string nativeBackup=FileGuard.NativePath(backupDir);
        bool movedToTarget=false,renamedSource=false,junctionCreated=false;
        try{
            string manifest=CopyDirectoryVerified(sourceDir,stagingDir,files,totalBytes,token,progress);
            token.ThrowIfCancellationRequested();
            if(!VerifyDirectoryManifest(stagingDir,manifest,files.Count,token))throw new IOException("relocationManifestFailed");

            var entry=new RelocationEntry(sourceDir,targetDir,backupDir,platform,name,files.Count,totalBytes,manifest,"verified",DateTime.UtcNow);
            if(createJunction){
                var log=journal.Load();
                log[id]=entry;
                journal.Save(log);
            }

            Directory.Move(nativeStaging,nativeTarget);
            movedToTarget=true;

            if(createJunction){
                Directory.Move(nativeSource,nativeBackup);
                renamedSource=true;
                FileGuard.CreateJunction(sourceDir,targetDir);
                junctionCreated=true;
                if(!FileGuard.TryReadJunctionTarget(sourceDir,out var resolved)||
                   !string.Equals(FileGuard.StripExtendedPrefix(resolved).TrimEnd('\\'),targetDir,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("junctionVerifyFailed");
                entry=entry with {BackupPath=backupDir,Stage="linked"};
                var log=journal.Load();
                log[id]=entry;
                journal.Save(log);

                if(!keepBackup){
                    if(!VerifyDirectoryManifest(targetDir,manifest,files.Count,token))throw new IOException("relocationTargetVerifyFailed");
                    Directory.Delete(nativeBackup,true);
                    entry=entry with {BackupPath=null,Stage="committed"};
                    log=journal.Load();
                    log[id]=entry;
                    journal.Save(log);
                }
            }
            return (id,entry);
        }catch{
            if(junctionCreated){try{FileGuard.DeleteJunction(sourceDir);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}}
            if(renamedSource&&Directory.Exists(nativeBackup)&&!FileGuard.PathExists(sourceDir)){
                try{Directory.Move(nativeBackup,nativeSource);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            }
            if(movedToTarget&&Directory.Exists(nativeTarget)){try{Directory.Delete(nativeTarget,true);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}}
            if(Directory.Exists(nativeStaging)){try{Directory.Delete(nativeStaging,true);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}}
            if(createJunction){
                try{var log=journal.Load();if(log.Remove(id))journal.Save(log);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            }
            throw;
        }
    }

    internal static string RollbackRelocation(string id,HistoryFile<RelocationEntry> journal,CancellationToken token,
        string[] protectedRoots=null,IProgress<object> progress=null){
        var log=journal.Load();
        if(!log.TryGetValue(id,out var entry))return "missing";
        string cleanSource=FileGuard.StripExtendedPrefix(entry.SourcePath).TrimEnd('\\');
        string cleanTarget=FileGuard.StripExtendedPrefix(entry.TargetPath).TrimEnd('\\');
        string nativeSource=FileGuard.NativePath(cleanSource);
        string nativeTarget=FileGuard.NativePath(cleanTarget);
        bool junctionMatches=FileGuard.TryReadJunctionTarget(cleanSource,out var resolved)&&
           string.Equals(FileGuard.StripExtendedPrefix(resolved).TrimEnd('\\'),cleanTarget,StringComparison.OrdinalIgnoreCase);

        // Crash-recovery / fast path: untouched backup still exists on source volume.
        if(!string.IsNullOrEmpty(entry.BackupPath)){
            string nativeBackup=FileGuard.NativePath(entry.BackupPath);
            if(Directory.Exists(nativeBackup)&&VerifyDirectoryManifest(entry.BackupPath,entry.ManifestSha256,entry.FileCount,token)){
                if(junctionMatches)FileGuard.DeleteJunction(cleanSource);
                else if(FileGuard.PathExists(cleanSource))return "conflict";
                Directory.Move(nativeBackup,nativeSource);
                try{if(Directory.Exists(nativeTarget))Directory.Delete(nativeTarget,true);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
                log.Remove(id);
                journal.Save(log);
                return "ok";
            }
        }
        if(!junctionMatches)return "conflict";

        // Committed path: verify target manifest, stream-copy back, re-verify, then swap junction.
        if(!VerifyDirectoryManifest(cleanTarget,entry.ManifestSha256,entry.FileCount,token))return "conflict";
        string sourceParent=Path.GetDirectoryName(cleanSource);
        ValidateFolder(sourceParent,protectedRoots);
        long free=new DriveInfo(Path.GetPathRoot(sourceParent)).AvailableFreeSpace;
        if(free<entry.TotalBytes)return "space";
        var files=EnumerateRelocationFiles(cleanTarget,token);
        string restoreDir=cleanSource+"."+id+".restore";
        string nativeRestore=FileGuard.NativePath(restoreDir);
        try{
            string manifest=CopyDirectoryVerified(cleanTarget,restoreDir,files,entry.TotalBytes,token,progress);
            if(!string.Equals(manifest,entry.ManifestSha256,StringComparison.OrdinalIgnoreCase)||
               !VerifyDirectoryManifest(restoreDir,entry.ManifestSha256,entry.FileCount,token))
                return "conflict";
            FileGuard.DeleteJunction(cleanSource);
            try{
                Directory.Move(nativeRestore,nativeSource);
            }catch{
                // Restore junction immediately if move failed so user never loses access.
                try{FileGuard.CreateJunction(cleanSource,cleanTarget);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
                throw;
            }
            try{if(Directory.Exists(nativeTarget))Directory.Delete(nativeTarget,true);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            log.Remove(id);
            journal.Save(log);
            return "ok";
        }catch{
            if(Directory.Exists(nativeRestore)){try{Directory.Delete(nativeRestore,true);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}}
            throw;
        }
    }

    internal static string VerifiedCopy(ScanEntry entry,string folder,long free,CancellationToken token,string[] roots=null){
        return VerifiedSet([entry],folder,free,token,roots,null);
    }
    internal static string VerifiedSet(ScanEntry[] entries,string folder,long free,CancellationToken token,string[] roots,IProgress<object> progress){
        ValidateFolder(folder,roots);
        long total=entries.Sum(x=>x.Length);
        if(entries.Length is <1 or >128||total>free||entries.Any(x=>x.Length<=0))throw new IOException();
        using var lease=FileGuard.HoldDirectory(folder);
        var pending=new List<(FileStream Stream,string Destination)>();
        long done=0,start=Environment.TickCount64,last=start;
        string digest=null;
        try{
            byte[] buffer=new byte[131072];
            foreach(var entry in entries){
                token.ThrowIfCancellationRequested();
                using var source=FileGuard.OpenVerifiedRead(entry,true,true);
                if(entry.Links!=1||entry.Streams!=StreamState.DefaultOnly)throw new IOException();
                var handle=FileGuard.CreateExclusiveNewFile(Path.Combine(folder,Guid.NewGuid().ToString("N")+".partial"));
                var output=new FileStream(handle,FileAccess.ReadWrite,1);
                pending.Add((output,Path.Combine(folder,Path.GetFileName(entry.Path))));
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                string Read(Stream input,Stream target){
                    int n;
                    while((n=input.Read(buffer))>0){
                        token.ThrowIfCancellationRequested();
                        hash.AppendData(buffer,0,n);
                        target?.Write(buffer,0,n);
                        done+=n;
                        long now=Environment.TickCount64;
                        if(now-last>=180){
                            last=now;
                            double speed=done*1000d/(now-start);
                            progress?.Report(new JObj {["done"]=done,["total"]=total*2,["speed"]=speed,["eta"]=Math.Ceiling((total*2-done)/speed),["verify"]=target==null});
                        }
                    }
                    return Convert.ToBase64String(hash.GetHashAndReset());
                }
                digest=Read(source.Stream,output);
                output.Flush(true);
                output.Position=0;
                if(output.Length!=entry.Length||Read(output,null)!=digest)throw new IOException();
            }
            foreach(var file in pending){
                token.ThrowIfCancellationRequested();
                FileGuard.PublishNew(file.Stream.SafeFileHandle,file.Destination);
            }
            return digest;
        }catch{
            foreach(var file in pending){
                try{FileGuard.DeleteOpenHandle(file.Stream.SafeFileHandle);}
                catch(System.ComponentModel.Win32Exception error){System.Diagnostics.Debug.WriteLine(error.NativeErrorCode);}
            }
            throw;
        }finally{foreach(var file in pending)file.Stream.Dispose();}
    }

    async Task<object> Transfer(Request req,CancellationToken token){
        if(prefs.Privacy||req.Data.GetProperty("scanId").GetGuid()!=aiScanId||Environment.TickCount64>=aiScanExpiry||
            !aiItems.TryGetValue(req.Data.GetProperty("id").GetGuid(),out var x)||!Transferable(x))throw new InvalidOperationException();
        var folder=PickRoot()??throw new OperationCanceledException();
        ValidateFolder(folder);
        var dest=Path.Combine(folder,Path.GetFileName(x.Path));
        var free=new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace;
        ScanEntry[] entries=[x.Expected,..x.Blocks];
        if(free<x.SizeBytes||entries.Any(b=>FileGuard.PathExists(Path.Combine(folder,Path.GetFileName(b.Path)))))throw new IOException();
        if(!Ask($"{L.T("Copy")} · {x.SizeBytes:N0} B\n{string.Join("\n",entries.Select(b=>b.Path))}\n→ {folder}\n{L.T("Free space")} · {free:N0} B\n{L.T(entries.Length>1?"Copy only. All source files stay in place.":"Keep the original until the copy passes SHA-256 verification.")}"))throw new OperationCanceledException();
        var meter=new Progress<object>(v=>Notify("ai.copy",v,req.Id));
        var digest=await Task.Run(()=>VerifiedSet(entries,folder,free,token,null,meter),token);
        auditLog.Append("ai",entries.Length,0,"ok",false,"copy");
        bool moved=false;
        if(entries.Length==1&&Ask($"{L.T("Verified copy")}\n{dest}\nSHA-256 {Convert.ToHexString(Convert.FromBase64String(digest))}\n{x.Path} → {L.T("Quarantine")}\n{L.T("Move to quarantine?")}")){
            await Task.Run(()=>{
                using var proof=FileGuard.OpenRegularRead(dest);
                if(Convert.ToBase64String(SHA256.HashData(proof.Stream))!=digest)throw new IOException();
                var rules=new Exclusions(Workflow.Local,home);
                if(rules.State!=ExclusionStorageState.Ready||rules.Matches(x.Path))throw new IOException();
                QuarantineStore.Default().QuarantineFile(x.Expected,digest,QuarantineKind.AiModel,token);
            },token);
            moved=true;
            ClearAiScan();
            auditLog.Append("ai",1,x.SizeBytes,"ok",true,"transfer");
        }
        return new JObj {["moved"]=moved};
    }

    async Task<object> Relocate(Request req,CancellationToken token){
        if(prefs.Privacy||req.Data.GetProperty("scanId").GetGuid()!=aiScanId||Environment.TickCount64>=aiScanExpiry||
            !aiItems.TryGetValue(req.Data.GetProperty("id").GetGuid(),out var x)||!Relocatable(x))throw new InvalidOperationException();
        bool junction=req.Data.GetProperty("junction").GetBoolean();
        var folder=PickRoot()??throw new OperationCanceledException();
        ValidateFolder(folder);
        var free=new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace;
        if(free<x.SizeBytes)throw new IOException();
        string prompt=$"{L.T(junction?"Relocate with junction":"Copy")} · {x.SizeBytes:N0} B\n{x.Path}\n→ {Path.Combine(folder,Path.GetFileName(x.Path.TrimEnd('\\')))}\n{L.T("Free space")} · {free:N0} B\n{L.T(junction?"Creates a verified NTFS/ReFS directory junction with a rollback journal. Original is removed only after SHA-256 verification.":"Copy only. All source files stay in place.")}";
        if(!Ask(prompt))throw new OperationCanceledException();
        var meter=new Progress<object>(v=>Notify("ai.copy",v,req.Id));
        var (relocId,entry)=await Task.Run(()=>RelocateDirectory(x.Path,folder,x.Platform,x.Name,free,junction,aiRelocationLog,token,null,meter),token);
        if(junction)ClearAiScan();
        auditLog.Append("ai",entry.FileCount,junction?entry.TotalBytes:0,"ok",junction,junction?"junction":"copy-dir",junction?AuditLogStore.Link("reloc",relocId):null);
        return new JObj {["id"]=relocId,["junction"]=junction,["files"]=entry.FileCount,["bytes"]=entry.TotalBytes,["sha256"]=entry.ManifestSha256};
    }

    internal record StorageRelocationPlan(
        string Platform,string SourceRoot,string TargetPath,string EnvVarName,string EnvCommand,
        int Files,long TotalBytes,long FreeBytes,bool EnoughSpace,bool JunctionSupported,bool Busy);

    internal static StorageRelocationPlan PlanStorageRelocation(string platform,string sourceRoot,string targetParent,
        long freeBytes,bool busy,CancellationToken token,string[] protectedRoots=null){
        sourceRoot=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(sourceRoot)).TrimEnd('\\');
        targetParent=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(targetParent)).TrimEnd('\\');
        ValidateFolder(sourceRoot,protectedRoots);
        ValidateFolder(targetParent,protectedRoots);
        if(IsSubPath(targetParent,sourceRoot)||IsSubPath(sourceRoot,targetParent))throw new IOException("relocationOverlap");
        var totals=new ScanTotals();
        int files=0;
        long bytes=0;
        foreach(var item in FastScanner.Walk(sourceRoot,totals,token,false,false,DateTime.MinValue,false)){
            if(!item.Directory){files++;bytes+=item.Length;}
        }
        bool isOllama=platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase);
        string envVar=isOllama?"OLLAMA_MODELS":"HF_HOME";
        string folderName=isOllama?"ollama-models":"huggingface-cache";
        string targetPath=Path.Combine(targetParent,folderName);
        string envCommand=$"setx {envVar} \"{targetPath}\"";
        return new(platform,sourceRoot,targetPath,envVar,envCommand,files,bytes,freeBytes,
            freeBytes>=bytes&&bytes>0,FileGuard.SupportsJunction(sourceRoot),busy);
    }

    async Task<object> PlanStoreReloc(Request req,CancellationToken token){
        if(prefs.Privacy||req.Data.GetProperty("scanId").GetGuid()!=aiScanId||Environment.TickCount64>=aiScanExpiry||lastAi==null)
            throw new InvalidOperationException();
        string store=req.Data.GetProperty("store").GetString();
        string rootPath=store switch{
            "ollama"=>lastAi.OllamaAudit?.RootPath??lastAi.Locations.FirstOrDefault(l=>l.Platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase)&&l.Status=="Found")?.Path,
            "hf"=>lastAi.Locations.FirstOrDefault(l=>l.Platform.Contains("Hugging",StringComparison.OrdinalIgnoreCase)&&l.Status=="Found")?.Path,
            _=>throw new FormatException()
        };
        if(string.IsNullOrWhiteSpace(rootPath))throw new InvalidOperationException();
        var targetParent=PickRoot()??throw new OperationCanceledException();
        var free=new DriveInfo(Path.GetPathRoot(targetParent)).AvailableFreeSpace;
        bool busy=AiRadar.IsPlatformBusy(store=="ollama"?"Ollama":"HuggingFace",lastAi.ActiveProcesses);
        var plan=await Task.Run(()=>PlanStorageRelocation(store=="ollama"?"Ollama":"HuggingFace",rootPath,targetParent,free,busy,token),token);
        return new JObj {
            ["platform"]=plan.Platform,["sourceRoot"]=plan.SourceRoot,["targetPath"]=plan.TargetPath,
            ["envVar"]=plan.EnvVarName,["envCommand"]=plan.EnvCommand,["files"]=plan.Files,
            ["totalBytes"]=plan.TotalBytes,["freeBytes"]=plan.FreeBytes,["enoughSpace"]=plan.EnoughSpace,
            ["junctionSupported"]=plan.JunctionSupported,["busy"]=plan.Busy
        };
    }

    async Task<object> RollbackReloc(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        string id=req.Data.GetProperty("id").GetString();
        var log=aiRelocationLog.Load();
        if(!log.TryGetValue(id,out var entry))return new JObj {["status"]="missing"};
        if(!Ask($"{L.T("Rollback relocation")} · {entry.Name}\n{entry.TargetPath}\n→ {entry.SourcePath}\n{L.T("Restores verified files and removes the directory junction.")}"))
            throw new OperationCanceledException();
        var meter=new Progress<object>(v=>Notify("ai.copy",v,req.Id));
        string status=await Task.Run(()=>RollbackRelocation(id,aiRelocationLog,token,null,meter),token);
        if(status=="ok")ClearAiScan();
        auditLog.Append("undo",entry.FileCount,0,status,status=="ok","reloc");
        return new JObj {["status"]=status};
    }
}
