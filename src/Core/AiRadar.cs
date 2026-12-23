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
    internal string PortableComfyModels {get;set;}
    internal string OllamaModelsEnv {get;set;}
    internal string HfHomeEnv {get;set;}
    internal string VllmCacheRootEnv {get;set;}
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
    internal bool CrossEcosystemDuplicate {get;set;}
    internal string PrimaryWeightPath {get;set;}
    internal string OllamaRoot {get;set;}
    internal ScanEntry Expected;
    public bool CloudOnly=>Expected?.CloudOnly==true;
    public long LogicalBytes=>CloudOnly?Expected.LogicalBytes:SizeBytes;
    internal ScanEntry[] Blocks=[];
    internal string[] OllamaBlobs {get;set;}=[];
    internal string[] ProtectedComfyOutputs {get;set;}=[];
    internal int SharedBlobCount {get;set;}
    internal int OtherModelRefs {get;set;}
    internal long ExclusiveBytes {get;set;}
    internal string RelationKind {get;set;}="unique";
    internal bool IsDirectory {get;set;}
    internal bool Linked,Unverified,InventoryOnly;
    internal string Fingerprint;
    internal bool Reviewable=>!InventoryOnly&&!Busy&&!Partial&&!Linked&&!Unverified&&SharedBlobCount==0&&
        !ProtectedPaths.IsVirtualDiskPath(Path)&&!AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs);
    internal bool Busy {get;set;}
    internal bool Partial {get;set;}
    internal string DisplayLabel(bool privacy)=>privacy&&(Kind is "model" or "incomplete")?"••••":Name;
}

internal sealed record AiRadarIssue(string Platform,string Path,string Reason);

internal sealed record AiStorageRoot(string Platform,string Source,string Path,string Status,int Index);
internal sealed class AiRadarResult {
    internal List<AiStorageRoot> Locations {get;}=[];
    internal List<AiRadarItem> Items {get;set;}=new();
    internal List<AiRadarIssue> ErrorDetails {get;set;}=new();
    internal string[] ActiveProcesses {get;set;}=[];
    internal int TotalModels {get;set;}
    internal long LogicalBytes {get;set;}
    internal long SharedBytes;
    internal long TotalBytes {get;set;}
    internal long DuplicateBytes {get;set;}
    internal int DuplicateGroupCount {get;set;}
    internal int CrossEcosystemDuplicateGroups {get;set;}
    internal long Skipped {get;set;}
    internal long Errors {get;set;}
    internal AiBlobGraph BlobGraph {get;set;}=AiBlobGraph.Empty;
}

internal sealed record AiQuarantineOutcome(long FreedBytes,int QuarantinedCount,int PreservedSharedBlobs,int Skipped);

internal static class AiRadar {
    enum RootCoverage { Full, Ollama, HuggingFaceHub, ComfyRoot }
    static readonly HashSet<string> ModelExtensions=new(StringComparer.OrdinalIgnoreCase){".basalt",".gguf",".safetensors",".ckpt",".onnx",".bin"};
    static readonly HashSet<string> LmStudioExtensions=new(StringComparer.OrdinalIgnoreCase){".gguf",".safetensors",".onnx",".bin"};
    static readonly string[] EngineProcessMarkers=["ollama","llama-server","llama-cli","lm studio","lmstudio","comfyui","koboldcpp","jan","vllm"];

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
        if(platform=="ComfyUI")return activeProcesses.Any(p=>p.Contains("comfyui",StringComparison.OrdinalIgnoreCase));
        if(platform=="KoboldCpp")return activeProcesses.Any(p=>p.Contains("koboldcpp",StringComparison.OrdinalIgnoreCase));
        if(platform=="Jan")return activeProcesses.Any(p=>p.Equals("jan",StringComparison.OrdinalIgnoreCase)||p.Contains("jan-server",StringComparison.OrdinalIgnoreCase));
        if(platform=="vLLM")return activeProcesses.Any(p=>p.Contains("vllm",StringComparison.OrdinalIgnoreCase));
        if(platform is "GGUF / Models" or "LM Studio")return activeProcesses.Any(p=>
            p.Contains("llama-server",StringComparison.OrdinalIgnoreCase)||
            p.Contains("llama-cli",StringComparison.OrdinalIgnoreCase)||
            p.Contains("lm studio",StringComparison.OrdinalIgnoreCase)||
            p.Contains("lmstudio",StringComparison.OrdinalIgnoreCase)||
            p.Contains("comfyui",StringComparison.OrdinalIgnoreCase)||
            p.Contains("koboldcpp",StringComparison.OrdinalIgnoreCase));
        return false;
    }

    internal static AiRadarResult ScanDefault(string[] customFolders,CancellationToken token){
        var options=new AiRadarOptions{
            UserProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            PortableComfyModels=Path.Combine(Path.GetPathRoot(Environment.SystemDirectory),"AI","ComfyUI_windows_portable","ComfyUI","models"),
            OllamaModelsEnv=Environment.GetEnvironmentVariable("OLLAMA_MODELS"),
            HfHomeEnv=Environment.GetEnvironmentVariable("HF_HOME"),
            VllmCacheRootEnv=Environment.GetEnvironmentVariable("VLLM_CACHE_ROOT"),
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
        var comfyRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var comfyModelRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var janRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var koboldRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modelRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var coverages=new List<(string path,RootCoverage kind)>();
        bool CoverageIncludes(RootCoverage kind,string root,string full) {
            if(kind==RootCoverage.Full)return true;
            if(kind==RootCoverage.Ollama)
                return IsUnderDirectory(full,Path.Combine(root,"manifests"))||IsUnderDirectory(full,Path.Combine(root,"blobs"));
            if(kind==RootCoverage.HuggingFaceHub) {
                string rel=full.Substring(root.Length).TrimStart('\\');
                int split=rel.IndexOf('\\');
                string first=split>=0?rel.Substring(0,split):rel;
                return first.StartsWith("models--",StringComparison.OrdinalIgnoreCase);
            }
            if(kind==RootCoverage.ComfyRoot) {
                string models=Path.Combine(root,"models");
                if(Directory.Exists(models))
                    return IsUnderDirectory(full,models)||IsUnderDirectory(full,Path.Combine(root,"temp"));
                return true;
            }
            return false;
        }
        bool TryAddRoot(HashSet<string> set,string candidate,string source="Default",int index=-1,string cache=null,RootCoverage coverage=RootCoverage.Full){
            token.ThrowIfCancellationRequested();
            string platform=cache??(set==ollamaRoots?"Ollama":set==hfRoots?"Hugging Face":set==lmRoots?"LM Studio":
                set==comfyRoots||set==comfyModelRoots?"ComfyUI":set==janRoots?"Jan":set==koboldRoots?"KoboldCpp":"GGUF");
            string full=candidate,status="Unavailable";
            try{
                if(FileGuard.IsAbsoluteDrivePath(candidate)){
                    full=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(candidate)));
                    if(full.Length>3){
                        _=File.GetAttributes(full);
                        if(FileGuard.SafeDirectory(full)){
                            bool covered=false;
                            foreach(var (rootPath,kind) in coverages) {
                                if(full.Equals(rootPath,StringComparison.OrdinalIgnoreCase)||
                                   index>=0&&IsUnderDirectory(full,rootPath)&&CoverageIncludes(kind,rootPath,full)) {
                                    covered=true;break;
                                }
                            }
                            status=covered?"Covered by another folder":"Active";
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
            coverages.Add((full,coverage));
            return true;
        }

        // 1. Ollama
        if(!string.IsNullOrWhiteSpace(options.OllamaModelsEnv))TryAddRoot(ollamaRoots,options.OllamaModelsEnv,"Environment",coverage:RootCoverage.Ollama);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(ollamaRoots,Path.Combine(options.UserProfile,".ollama","models"),coverage:RootCoverage.Ollama);
        foreach(var root in ollamaRoots)ScanOllama(root,result,seenPaths,token);

        // 2. HuggingFace Hub (models--* and .incomplete only; never datasets--* or configs)
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))TryAddRoot(hfRoots,Path.Combine(options.HfHomeEnv,"hub"),"Environment",coverage:RootCoverage.HuggingFaceHub);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(hfRoots,Path.Combine(options.UserProfile,".cache","huggingface","hub"),coverage:RootCoverage.HuggingFaceHub);
        foreach(var root in hfRoots)ScanHuggingFace(root,result,seenPaths,token);

        // 3. LM Studio
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".cache","lm-studio","models"));
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".lmstudio","models"));
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))TryAddRoot(lmRoots,Path.Combine(options.LocalAppData,"LM-Studio","models"));
        foreach(var root in lmRoots)ScanWeightDirectory(root,"LM Studio",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);

        // 4. ComfyUI (models + extra_model_paths.yaml + temp separate; output is strictly user data and excluded)
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(comfyRoots,Path.Combine(options.UserProfile,"Documents","ComfyUI"),coverage:RootCoverage.ComfyRoot);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(comfyRoots,Path.Combine(options.UserProfile,"ComfyUI"),coverage:RootCoverage.ComfyRoot);
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))
            TryAddRoot(comfyRoots,Path.Combine(options.LocalAppData,"Programs","@comfyorgcomfyui-electron","resources","ComfyUI"),coverage:RootCoverage.ComfyRoot);

        // Discover only dedicated model directories, never entire projects or the agent's data.
        void Inventory(string path,string platform){
            if(!TryAddRoot(null,path,cache:platform))return;
            ScanWeightDirectory(path,platform,ModelExtensions,options.MinModelBytes,result,seenPaths,token,
                skipComfyOutput:true,inventoryOnly:true);
        }
        if(!string.IsNullOrEmpty(options.PortableComfyModels))Inventory(options.PortableComfyModels,"ComfyUI");
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            string scratch=Path.Combine(options.UserProfile,".gemini","antigravity","scratch");
            if(FileGuard.SafeDirectory(scratch)){
                try{
                    using var lease=FileGuard.HoldDirectory(scratch);
                    foreach(var project in Directory.EnumerateDirectories(scratch).Take(256)){
                        token.ThrowIfCancellationRequested();
                        if(!FileGuard.SafeDirectory(project))continue;
                        string models=Path.Combine(project,"models");
                        if(Directory.Exists(models))Inventory(models,"Antigravity");
                    }
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){result.Skipped++;}
            }
        }

        // 5. Jan
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(janRoots,Path.Combine(options.UserProfile,"jan","models"));
        if(!string.IsNullOrWhiteSpace(options.AppData))TryAddRoot(janRoots,Path.Combine(options.AppData,"Jan","data","models"));
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))TryAddRoot(janRoots,Path.Combine(options.LocalAppData,"Jan","data","models"));
        foreach(var root in janRoots)ScanWeightDirectory(root,"Jan",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);

        // 6. KoboldCpp & Stable Diffusion / generic GGUF + user custom folders
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(koboldRoots,Path.Combine(options.UserProfile,"koboldcpp","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"stable-diffusion-webui","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"models"));
        }
        foreach(var (folder,index) in (options.CustomFolders??[]).Select((path,index)=>(path,index)).OrderBy(x=>x.path?.Length)){
            if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.Exists(Path.Combine(folder,"manifests"))&&Directory.Exists(Path.Combine(folder,"blobs"))){
                if(TryAddRoot(ollamaRoots,folder,"Custom",index,coverage:RootCoverage.Ollama))
                    ScanOllama(folder,result,seenPaths,token);
            }else if(!string.IsNullOrWhiteSpace(folder)&&IsComfyRoot(folder)){
                TryAddRoot(comfyRoots,folder,"Custom",index,coverage:RootCoverage.ComfyRoot);
            }else if(!string.IsNullOrWhiteSpace(folder)&&folder.Contains("kobold",StringComparison.OrdinalIgnoreCase)){
                TryAddRoot(koboldRoots,folder,"Custom",index);
            }else{
                TryAddRoot(modelRoots,folder,"Custom",index);
            }
        }

        string[] protectedComfyOutputs=comfyRoots
            .Select(root=>Path.Combine(root,"output"))
            .Select(path=>{try{return Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)));}catch{return null;}})
            .Where(path=>!string.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var comfyRoot in comfyRoots){
            string modelsDir=Path.Combine(comfyRoot,"models");
            if(Directory.Exists(modelsDir)&&FileGuard.SafeDirectory(modelsDir))
                ScanWeightDirectory(modelsDir,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
            else
                ScanWeightDirectory(comfyRoot,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);

            // Parse extra_model_paths.yaml as plain text only (never execute as code)
            foreach(var extraDir in ParseComfyExtraModelPaths(Path.Combine(comfyRoot,"extra_model_paths.yaml"),protectedComfyOutputs)){
                if(TryAddRoot(comfyModelRoots,extraDir,"ComfyUI config"))
                    ScanWeightDirectory(extraDir,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
            }

            // Show ComfyUI/temp separately as a rebuildable cache; ComfyUI/output is NEVER scanned for cleanup.
            string tempDir=Path.Combine(comfyRoot,"temp");
            if(Directory.Exists(tempDir)&&FileGuard.SafeDirectory(tempDir))
                ScanCacheDir(tempDir,"ComfyUI","ComfyUI · temp",result,seenPaths,token,formatOverride:"comfy-temp",protectedComfyOutputs:protectedComfyOutputs);
        }
        foreach(var root in koboldRoots)ScanWeightDirectory(root,"KoboldCpp",ModelExtensions,options.MinModelBytes,result,seenPaths,token,protectedComfyOutputs:protectedComfyOutputs);
        foreach(var root in modelRoots)ScanWeightDirectory(root,"GGUF / Models",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);

        void Cache(string path,string platform,string label,AiRadarResult output,HashSet<string> seen,CancellationToken ct){
            if(TryAddRoot(null,path,cache:platform))ScanCacheDir(path,platform,label,output,seen,ct,protectedComfyOutputs:protectedComfyOutputs);
        }
        // 7. ML & vLLM Caches (PyTorch, Triton, vLLM, NVIDIA/CUDA ComputeCache, AI IDE caches)
        if(!string.IsNullOrWhiteSpace(options.VllmCacheRootEnv))
            if(TryAddRoot(null,options.VllmCacheRootEnv,"Environment",cache:"vLLM"))
                ScanCacheDir(options.VllmCacheRootEnv,"vLLM","vLLM Cache",result,seenPaths,token,protectedComfyOutputs:protectedComfyOutputs);
        if(options.IncludeDefaultCaches){
            if(!string.IsNullOrWhiteSpace(options.UserProfile)){
                Cache(Path.Combine(options.UserProfile,".cache","torch"),"PyTorch","PyTorch / TorchHub Cache",result,seenPaths,token);
                Cache(Path.Combine(options.UserProfile,".triton","cache"),"Triton","Triton Kernel Cache",result,seenPaths,token);
                Cache(Path.Combine(options.UserProfile,".cache","vllm"),"vLLM","vLLM Cache",result,seenPaths,token);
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
                Cache(Path.Combine(options.LocalAppData,"vllm","cache"),"vLLM","vLLM Local Cache",result,seenPaths,token);
                Cache(Path.Combine(options.LocalAppData,"NVIDIA","ComputeCache"),"CUDA Cache","NVIDIA Local ComputeCache",result,seenPaths,token);
                Cache(Path.Combine(options.LocalAppData,"NVIDIA Corporation","NV_Cache"),"CUDA Cache","NVIDIA NV_Cache",result,seenPaths,token);
            }
        }

        // 8. Mark busy items and detect cross-ecosystem duplicate models by full model identity
        foreach(var item in result.Items) {
            item.ProtectedComfyOutputs=protectedComfyOutputs;
            item.Busy=IsPlatformBusy(item.Platform,result.ActiveProcesses)||item.Partial;
        }

        result.Items.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
        result.TotalModels=result.Items.Count(x=>x.Kind=="model");
        result.LogicalBytes=result.Items.Sum(x=>x.LogicalBytes);
        result.TotalBytes=ComputeUniqueTotalBytes(result.Items,token,out result.SharedBytes,out var physicalEntries);
        DetectDuplicates(result,token);
        result.BlobGraph=AiBlobGraph.Build(result.Items,physicalEntries);
        foreach(var item in result.Items){
            var summary=result.BlobGraph.ForModel(item.Id);
            if(summary==null)continue;
            item.ExclusiveBytes=summary.ExclusiveBytes;
            item.OtherModelRefs=summary.OtherModelRefs;
            item.RelationKind=summary.RelationKind;
            if(item.Kind=="model"&&summary.SharedBlobCount>item.SharedBlobCount)
                item.SharedBlobCount=summary.SharedBlobCount;
        }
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
            var blocks=new List<ScanEntry>();
            bool partial=false;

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
                    try {
                        blocks.Add(FileGuard.Capture(blob,false,true));
                    } catch(Exception ex) {
                        partial=true;
                        result.Errors++;
                        if(result.ErrorDetails.Count<50)result.ErrorDetails.Add(new("Ollama",blob,ClassifyException(ex)));
                    }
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
                Blocks=blocks.ToArray(),OllamaBlobs=existingBlobs.ToArray(),
                SharedBlobCount=sharedCount,
                IsDirectory=false,Partial=partial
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
                            Expected=item,Path=item.Path,Unverified=item.CloudOnly,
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

    static bool IsComfyRoot(string path){
        try{
            if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return false;
            string name=Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if(name.Contains("comfyui",StringComparison.OrdinalIgnoreCase))return true;
            return File.Exists(Path.Combine(path,"extra_model_paths.yaml"))||
                   (Directory.Exists(Path.Combine(path,"models"))&&Directory.Exists(Path.Combine(path,"output"))&&File.Exists(Path.Combine(path,"main.py")));
        }catch{return false;}
    }

    internal static bool IsProtectedComfyOutput(string path,string[] protectedComfyOutputs=null){
        if(string.IsNullOrWhiteSpace(path))return false;
        if(protectedComfyOutputs!=null)
            foreach(string root in protectedComfyOutputs)
                if(IsUnderDirectory(path,root))return true;
        var parts=path.Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries);
        for(int i=0;i<parts.Length-1;i++){
            if(parts[i].Contains("comfyui",StringComparison.OrdinalIgnoreCase)&&
               parts[i+1].Equals("output",StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    static bool IsUnderDirectory(string path,string directory){
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(directory))return false;
        string cleanPath=FileGuard.StripExtendedPrefix(path).TrimEnd('\\','/');
        string cleanDir=FileGuard.StripExtendedPrefix(directory).TrimEnd('\\','/');
        if(cleanDir.Length==0)return false;
        return cleanPath.Equals(cleanDir,StringComparison.OrdinalIgnoreCase)||
               cleanPath.StartsWith(cleanDir+"\\",StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] ParseComfyExtraModelPaths(string yamlPath,string[] protectedComfyOutputs=null){
        var paths=new List<string>();
        try{
            if(string.IsNullOrWhiteSpace(yamlPath)||!File.Exists(yamlPath))return [];
            using var verified=FileGuard.OpenRegularRead(yamlPath);
            if(verified.Stream.Length<=0||verified.Stream.Length>256*1024)return [];
            var lines=new List<string>();
            using(var reader=new StreamReader(verified.Stream))while(reader.ReadLine() is string line)lines.Add(line);
            string currentBase=null;
            var modelKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
                "checkpoints","loras","vae","clip","clip_vision","unet","diffusion_models","controlnet","embeddings",
                "upscale_models","text_encoders","hypernetworks","style_models","gligen","photomaker","model_patches",
                "audio_encoders","latent_upscale_models"
            };
            int Indent(string text){int n=0;while(n<text.Length&&(text[n]==' '||text[n]=='\t'))n++;return n;}
            string StripComment(string text){
                bool single=false,dbl=false,escaped=false;
                for(int i=0;i<text.Length;i++){
                    char c=text[i];
                    if(dbl){
                        if(escaped){escaped=false;continue;}
                        if(c=='\\'){escaped=true;continue;}
                        if(c=='"')dbl=false;
                    }else if(single){
                        if(c=='\'')single=false;
                    }else{
                        if(c=='"')dbl=true;
                        else if(c=='\'')single=true;
                        else if(c=='#'&&(i==0||char.IsWhiteSpace(text[i-1])))return text[..i];
                    }
                }
                return text;
            }
            string Unquote(string text){
                text=text.Trim();
                if(text.Length>=2&&((text[0]=='"'&&text[^1]=='"')||(text[0]=='\''&&text[^1]=='\'')))return text[1..^1];
                return text;
            }
            void AddCandidate(string candidate,string baseAtParse,bool relativeToBase){
                try{
                    string normalized=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(candidate)));
                    if(relativeToBase&&!string.IsNullOrWhiteSpace(baseAtParse)){
                        string normBase=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(baseAtParse)));
                        if(!normalized.Equals(normBase,StringComparison.OrdinalIgnoreCase)&&
                           !normalized.StartsWith(normBase+"\\",StringComparison.OrdinalIgnoreCase))return;
                    }
                    if(FileGuard.IsAbsoluteDrivePath(normalized)&&!IsProtectedComfyOutput(normalized,protectedComfyOutputs)&&!paths.Contains(normalized,StringComparer.OrdinalIgnoreCase))
                        paths.Add(normalized);
                }catch{}
            }
            for(int i=0;i<lines.Count;i++){
                string stripped=StripComment(lines[i]);
                if(string.IsNullOrWhiteSpace(stripped))continue;
                int indent=Indent(stripped);
                string trimmed=stripped.Trim();
                int colon=trimmed.IndexOf(':');
                if(colon<=0)continue;
                string key=Unquote(trimmed[..colon]);
                string value=trimmed[(colon+1)..].Trim();
                bool indented=indent>0;
                bool block=value.StartsWith("|",StringComparison.Ordinal)||value.StartsWith(">",StringComparison.Ordinal);
                var values=new List<string>();
                if(block){
                    while(i+1<lines.Count){
                        string next=lines[i+1];
                        if(string.IsNullOrWhiteSpace(next)){i++;continue;}
                        if(Indent(next)<=indent)break;
                        i++;
                        string content=StripComment(next).Trim();
                        if(content.StartsWith("- ",StringComparison.Ordinal))content=content[2..].Trim();
                        content=Unquote(content);
                        if(!string.IsNullOrWhiteSpace(content))values.Add(content);
                    }
                }else{
                    value=Unquote(value);
                    if(value.StartsWith("[",StringComparison.Ordinal)&&value.EndsWith("]",StringComparison.Ordinal)){
                        var parts=new List<string>();
                        var current=new System.Text.StringBuilder();
                        char quote='\0';
                        foreach(char c in value[1..^1]){
                            if(quote!='\0'){current.Append(c);if(c==quote)quote='\0';}
                            else if(c=='"'||c=='\'')quote=c;
                            else if(c==','){parts.Add(current.ToString());current.Clear();}
                            else current.Append(c);
                        }
                        parts.Add(current.ToString());
                        values.AddRange(parts.Select(Unquote));
                    }else if(!string.IsNullOrWhiteSpace(value))values.Add(value);
                }
                if(!indented){
                    currentBase=null;
                    continue;
                }
                if(key.Equals("base_path",StringComparison.OrdinalIgnoreCase)){
                    string baseValue=values.FirstOrDefault()??"";
                    currentBase=FileGuard.IsAbsoluteDrivePath(baseValue)?baseValue.Replace('/','\\'):null;
                    continue;
                }
                if(!modelKeys.Contains(key))continue;
                string baseAtParse=currentBase;
                foreach(string rawValue in values){
                    if(string.IsNullOrWhiteSpace(rawValue))continue;
                    string candidate=rawValue.Replace('/','\\');
                    bool relative=!FileGuard.IsAbsoluteDrivePath(candidate);
                    if(relative){
                        if(string.IsNullOrWhiteSpace(baseAtParse))continue;
                        candidate=Path.Combine(baseAtParse,candidate);
                    }
                    AddCandidate(candidate,baseAtParse,relative);
                }
            }
        }catch{}
        return paths.ToArray();
    }

    static void ScanWeightDirectory(string root,string platform,HashSet<string> allowedExtensions,long minBytes,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token,bool skipComfyOutput=false,string[] protectedComfyOutputs=null,bool inventoryOnly=false){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        var totals=new ScanTotals();
        foreach(var item in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue,false,includeCloud:true)){
            token.ThrowIfCancellationRequested();
            if(item.Directory)continue;
            if((skipComfyOutput||protectedComfyOutputs!=null)&&IsProtectedComfyOutput(item.Path,protectedComfyOutputs))continue;
            string ext=Path.GetExtension(item.Name);
            if(!allowedExtensions.Contains(ext))continue;
            if(ext.Equals(".bin",StringComparison.OrdinalIgnoreCase)&&item.LogicalBytes<=100L*1024*1024)continue;
            if(item.LogicalBytes<minBytes)continue;
            if(!seenPaths.Add(item.Path))continue;
            bool companion=item.Name.StartsWith("mmproj-",StringComparison.OrdinalIgnoreCase)||
                item.Name.StartsWith("mtp-",StringComparison.OrdinalIgnoreCase);
            result.Items.Add(new AiRadarItem{
                Platform=platform,
                Kind=companion?"component":"model",
                InventoryOnly=inventoryOnly||companion||ext.Equals(".basalt",StringComparison.OrdinalIgnoreCase),
                Format=ext.TrimStart('.').ToLowerInvariant(),
                Name=item.Name,
                Expected=item,Path=item.Path,Unverified=item.CloudOnly,
                SizeBytes=item.Length,
                UniqueBytes=item.Length,
                LastUsedUtc=item.Written,
                PrimaryWeightPath=item.Path,
                IsDirectory=false
            });
        }
        RecordTotals(result,platform,totals);
    }

    static void ScanCacheDir(string path,string platform,string displayName,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token,string formatOverride=null,string[] protectedComfyOutputs=null){
        if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return;
        string normalized=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).TrimEnd('\\');
        if(IsProtectedComfyOutput(normalized,protectedComfyOutputs)){result.Skipped++;return;}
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
            Format=formatOverride??"cache",
            Name=displayName,
            Expected=FileGuard.Capture(normalized,true),Path=normalized,
            SizeBytes=totalBytes,
            UniqueBytes=totalBytes,
            LastUsedUtc=latest==DateTime.MinValue?DateTime.UtcNow:latest,
            IsDirectory=true
        });
    }

    sealed class ModelFile {
        internal string Path="",Relative="";
        internal long Length;
    }
    sealed class ModelIdentity {
        internal string ContentHash="",PhysicalSignature="";
        internal long Bytes;
    }

    const int SampleWindow=64*1024;

    internal static string ComputeSampleSha256(string path,CancellationToken token){
        using var verified=FileGuard.OpenRegularRead(path,false,true);
        var stream=verified.Stream;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[SampleWindow];
        long last=Math.Max(0,stream.Length-SampleWindow);
        foreach(long offset in new[]{0L,last/2,last}){
            token.ThrowIfCancellationRequested();
            stream.Position=offset;
            int count=(int)Math.Min(SampleWindow,stream.Length-offset);
            stream.ReadExactly(buffer,0,count);
            hash.AppendData(buffer,0,count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static string ComputeFileSha256(string path,CancellationToken token){
        using var verified=FileGuard.OpenRegularRead(path,false,true);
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

    static string HashText(string value){
        using var sha=SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    static string PhysicalFileKey(string path){
        if(FileGuard.TryGetFileIdentity(path,out uint vol,out uint hi,out uint lo,out _))
            return $"id:{vol:X8}:{hi:X8}:{lo:X8}";
        return "path:"+FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).ToUpperInvariant();
    }

    static List<ModelFile> ModelFiles(AiRadarItem item,CancellationToken token){
        var files=new List<ModelFile>();
        if(item.Platform=="Ollama"&&item.Kind=="model") {
            if(item.Partial)return null;
            try {
                if(string.IsNullOrWhiteSpace(item.Path)||!File.Exists(item.Path))return null;
                files.Add(new ModelFile{Path=item.Path,Length=new FileInfo(item.Path).Length});
                foreach(var block in item.Blocks??[]) {
                    if(block==null||string.IsNullOrWhiteSpace(block.Path)||!File.Exists(block.Path))return null;
                    files.Add(new ModelFile{Path=block.Path,Length=block.Length});
                }
                return files.Count==0?null:files;
            }catch{return null;}
        }
        if(item.IsDirectory) {
            if(string.IsNullOrWhiteSpace(item.Path)||!FileGuard.SafeDirectory(item.Path))return null;
            string trimmed=item.Path.TrimEnd('\\','/');
            var totals=new ScanTotals();
            try {
                foreach(var entry in FastScanner.Walk(trimmed,totals,token,false,false,DateTime.MinValue,false)) {
                    token.ThrowIfCancellationRequested();
                    if(entry.Directory)continue;
                    string relative=entry.Path.Length>trimmed.Length?entry.Path.Substring(trimmed.Length).TrimStart('\\','/'):entry.Name;
                    files.Add(new ModelFile{Path=entry.Path,Relative=relative,Length=entry.Length});
                }
            }catch(OperationCanceledException){throw;}
            catch{return null;}
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0)return null;
            return files;
        }
        try {
            if(string.IsNullOrWhiteSpace(item.Path))return null;
            var attr=File.GetAttributes(item.Path);
            if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)return null;
            var info=new FileInfo(item.Path);
            if(!info.Exists)return null;
            files.Add(new ModelFile{Path=item.Path,Length=info.Length});
            return files;
        }catch{return null;}
    }

    static ModelIdentity ModelSignature(AiRadarItem item,CancellationToken token,bool sample=false){
        if(item.CloudOnly)return null;
        var files=ModelFiles(item,token);
        if(files==null||files.Count==0)return null;
        var content=new List<string>();
        var physical=new List<string>();
        long bytes=0;
        foreach(var file in files) {
            token.ThrowIfCancellationRequested();
            string hash;
            try {hash=sample?ComputeSampleSha256(file.Path,token):ComputeFileSha256(file.Path,token);}
            catch(OperationCanceledException){throw;}
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            bytes+=file.Length;
            string relative=item.IsDirectory?file.Relative.Replace('/','\\').ToLowerInvariant():"";
            content.Add(relative+"\n"+file.Length+"\n"+hash);
            physical.Add(PhysicalFileKey(file.Path));
        }
        content.Sort(StringComparer.Ordinal);
        physical.Sort(StringComparer.Ordinal);
        return new ModelIdentity {
            ContentHash=HashText(string.Join("\n--\n",content)),
            PhysicalSignature=HashText(string.Join("\n",physical)),
            Bytes=bytes
        };
    }

    static long ComputeUniqueTotalBytes(
        List<AiRadarItem> items,
        CancellationToken token,
        out long sharedBytes,
        out Dictionary<string,(long bytes,int links,HashSet<Guid> refs)> physicalEntries){
        var physical=new Dictionary<string,long>(StringComparer.Ordinal);
        physicalEntries=new Dictionary<string,(long bytes,int links,HashSet<Guid> refs)>(StringComparer.Ordinal);
        var shared=new HashSet<string>();
        foreach(var item in items) {
            token.ThrowIfCancellationRequested();
            if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
            var files=ModelFiles(item,token);
            if(files==null){item.Unverified=true;continue;}
            var keys=new List<string>();
            foreach(var file in files) {
                if(!FileGuard.TryGetFileIdentity(file.Path,out var vol,out var hi,out var lo,out var links)){
                    item.Unverified=true;
                    continue;
                }
                string key=$"{vol}:{hi}:{lo}";
                keys.Add(key+":"+file.Length);
                if(links>1){item.Linked=true;shared.Add(key);}
                if(!physical.TryAdd(key,file.Length))shared.Add(key);
                if(!physicalEntries.TryGetValue(key,out var entry)){
                    entry=(file.Length,Math.Max(1,(int)Math.Min(int.MaxValue,links)),new HashSet<Guid>());
                    physicalEntries[key]=entry;
                }else if(links>entry.links){
                    entry=(entry.bytes,Math.Max(entry.links,(int)Math.Min(int.MaxValue,links)),entry.refs);
                    physicalEntries[key]=entry;
                }
                entry.refs.Add(item.Id);
                if(ProtectedPaths.IsVirtualDiskPath(file.Path))item.Unverified=true;
            }
            item.Fingerprint=HashText(string.Join("\n",keys.Order(StringComparer.Ordinal)));
        }
        sharedBytes=shared.Sum(key=>physical[key]);
        return physical.Values.Sum();
    }

    internal static void VerifyPlan(AiRadarItem[] chosen,IEnumerable<AiRadarItem> all,CancellationToken token){
        ValidateKeeperSelection(chosen,all,false);
        var groups=chosen.Select(x=>x.DuplicateGroup).Where(g=>!string.IsNullOrEmpty(g)).ToHashSet();
        foreach(var item in all.Where(x=>chosen.Contains(x)||groups.Contains(x.DuplicateGroup))){
            token.ThrowIfCancellationRequested();
            var before=item.Fingerprint;
            if(!item.Reviewable||before==null)throw new InvalidOperationException();
            ComputeUniqueTotalBytes([item],token,out _,out _);
            if(!item.Reviewable||item.Fingerprint!=before){
                item.Unverified=true;
                throw new InvalidOperationException();
            }
            if(groups.Contains(item.DuplicateGroup)&&ModelSignature(item,token)?.ContentHash!=item.DuplicateGroup)
                throw new InvalidOperationException();
        }
    }

    static void DetectDuplicates(AiRadarResult result,CancellationToken token){
        long duplicateReclaimable=0;
        int duplicateGroups=0;
        int crossEcoGroups=0;
        foreach(var sizeGroup in result.Items.Where(i=>i.Kind=="model"&&!i.Linked&&!i.Unverified&&i.SizeBytes>0).GroupBy(i=>i.SizeBytes).Where(g=>g.Count()>=2)){
            var entries=new List<(AiRadarItem item,ModelIdentity identity)>();
            // Sampling only rejects mismatches. Groups and reclaim plans require full SHA-256.
            IEnumerable<AiRadarItem> candidates=sizeGroup;
            if(sizeGroup.Key>3*SampleWindow){
                candidates=sizeGroup.GroupBy(item=>ModelSignature(item,token,sample:true)?.ContentHash)
                    .Where(group=>group.Key!=null&&group.Count()>1)
                    .SelectMany(group=>group);
            }
            foreach(var item in candidates) {
                token.ThrowIfCancellationRequested();
                var identity=ModelSignature(item,token);
                if(identity!=null)entries.Add((item,identity));
            }
            foreach(var contentGroup in entries.GroupBy(e=>e.identity.ContentHash,StringComparer.Ordinal).Where(g=>g.Count()>=2)){
                var uniquePhysical=contentGroup.Select(e=>e.identity.PhysicalSignature).Distinct(StringComparer.Ordinal).Count();
                if(uniquePhysical<2)continue;
                var matches=contentGroup.ToArray();
                string groupId=contentGroup.Key;
                bool crossEco=matches.Select(m=>m.item.Platform).Distinct(StringComparer.OrdinalIgnoreCase).Count()>=2;
                foreach(var m in matches){
                    m.item.DuplicateGroup=groupId;
                    m.item.CrossEcosystemDuplicate=crossEco;
                }
                duplicateGroups++;
                if(crossEco)crossEcoGroups++;
                duplicateReclaimable+=(long)(uniquePhysical-1)*matches[0].identity.Bytes;
            }
        }
        result.DuplicateBytes=duplicateReclaimable;
        result.DuplicateGroupCount=duplicateGroups;
        result.CrossEcosystemDuplicateGroups=crossEcoGroups;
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
            if(item.Partial||item.Busy)
                throw new IOException("Partial or busy AI item cannot be quarantined.");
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
            if(IsProtectedComfyOutput(targetPath,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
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
                    if(IsProtectedComfyOutput(f.Path,item.ProtectedComfyOutputs))throw new IOException("ComfyUI output is protected user data.");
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

    internal static void ValidateKeeperSelection(IEnumerable<AiRadarItem> chosen,IEnumerable<AiRadarItem> all,bool allowRemovingAllCopies){
        if(allowRemovingAllCopies)return;
        var selected=chosen.Select(x=>x.Id).ToHashSet();
        foreach(var group in all.Where(x=>!string.IsNullOrEmpty(x.DuplicateGroup)).GroupBy(x=>x.DuplicateGroup,StringComparer.Ordinal)) {
            if(group.Count()<2)continue;
            if(group.All(x=>selected.Contains(x.Id)))
                throw new InvalidOperationException("duplicateKeeperRequired");
        }
    }
}
