using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal static bool Transferable(AiRadarItem x)=>x is {Kind:"model",Expected:{HasIdentity:true},Reviewable:true,
        IsDirectory:false,Linked:false,CloudOnly:false,ExternalLink:false,SharedBlobCount:0,OtherModelRefs:0,Blocks.Length:<128,
        OllamaBlobs.Length:0,SizeBytes:>0}&&x.Path==x.Expected.Path&&x.SizeBytes==x.Expected.Length+x.Blocks.Sum(b=>b.Length)&&
        (x.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)||x.Path.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))&&
        x.Blocks.All(b=>b.HasIdentity&&!b.CloudOnly&&!b.Directory&&Path.GetDirectoryName(b.Path)==Path.GetDirectoryName(x.Path)&&
            (Path.GetExtension(b.Path).Equals(Path.GetExtension(x.Path),StringComparison.OrdinalIgnoreCase)||b.Path.EndsWith(".index.json",StringComparison.OrdinalIgnoreCase)))&&
        !x.Platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase)&&!x.Platform.Contains("Hugging",StringComparison.OrdinalIgnoreCase)&&
        !x.Path.Split('\\').Any(s=>new[]{"blobs","snapshots",".ollama","huggingface"}.Contains(s,StringComparer.OrdinalIgnoreCase));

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
                            progress?.Report(new {done,total=total*2,speed,eta=Math.Ceiling((total*2-done)/speed),verify=target==null});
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
        return new {moved};
    }
}
