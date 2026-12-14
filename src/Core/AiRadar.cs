using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace CleanupStudio;

internal sealed class AiRadarOptions {
    internal string UserProfile {get;set;}
    internal string LocalAppData {get;set;}
    internal string AppData {get;set;}
    internal string OllamaModelsEnv {get;set;}
    internal string HfHomeEnv {get;set;}
    internal string[] CustomFolders {get;set;}=[];
    internal long MinModelBytes {get;set;}=10L*1024*1024;
    internal bool IncludeDefaultCaches {get;set;}=true;
    internal Func<string[]> ActiveProcessProvider {get;set;}
}

internal sealed class AiRadarItem {
    internal Guid Id {get;set;}=Guid.NewGuid();
    internal string Platform {get;set;}
    internal string Kind {get;set;}
    internal string Format {get;set;}
    internal string Name {get;set;}
    internal string Path {get;set;}
    internal long SizeBytes {get;set;}
    internal long UniqueBytes {get;set;}
    internal DateTime LastUsedUtc {get;set;}
    internal string DuplicateGroup {get;set;}
    internal string PrimaryWeightPath {get;set;}
    internal string OllamaRoot {get;set;}
    internal ScanEntry Expected;
    internal ScanEntry[] Blocks=[];
    internal string[] OllamaBlobs {get;set;}=[];
    internal int SharedBlobCount {get;set;}
    internal bool IsDirectory {get;set;}
    internal bool Busy {get;set;}
}

internal sealed record AiRadarIssue(string Platform,string Path,string Reason);

internal sealed record AiStorageRoot(string Platform,string Source,string Path,string Status,int Index);
internal sealed class AiRadarResult {
    internal List<AiStorageRoot> Locations {get;}=[];
    internal List<AiRadarItem> Items {get;set;}=new();
    internal List<AiRadarIssue> ErrorDetails {get;set;}=new();
    internal string[] ActiveProcesses {get;set;}=[];
    internal long TotalBytes {get;set;}
    internal long DuplicateBytes {get;set;}
    internal long Skipped {get;set;}
    internal long Errors {get;set;}
}

internal sealed record AiQuarantineOutcome(long FreedBytes,int QuarantinedCount,int PreservedSharedBlobs,int Skipped);

internal static class AiRadar {
    static readonly HashSet<string> ModelExtensions=new(StringComparer.OrdinalIgnoreCase){".gguf",".safetensors",".ckpt",".onnx"};
    static readonly HashSet<string> LmStudioExtensions=new(StringComparer.OrdinalIgnoreCase){".gguf",".safetensors",".onnx",".bin"};
    static readonly string[] EngineProcessMarkers=["ollama","llama-server","llama-cli","lm studio","lmstudio","comfyui"];

    internal static string[] DetectActiveProcesses(){
        var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try{
            foreach(var proc in Process.GetProcesses()){
                try{
                    string name=proc.ProcessName??"";
                    foreach(var marker in EngineProcessMarkers){
                        if(name.Contains(marker,StringComparison.OrdinalIgnoreCase))active.Add(name.ToLowerInvariant());
                    }
                }catch{}finally{proc.Dispose();}
            }
        }catch{}
        return active.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static bool IsPlatformBusy(string platform,string[] activeProcesses){
        if(activeProcesses==null||activeProcesses.Length==0)return false;
        if(platform=="Ollama")return activeProcesses.Any(p=>p.Contains("ollama",StringComparison.OrdinalIgnoreCase));
        if(platform is "GGUF / Models" or "LM Studio")return activeProcesses.Any(p=>
            p.Contains("llama-server",StringComparison.OrdinalIgnoreCase)||
            p.Contains("llama-cli",StringComparison.OrdinalIgnoreCase)||
            p.Contains("lm studio",StringComparison.OrdinalIgnoreCase)||
            p.Contains("lmstudio",StringComparison.OrdinalIgnoreCase)||
            p.Contains("comfyui",StringComparison.OrdinalIgnoreCase));
        return false;
    }

    internal static AiRadarResult ScanDefault(string[] customFolders,CancellationToken token){
        var options=new AiRadarOptions{
            UserProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            OllamaModelsEnv=Environment.GetEnvironmentVariable("OLLAMA_MODELS"),
            HfHomeEnv=Environment.GetEnvironmentVariable("HF_HOME"),
            CustomFolders=customFolders??[]
        };
        return Scan(options,token);
    }

    internal static AiRadarResult Scan(AiRadarOptions options,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var result=new AiRadarResult();
        result.ActiveProcesses=(options.ActiveProcessProvider??DetectActiveProcesses)();
        var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var ollamaRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hfRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lmRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modelRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool TryAddRoot(HashSet<string> set,string candidate,string source="Default",int index=-1,string cache=null){
            token.ThrowIfCancellationRequested();
            string platform=cache??(set==ollamaRoots?"Ollama":set==hfRoots?"Hugging Face":set==lmRoots?"LM Studio":"GGUF");
            string full=candidate,status="Unavailable";
            try{
                if(FileGuard.IsAbsoluteDrivePath(candidate)){
                    full=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(candidate)));
                    if(full.Length>3){
                        _=File.GetAttributes(full);
                        if(FileGuard.SafeDirectory(full)){
                            status=result.Locations.Any(r=>r.Status=="Active"&&
                                (full.Equals(r.Path,StringComparison.OrdinalIgnoreCase)||
                                 index>=0&&full.StartsWith(r.Path+"\\",StringComparison.OrdinalIgnoreCase)))?
                                "Covered by another folder":"Active";
                        }else status="Access denied";
                    }
                }
            }catch(UnauthorizedAccessException){status="Access denied";}
            catch(FileNotFoundException){status="Path not found";}
            catch(DirectoryNotFoundException){status="Path not found";}
            catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){}
            result.Locations.Add(new(platform,source,full,status,index));
            if(status!="Active"){
                if(status!="Covered by another folder"&&(source!="Default"||status!="Path not found"))result.Skipped++;
                return false;
            }
            set?.Add(full);
            return true;
        }

        // 1. Ollama
        if(!string.IsNullOrWhiteSpace(options.OllamaModelsEnv))TryAddRoot(ollamaRoots,options.OllamaModelsEnv,"Environment");
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(ollamaRoots,Path.Combine(options.UserProfile,".ollama","models"));
        foreach(var root in ollamaRoots)ScanOllama(root,result,seenPaths,token);

        // 2. HuggingFace Hub (models--* and .incomplete only; never datasets--* or configs)
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))TryAddRoot(hfRoots,Path.Combine(options.HfHomeEnv,"hub"),"Environment");
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(hfRoots,Path.Combine(options.UserProfile,".cache","huggingface","hub"));
        foreach(var root in hfRoots)ScanHuggingFace(root,result,seenPaths,token);

        // 3. LM Studio
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".cache","lm-studio","models"));
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".lmstudio","models"));
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))TryAddRoot(lmRoots,Path.Combine(options.LocalAppData,"LM-Studio","models"));
        foreach(var root in lmRoots)ScanWeightDirectory(root,"LM Studio",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);

        // 4. llama.cpp / GGUF / ComfyUI / Stable Diffusion + user custom folders
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"ComfyUI","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"stable-diffusion-webui","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"models"));
        }
        foreach(var (folder,index) in (options.CustomFolders??[]).Select((path,index)=>(path,index)).OrderBy(x=>x.path?.Length))
            TryAddRoot(modelRoots,folder,"Custom",index);
        foreach(var root in modelRoots)ScanWeightDirectory(root,"GGUF / Models",ModelExtensions,options.MinModelBytes,result,seenPaths,token);

        void Cache(string path,string platform,string label,AiRadarResult output,HashSet<string> seen,CancellationToken ct){
            if(TryAddRoot(null,path,cache:platform))ScanCacheDir(path,platform,label,output,seen,ct);
        }
        // 5. ML Caches (PyTorch, Triton, NVIDIA/CUDA ComputeCache, AI IDE caches)
        if(options.IncludeDefaultCaches){
            if(!string.IsNullOrWhiteSpace(options.UserProfile)){
                Cache(Path.Combine(options.UserProfile,".cache","torch"),"PyTorch","PyTorch Cache",result,seenPaths,token);
                Cache(Path.Combine(options.UserProfile,".triton","cache"),"Triton","Triton Kernel Cache",result,seenPaths,token);
            }
            if(!string.IsNullOrWhiteSpace(options.AppData)){
                Cache(Path.Combine(options.AppData,"NVIDIA","ComputeCache"),"CUDA Cache","NVIDIA ComputeCache",result,seenPaths,token);
                foreach(var ide in new[]{"Cursor","Windsurf","Antigravity"}){
                    foreach(var sub in new[]{"Cache","CachedData","Code Cache","GPUCache"}){
                        Cache(Path.Combine(options.AppData,ide,sub),ide,$"{ide} · {sub}",result,seenPaths,token);
                    }
                }
            }
            if(!string.IsNullOrWhiteSpace(options.LocalAppData)){
                Cache(Path.Combine(options.LocalAppData,"NVIDIA","ComputeCache"),"CUDA Cache","NVIDIA Local ComputeCache",result,seenPaths,token);
                Cache(Path.Combine(options.LocalAppData,"NVIDIA Corporation","NV_Cache"),"CUDA Cache","NVIDIA NV_Cache",result,seenPaths,token);
            }
        }

        // 6. Mark busy items and detect duplicate models (size + SHA-256)
        foreach(var item in result.Items)item.Busy=IsPlatformBusy(item.Platform,result.ActiveProcesses);
        DetectDuplicates(result,token);

        result.Items.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
        result.TotalBytes=result.Items.Sum(x=>x.UniqueBytes);
        return result;
    }

    static bool IsValidSha256Digest(string digest,out string blobFileName){
        blobFileName=null;
        if(string.IsNullOrEmpty(digest)||!digest.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))return false;
        string hex=digest.Substring(7);
        if(hex.Length!=64)return false;
        for(int i=0;i<hex.Length;i++){
            char c=hex[i];
            if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F')))return false;
        }
        blobFileName="sha256-"+hex.ToLowerInvariant();
        return true;
    }

    static bool TryParseOllamaManifest(string manifestPath,string blobsDir,out List<string> blobs){
        blobs=new List<string>();
        try{
            using var file=FileGuard.OpenRegularRead(manifestPath);
            if(file.Stream.Length<=0||file.Stream.Length>512*1024)return false;
            using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return false;
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Add(JsonElement obj){
                if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty("digest",out var digest)||
                   digest.ValueKind!=JsonValueKind.String||!IsValidSha256Digest(digest.GetString(),out var blob))return false;
                unique.Add(Path.Combine(blobsDir,blob));
                return true;
            }
            if(root.TryGetProperty("config",out var cfg)&&!Add(cfg))return false;
            if(!root.TryGetProperty("layers",out var layers)||layers.ValueKind!=JsonValueKind.Array)return false;
            foreach(var layer in layers.EnumerateArray())if(!Add(layer))return false;
            if(unique.Count==0)return false;
            blobs.AddRange(unique);
            return true;
        }catch{return false;}
    }

    static string FormatOllamaName(string manifestsDir,string manifestPath){
        string rel=manifestPath.Length>manifestsDir.Length?manifestPath.Substring(manifestsDir.Length).TrimStart('\\'):Path.GetFileName(manifestPath);
        var parts=rel.Split('\\',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length>=4)return parts[1].Equals("library",StringComparison.OrdinalIgnoreCase)?$"{parts[2]}:{parts[^1]}":$"{parts[1]}/{parts[2]}:{parts[^1]}";
        if(parts.Length>=2)return $"{parts[^2]}:{parts[^1]}";
        return rel;
    }

    static void RecordTotals(AiRadarResult result,string platform,ScanTotals totals){
        result.Skipped+=totals.Skipped;
        result.Errors+=totals.Errors;
        if(totals.Errors>0&&result.ErrorDetails.Count<50){
            if(totals.Details.Count>0){
                foreach(var detail in totals.Details){
                    if(result.ErrorDetails.Count>=50)break;
                    var parts=detail.Split(" · ",2,StringSplitOptions.None);
                    string p=parts.Length>0?parts[0]:"";
                    string reason=ClassifyError(parts.Length>1?parts[1]:"");
                    result.ErrorDetails.Add(new(platform,p,reason));
                }
            }else if(totals.FirstError!=null){
                result.ErrorDetails.Add(new(platform,"",ClassifyException(totals.FirstError)));
            }
        }
    }

    static string ClassifyException(Exception ex){
        if(ex is UnauthorizedAccessException)return "access-denied";
        if(ex is FileNotFoundException or DirectoryNotFoundException)return "not-found";
        if(ex is System.ComponentModel.Win32Exception w){
            if(w.NativeErrorCode==5)return "access-denied";
            if(w.NativeErrorCode is 2 or 3)return "not-found";
            if(w.NativeErrorCode is 32 or 33)return "in-use";
        }
        return "io-error";
    }

    static string ClassifyError(string raw){
        if(string.IsNullOrWhiteSpace(raw))return "io-error";
        string low=raw.ToLowerInvariant();
        if(low.Contains("denied")||low.Contains("отказано")||low.Contains("доступ")||low.Contains("unauthorized"))return "access-denied";
        if(low.Contains("used by another")||low.Contains("занят")||low.Contains("sharing"))return "in-use";
        if(low.Contains("not found")||low.Contains("не найден"))return "not-found";
        return "io-error";
    }

    static void ScanOllama(string root,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        string manifestsDir=Path.Combine(root,"manifests");
        string blobsDir=Path.Combine(root,"blobs");
        if(!Directory.Exists(manifestsDir)||!Directory.Exists(blobsDir))return;
        if(!FileGuard.SafeDirectory(manifestsDir)||!FileGuard.SafeDirectory(blobsDir)){result.Skipped++;return;}

        var totals=new ScanTotals();
        var manifestEntries=new List<ScanEntry>();
        foreach(var entry in FastScanner.Walk(manifestsDir,totals,token,false,false,DateTime.MinValue,false)){
            if(!entry.Directory)manifestEntries.Add(entry);
        }
        RecordTotals(result,"Ollama",totals);

        var parsed=new List<(ScanEntry entry,List<string> blobs)>();
        var refCounts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in manifestEntries){
            token.ThrowIfCancellationRequested();
            if(!TryParseOllamaManifest(entry.Path,blobsDir,out var blobs)){result.Skipped++;continue;}
            parsed.Add((entry,blobs));
            foreach(var b in blobs){
                refCounts[b]=refCounts.TryGetValue(b,out var n)?n+1:1;
            }
        }

        foreach(var (entry,blobs) in parsed){
            token.ThrowIfCancellationRequested();
            if(!seenPaths.Add(entry.Path))continue;
            long totalBytes=entry.Length;
            long uniqueBytes=entry.Length;
            int sharedCount=0;
            DateTime lastUsed=entry.Written;
            string largestBlob=null;
            long largestSize=-1;
            var existingBlobs=new List<string>();

            foreach(var blob in blobs){
                if(!File.Exists(blob))continue;
                try{
                    var attr=File.GetAttributes(blob);
                    if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0){result.Skipped++;continue;}
                    var fi=new FileInfo(blob);
                    long len=fi.Length;
                    totalBytes+=len;
                    if(refCounts.TryGetValue(blob,out var count)&&count>1)sharedCount++;
                    else uniqueBytes+=len;
                    if(fi.LastWriteTimeUtc>lastUsed)lastUsed=fi.LastWriteTimeUtc;
                    if(len>largestSize){largestSize=len;largestBlob=blob;}
                    existingBlobs.Add(blob);
                }catch(Exception ex){
                    result.Errors++;
                    if(result.ErrorDetails.Count<50)result.ErrorDetails.Add(new("Ollama",blob,ClassifyException(ex)));
                }
            }

            result.Items.Add(new AiRadarItem{
                Platform="Ollama",
                Kind="model",
                Format="ollama",
                Name=FormatOllamaName(manifestsDir,entry.Path),
                Expected=entry,Path=entry.Path,
                SizeBytes=totalBytes,
                UniqueBytes=uniqueBytes,
                LastUsedUtc=lastUsed,
                PrimaryWeightPath=largestBlob,
                OllamaRoot=root,
                Blocks=existingBlobs.Select(b=>FileGuard.Capture(b)).ToArray(),OllamaBlobs=existingBlobs.ToArray(),
                SharedBlobCount=sharedCount,
                IsDirectory=false
            });
        }
    }

    static void ScanHuggingFace(string hubRoot,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(!FileGuard.SafeDirectory(hubRoot)){result.Skipped++;return;}
        var topTotals=new ScanTotals();
        foreach(var dir in FastScanner.Walk(hubRoot,topTotals,token,true,false,DateTime.MinValue,true)){
            token.ThrowIfCancellationRequested();
            if(!dir.Directory)continue;
            // Strictly models--* only. Never touch datasets--*, spaces--*, or configs.
            if(!dir.Name.StartsWith("models--",StringComparison.OrdinalIgnoreCase))continue;
            if(!FileGuard.SafeDirectory(dir.Path)){result.Skipped++;continue;}
            if(!seenPaths.Add(dir.Path))continue;

            var innerTotals=new ScanTotals();
            long modelBytes=0;
            DateTime latest=dir.Written;
            string largestWeight=null;
            long largestWeightSize=-1;

            foreach(var item in FastScanner.Walk(dir.Path,innerTotals,token,false,false,DateTime.MinValue,false)){
                if(item.Directory)continue;
                if(item.Written>latest)latest=item.Written;
                if(item.Name.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase)){
                    if(seenPaths.Add(item.Path)){
                        result.Items.Add(new AiRadarItem{
                            Platform="HuggingFace",
                            Kind="incomplete",
                            Format="hf-incomplete",
                            Name=dir.Name.Substring(8).Replace("--","/")+" · "+item.Name,
                            Expected=item,Path=item.Path,
                            SizeBytes=item.Length,
                            UniqueBytes=item.Length,
                            LastUsedUtc=item.Written,
                            IsDirectory=false
                        });
                    }
                    continue;
                }
                modelBytes+=item.Length;
                string ext=Path.GetExtension(item.Name);
                if((ModelExtensions.Contains(ext)||item.Length>10*1024*1024)&&item.Length>largestWeightSize){
                    largestWeightSize=item.Length;
                    largestWeight=item.Path;
                }
            }
            RecordTotals(result,"HuggingFace",innerTotals);
            if(modelBytes>0){
                result.Items.Add(new AiRadarItem{
                    Platform="HuggingFace",
                    Kind="model",
                    Format="hf-model",
                    Name=dir.Name.Substring(8).Replace("--","/"),
                    Expected=dir,Path=dir.Path,
                    SizeBytes=modelBytes,
                    UniqueBytes=modelBytes,
                    LastUsedUtc=latest,
                    PrimaryWeightPath=largestWeight,
                    IsDirectory=true
                });
            }
        }
        RecordTotals(result,"HuggingFace",topTotals);
    }

    static void ScanWeightDirectory(string root,string platform,HashSet<string> allowedExtensions,long minBytes,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        var totals=new ScanTotals();
        foreach(var item in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue,false)){
            token.ThrowIfCancellationRequested();
            if(item.Directory)continue;
            string ext=Path.GetExtension(item.Name);
            if(!allowedExtensions.Contains(ext))continue;
            if(item.Length<minBytes)continue;
            if(!seenPaths.Add(item.Path))continue;
            result.Items.Add(new AiRadarItem{
                Platform=platform,
                Kind="model",
                Format=ext.TrimStart('.').ToLowerInvariant(),
                Name=item.Name,
                Expected=item,Path=item.Path,
                SizeBytes=item.Length,
                UniqueBytes=item.Length,
                LastUsedUtc=item.Written,
                PrimaryWeightPath=item.Path,
                IsDirectory=false
            });
        }
        RecordTotals(result,platform,totals);
    }

    static void ScanCacheDir(string path,string platform,string displayName,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return;
        string normalized=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).TrimEnd('\\');
        if(!FileGuard.SafeDirectory(normalized)){result.Skipped++;return;}
        if(!seenPaths.Add(normalized))return;
        var totals=new ScanTotals();
        long totalBytes=0;
        int files=0;
        DateTime latest=DateTime.MinValue;
        foreach(var item in FastScanner.Walk(normalized,totals,token,false,false,DateTime.MinValue,false)){
            if(item.Directory)continue;
            files++;
            totalBytes+=item.Length;
            if(item.Written>latest)latest=item.Written;
        }
        RecordTotals(result,platform,totals);
        if(files==0||totalBytes<=0)return;
        result.Items.Add(new AiRadarItem{
            Platform=platform,
            Kind="cache",
            Format="cache",
            Name=displayName,
            Expected=FileGuard.Capture(normalized,true),Path=normalized,
            SizeBytes=totalBytes,
            UniqueBytes=totalBytes,
            LastUsedUtc=latest==DateTime.MinValue?DateTime.UtcNow:latest,
            IsDirectory=true
        });
    }

    static string ComputeFileSha256(string path,CancellationToken token){
        using var verified=FileGuard.OpenRegularRead(path);
        using var sha=SHA256.Create();
        var buffer=new byte[65536];
        int read;
        while((read=verified.Stream.Read(buffer,0,buffer.Length))>0){
            token.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer,0,read,buffer,0);
        }
        sha.TransformFinalBlock(buffer,0,0);
        return Convert.ToHexString(sha.Hash).ToLowerInvariant();
    }

    static void DetectDuplicates(AiRadarResult result,CancellationToken token){
        var candidates=new List<(AiRadarItem item,string weightPath,long weightSize)>();
        foreach(var item in result.Items){
            if(item.Kind!="model"||string.IsNullOrEmpty(item.PrimaryWeightPath))continue;
            try{
                if(!File.Exists(item.PrimaryWeightPath))continue;
                var attr=File.GetAttributes(item.PrimaryWeightPath);
                if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)continue;
                long size=new FileInfo(item.PrimaryWeightPath).Length;
                if(size>0)candidates.Add((item,item.PrimaryWeightPath,size));
            }catch{}
        }

        long duplicateReclaimable=0;
        foreach(var sizeGroup in candidates.GroupBy(c=>c.weightSize).Where(g=>g.Count()>=2)){
            // Skip groups that literally point to the exact same underlying file path (already handled as shared Ollama blobs)
            var distinctPaths=sizeGroup.Select(c=>c.weightPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(distinctPaths.Length<2)continue;

            var byHash=new Dictionary<string,List<(AiRadarItem item,string weightPath,long weightSize)>>(StringComparer.Ordinal);
            foreach(var entry in sizeGroup){
                token.ThrowIfCancellationRequested();
                try{
                    string hash=ComputeFileSha256(entry.weightPath,token);
                    if(!byHash.TryGetValue(hash,out var list))byHash[hash]=list=new();
                    list.Add(entry);
                }catch{}
            }
            foreach(var (hash,matches) in byHash){
                var uniqueFiles=matches.Select(m=>m.weightPath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if(uniqueFiles<2)continue;
                string groupId=hash.Substring(0,8);
                foreach(var m in matches)m.item.DuplicateGroup=groupId;
                duplicateReclaimable+=(long)(uniqueFiles-1)*sizeGroup.Key;
            }
        }
        result.DuplicateBytes=duplicateReclaimable;
    }

    internal static AiQuarantineOutcome QuarantineSelected(
        AiRadarItem[] selected,
        Exclusions rules,
        QuarantineStore store,
        CancellationToken token,
        Func<string[]> activeProcessProvider=null,
        Action<int,int,long,long,string> onProgress=null){
        if(selected==null||selected.Length==0)return new(0,0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        var active=(activeProcessProvider??DetectActiveProcesses)();
        foreach(var item in selected){
            if(IsPlatformBusy(item.Platform,active))
                throw new IOException($"Active AI process blocks quarantine for {item.Platform}.");
        }

        long freed=0;
        long totalPlanned=selected.Sum(x=>x.UniqueBytes);
        int doneItems=0;
        int quarantined=0;
        int preservedShared=0;
        int skipped=0;
        long lastReportTick=0;
        void Report(string label,long currentBytes,bool force=false){
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(!force&&now-lastReportTick<120)return;
            lastReportTick=now;
            onProgress(doneItems,selected.Length,Math.Clamp(currentBytes,0,Math.Max(0,totalPlanned)),totalPlanned,label);
        }

        // Pre-compute live protected blobs per Ollama root across ALL manifests NOT being removed
        using var batch=store.BeginBatch();
        static string Normal(string path)=>FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));
        HashSet<string> References(string root){
            var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string manifests=Path.Combine(root,"manifests"),blocks=Path.Combine(root,"blobs");
            if(!FileGuard.SafeDirectory(manifests)||!FileGuard.SafeDirectory(blocks))throw new IOException("incompleteScan");
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(manifests,totals,token,false,false,DateTime.MinValue,false)){
                if(entry.Directory)continue;
                if(!TryParseOllamaManifest(entry.Path,blocks,out var refs))throw new IOException("incompleteScan");
                foreach(var path in refs)keep.Add(Normal(path));
            }
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0)
                throw new IOException("incompleteScan");
            return keep;
        }

        var ollama=selected.Where(x=>x.Platform=="Ollama").ToArray();
        var final=ollama.Where(x=>!rules.Matches(Normal(x.Path))).ToArray();
        skipped+=ollama.Length-final.Length;
        doneItems+=ollama.Length-final.Length;
        var roots=final.GroupBy(x=>x.OllamaRoot,StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var root in roots)References(root.Key);
        var group=Guid.NewGuid().ToString("N");
        foreach(var item in final){
            Report(item.Name,freed,force:true);
            var rec=store.QuarantineFile(item.Expected,null,QuarantineKind.AiModel,token,groupId:group,isManifest:true);
            freed+=rec.SizeBytes;
            quarantined++;
            doneItems++;
        }
        foreach(var root in roots){
            foreach(var block in root.SelectMany(x=>x.Blocks).DistinctBy(x=>Normal(x.Path),StringComparer.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                if(rules.Matches(Normal(block.Path))){skipped++;continue;}
                if(References(root.Key).Contains(Normal(block.Path))){preservedShared++;continue;}
                long before=freed;
                var rec=store.QuarantineFile(block,null,QuarantineKind.AiModel,token,
                    onBytesProgress:(copied,_)=>Report("Ollama",before+copied),groupId:group,verifyReferences:()=>{
                        if(References(root.Key).Contains(Normal(block.Path)))throw new IOException("changedSinceScan");
                    });
                freed+=rec.SizeBytes;
                quarantined++;
            }
            Report("Ollama",freed,force:true);
        }
        foreach(var item in selected.Where(x=>x.Platform!="Ollama")){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            string targetPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)).TrimEnd('\\');
            if(rules.Matches(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            if(item.IsDirectory){
                if(!FileGuard.SafeDirectory(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                string parent=Path.GetDirectoryName(targetPath);
                if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var parentTotals=new ScanTotals();
                var entry=FastScanner.Walk(parent,parentTotals,token,true,false,DateTime.MaxValue,true)
                    .FirstOrDefault(f=>f.Directory&&string.Equals(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(f.Path)).TrimEnd('\\'),targetPath,StringComparison.OrdinalIgnoreCase));
                if(entry==null){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var rec=store.QuarantineDirectory(item.Expected,f=>{
                    if(rules.Matches(f.Path))throw new IOException("Excluded file inside target.");
                },token,QuarantineKind.AiModel);
                freed+=rec.SizeBytes;
                quarantined++;
            }else{
                if(!File.Exists(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                long baseBytes=freed;
                var rec=store.QuarantineFile(item.Expected,null,QuarantineKind.AiModel,token,onBytesProgress:(copied,_)=>Report(item.Name,baseBytes+copied));
                freed+=rec.SizeBytes;
                quarantined++;
            }
            doneItems++;
            Report(item.Name,freed,force:true);
        }

        return new(freed,quarantined,preservedShared,skipped);
    }
}
