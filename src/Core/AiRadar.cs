using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanupStudio;

internal sealed record AiScanProgress(string Phase,string Item,long Files,long Bytes,long TotalBytes=0,int Done=0,int Total=0);

internal sealed class AiRadarOptions {
    internal string UserProfile {get;set;}
    internal string LocalAppData {get;set;}
    internal string AppData {get;set;}
    internal string PortableComfyModels {get;set;}
    internal string OllamaModelsEnv {get;set;}
    internal string TransformersCache,DiffusersCache,TorchHome;
    internal string HfHomeEnv {get;set;}
    internal string HfHubCacheEnv {get;set;}
    internal string LlamaCacheEnv {get;set;}
    internal string LmStudioHomeEnv {get;set;}
    internal string ModelScopeCacheEnv {get;set;}
    internal string FoundryCacheEnv {get;set;}
    internal string LemonadeCacheEnv {get;set;}
    internal string LocalAiModelsEnv {get;set;}
    internal string VllmCacheRootEnv {get;set;}
    internal string[] CustomFolders {get;set;}=[];
    internal long MinModelBytes {get;set;}=10L*1024*1024;
    internal bool IncludeDefaultCaches {get;set;}=true;
    internal int PartialDownloadMinAgeMinutes {get;set;}=AiRadar.DefaultPartialDownloadMinAgeMinutes;
    internal Func<string[]> ActiveProcessProvider {get;set;}
    internal Func<HardwareSnapshot> HardwareProvider {get;set;}
    internal Action<AiScanProgress> OnProgress {get;set;}
    internal Action<AiRadarItem> OnItemFound {get;set;}
}

internal sealed class AiRadarItem {
    internal Guid Id {get;set;}=Guid.NewGuid();
    internal string Platform {get;set;}
    internal string Kind {get;set;}
    internal string Format {get;set;}
    internal string Name {get;set;}
    internal string ComponentFolder;
    internal string Path {get;set;}
    internal long SizeBytes {get;set;}
    internal long UniqueBytes {get;set;}
    internal DateTime LastUsedUtc {get;set;}
    internal string DuplicateGroup {get;set;}
    internal bool CrossEcosystemDuplicate {get;set;}
    internal string PrimaryWeightPath {get;set;}
    internal string OllamaRoot {get;set;}
    internal ScanEntry Expected;
    internal long? LogicalBytesOverride;
    public bool CloudOnly=>Expected?.CloudOnly==true||(Blocks!=null&&Blocks.Any(b=>b.CloudOnly));
    public long LogicalBytes=>LogicalBytesOverride??(Expected?.CloudOnly==true?Expected.LogicalBytes:SizeBytes);
    internal ScanEntry[] Blocks=[];
    internal string[] OllamaBlobs {get;set;}=[];
    internal string[] ProtectedComfyOutputs {get;set;}=[];
    internal int SharedBlobCount {get;set;}
    internal int OtherModelRefs {get;set;}
    internal long ExclusiveBytes {get;set;}
    internal string RelationKind {get;set;}="unique";
    internal bool IsDirectory {get;set;}
    internal bool Linked,Unverified,InventoryOnly,DirectOnly,ExternalLink,Protected;
    internal string Fingerprint,DirectoryDigest;
    internal string PhysicalKey;
    internal List<(string Path,string Key,long Length)> CachedFileEntries;
    internal bool Reviewable=>!InventoryOnly&&!Busy&&!Partial&&!Unverified&&!Protected&&
        !ProtectedPaths.IsVirtualDiskPath(Path)&&!AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs);
    internal bool CanDirectDelete=>Reviewable||(DirectOnly&&!Busy&&!Partial&&!Unverified&&!Protected&&
        !ProtectedPaths.IsVirtualDiskPath(Path)&&!AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs));
    internal string BlockReason=>CanDirectDelete?null:
        Busy?"busy":
        CloudOnly?"cloud":
        Partial?"partial":
        Protected||ProtectedPaths.IsVirtualDiskPath(Path)||AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs)?"protected":
        ExternalLink?"external-link":
        Unverified?"unverified":
        Platform=="Docker Model Runner"&&InventoryOnly?"docker":
        InventoryOnly?"inventory":"protected";
    internal bool Busy {get;set;}
    internal bool Partial {get;set;}
    internal GgufInfo Gguf {get;set;}
    internal OllamaModelfile.ParamsInfo Modelfile {get;set;}
    internal bool GgufChecked;
    internal bool HasMmproj=>Blocks!=null&&Blocks.Any(b=>System.IO.Path.GetFileName(b.Path).Contains("mmproj",StringComparison.OrdinalIgnoreCase));
    internal string DisplayLabel(bool privacy)=>privacy&&(Kind is "model" or "incomplete")?"••••":Name;
}

internal sealed record AiRadarIssue(string Platform,string Path,string Reason);

internal sealed record OllamaStoreAudit(
    string RootPath,
    int ValidManifests,
    int CorruptManifests,
    string[] CorruptManifestNames,
    int MissingBlobRefs,
    int ReferencedBlobs,
    int OrphanBlobs,
    long OrphanBytes,
    int PartialBlobs,
    long PartialBytes,
    long TotalStoreBytes);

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
    internal HardwareSnapshot Hardware {get;set;}
    internal OllamaStoreAudit OllamaAudit {get;set;}
}

internal sealed record AiQuarantineOutcome(long FreedBytes,int QuarantinedCount,int PreservedSharedBlobs,int Skipped);

internal static partial class AiRadar {
    internal const int DefaultPartialDownloadMinAgeMinutes=15;
    enum RootCoverage { Full, Ollama, HuggingFaceHub, ComfyRoot, DockerModels }
    static readonly HashSet<string> ModelExtensions=new(StringComparer.OrdinalIgnoreCase){".basalt",".gguf",".safetensors",".litertlm",".task",".ckpt",".pt",".pth",".onnx",".bin"};
    static readonly HashSet<string> LmStudioExtensions=new(StringComparer.OrdinalIgnoreCase){".gguf",".safetensors",".litertlm",".task",".onnx",".bin"};
    static readonly Regex ShardRegex=new(@"^(?<base>.+)-(?<idx>[0-9]{1,5})-of-(?<total>[0-9]{1,5})(?<ext>\.gguf|\.safetensors|\.bin)$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    static readonly string[] EngineProcessMarkers=[
        "ollama","llama-server","llama-cli","llama-run","llama-bench",
        "lm studio","lmstudio","llmster","lms",
        "comfyui","koboldcpp","jan","vllm",
        "foundry","inference.service.agent","lemonade","unsloth",
        "anythingllm","atomic chat","atomic-chat","open-webui","open webui",
        "gpt4all","msty","local-ai","localai",
        "stabilitymatrix","invokeai","swarmui","model-runner"
    ];

    internal static string[] DetectActiveProcesses(){
        var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try{
            foreach(var proc in Process.GetProcesses()){
                try{
                    string name=proc.ProcessName??"";
                    if(IsPython(name))active.Add(name.ToLowerInvariant());
                    foreach(var marker in EngineProcessMarkers){
                        if(marker=="lms"?name.Equals("lms",StringComparison.OrdinalIgnoreCase):
                           marker=="jan"?name.Equals("jan",StringComparison.OrdinalIgnoreCase)||name.Contains("jan-server",StringComparison.OrdinalIgnoreCase):
                           name.Contains(marker,StringComparison.OrdinalIgnoreCase))
                            active.Add(name.ToLowerInvariant());
                    }
                }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}finally{proc.Dispose();}
            }
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return active.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static bool IsPython(string name){
        var stem=name.AsSpan();
        if(!stem.StartsWith("python",StringComparison.OrdinalIgnoreCase))return false;
        stem=stem[6..];
        if(stem.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))stem=stem[..^4];
        if(!stem.IsEmpty&&stem[0] is 'w' or 'W')stem=stem[1..];
        return stem.IsEmpty || stem.SequenceEqual("3") ||
            (stem.StartsWith("3.")&&stem.Length is 3 or 4&&!stem[2..].ContainsAnyExceptInRange('0','9'));
    }

    internal static bool IsPlatformBusy(string platform,string[] activeProcesses){
        if(activeProcesses==null||activeProcesses.Length==0)return false;
        bool Has(params string[] keys)=>activeProcesses.Any(p=>keys.Any(k=>
            k=="lms"?p.Equals("lms",StringComparison.OrdinalIgnoreCase):
            k=="jan"?p.Equals("jan",StringComparison.OrdinalIgnoreCase)||p.Contains("jan-server",StringComparison.OrdinalIgnoreCase):
            p.Contains(k,StringComparison.OrdinalIgnoreCase)));
        if(platform is "ComfyUI" or "vLLM" or "HuggingFace" or "PyTorch" && activeProcesses.Any(IsPython))return true;
        return platform switch {
            "Ollama"=>Has("ollama"),
            "LM Studio"=>Has("lm studio","lmstudio","llmster","lms","llama-server","llama-cli"),
            "llama.cpp"=>Has("llama-server","llama-cli","llama-run","llama-bench"),
            "Foundry Local"=>Has("foundry","inference.service.agent"),
            "Lemonade"=>Has("lemonade","llama-server"),
            "Unsloth"=>Has("unsloth"),
            "Docker Model Runner"=>Has("model-runner","docker"),
            "ComfyUI"=>Has("comfyui"),
            "Stability Matrix"=>Has("stabilitymatrix","comfyui"),
            "InvokeAI"=>Has("invokeai"),
            "SwarmUI"=>Has("swarmui","comfyui"),
            "KoboldCpp"=>Has("koboldcpp"),
            "Jan"=>Has("jan"),
            "Atomic Chat"=>Has("atomic chat","atomic-chat","llama-server"),
            "AnythingLLM"=>Has("anythingllm"),
            "Open WebUI"=>Has("open-webui","open webui"),
            "GPT4All"=>Has("gpt4all"),
            "Msty"=>Has("msty","ollama"),
            "LocalAI"=>Has("local-ai","localai"),
            "vLLM"=>Has("vllm"),
            "GGUF / Models"=>Has("llama-server","llama-cli","llama-run","lm studio","lmstudio","llmster","comfyui","koboldcpp","jan","atomic chat","anythingllm","gpt4all","msty","local-ai"),
            _=>false
        };
    }

    internal static AiRadarResult ScanDefault(string[] customFolders,CancellationToken token)=>
        ScanDefault(customFolders,token,null,null);

    internal static AiRadarResult ScanDefault(string[] customFolders,CancellationToken token,Action<AiScanProgress> onProgress,Action<AiRadarItem> onItemFound){
        var options=new AiRadarOptions{
            UserProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            PortableComfyModels=Path.Combine(Path.GetPathRoot(Environment.SystemDirectory),"AI","ComfyUI_windows_portable","ComfyUI","models"),
            OllamaModelsEnv=Environment.GetEnvironmentVariable("OLLAMA_MODELS"),
            TransformersCache=Environment.GetEnvironmentVariable("TRANSFORMERS_CACHE"),
            DiffusersCache=Environment.GetEnvironmentVariable("DIFFUSERS_CACHE"),
            TorchHome=Environment.GetEnvironmentVariable("TORCH_HOME"),
            HfHomeEnv=Environment.GetEnvironmentVariable("HF_HOME"),
            HfHubCacheEnv=Environment.GetEnvironmentVariable("HF_HUB_CACHE")??Environment.GetEnvironmentVariable("HUGGINGFACE_HUB_CACHE"),
            LlamaCacheEnv=Environment.GetEnvironmentVariable("LLAMA_CACHE"),
            LmStudioHomeEnv=Environment.GetEnvironmentVariable("LMSTUDIO_HOME"),
            ModelScopeCacheEnv=Environment.GetEnvironmentVariable("MODELSCOPE_CACHE"),
            FoundryCacheEnv=Environment.GetEnvironmentVariable("FOUNDRY_CACHE_DIR")??Environment.GetEnvironmentVariable("FOUNDRY_LOCAL_CACHE"),
            LemonadeCacheEnv=Environment.GetEnvironmentVariable("LEMONADE_CACHE_DIR"),
            LocalAiModelsEnv=Environment.GetEnvironmentVariable("LOCALAI_MODELS_PATH"),
            VllmCacheRootEnv=Environment.GetEnvironmentVariable("VLLM_CACHE_ROOT"),
            CustomFolders=customFolders??[],
            OnProgress=onProgress,
            OnItemFound=onItemFound
        };
        return Scan(options,token);
    }

    static string ReadLmStudioPointer(string pointerPath){
        try{
            if(string.IsNullOrWhiteSpace(pointerPath)||!File.Exists(pointerPath))return null;
            using var file=FileGuard.OpenRegularRead(pointerPath);
            if(file.Stream.Length<=0||file.Stream.Length>4096)return null;
            using var reader=new StreamReader(file.Stream,System.Text.Encoding.UTF8);
            while(reader.ReadLine() is string line){
                string trimmed=line.Trim().Trim('"','\'');
                if(string.IsNullOrEmpty(trimmed))continue;
                return FileGuard.IsAbsoluteDrivePath(trimmed)?trimmed:null;
            }
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return null;
    }

    static string[] ReadJsonPaths(string jsonPath,params string[] keys){
        var found=new List<string>();
        try{
            if(string.IsNullOrWhiteSpace(jsonPath)||!File.Exists(jsonPath))return [];
            using var file=FileGuard.OpenRegularRead(jsonPath);
            if(file.Stream.Length<=0||file.Stream.Length>512*1024)return [];
            using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=8});
            void Visit(JsonElement obj,int depth){
                if(obj.ValueKind!=JsonValueKind.Object||depth>2)return;
                foreach(var prop in obj.EnumerateObject()){
                    if(prop.Value.ValueKind==JsonValueKind.String){
                        foreach(var key in keys){
                            if(prop.Name.Equals(key,StringComparison.OrdinalIgnoreCase)){
                                string val=prop.Value.GetString()?.Trim();
                                if(!string.IsNullOrEmpty(val)&&FileGuard.IsAbsoluteDrivePath(val))found.Add(val);
                            }
                        }
                    }else if(prop.Value.ValueKind==JsonValueKind.Object){
                        Visit(prop.Value,depth+1);
                    }
                }
            }
            Visit(doc.RootElement,0);
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static string ReadInvokeAiModelsDir(string yamlPath){
        try{
            if(string.IsNullOrWhiteSpace(yamlPath)||!File.Exists(yamlPath))return null;
            using var file=FileGuard.OpenRegularRead(yamlPath);
            if(file.Stream.Length<=0||file.Stream.Length>256*1024)return null;
            using var reader=new StreamReader(file.Stream,System.Text.Encoding.UTF8);
            string baseDir=Path.GetDirectoryName(yamlPath);
            while(reader.ReadLine() is string raw){
                string line=raw.Trim();
                if(line.Length==0||line.StartsWith('#'))continue;
                if(!line.StartsWith("models_dir:",StringComparison.OrdinalIgnoreCase))continue;
                string value=line.Substring(11).Trim();
                int comment=value.IndexOf(" #",StringComparison.Ordinal);
                if(comment>=0)value=value.Substring(0,comment).Trim();
                value=value.Trim('"','\'');
                if(string.IsNullOrEmpty(value))return null;
                string resolved=Path.IsPathRooted(value)?value:Path.GetFullPath(Path.Combine(baseDir,value));
                return FileGuard.IsAbsoluteDrivePath(resolved)?resolved:null;
            }
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return null;
    }

    static string TryDetectWeightMagic(string path){
        try{
            using var file=FileGuard.OpenRegularRead(path,false,true);
            if(file.Stream.Length<8)return null;
            Span<byte> head=stackalloc byte[8];
            int n=file.Stream.Read(head);
            if(n>=4&&head[0]=='G'&&head[1]=='G'&&head[2]=='U'&&head[3]=='F')return "gguf";
            if(n>=8&&head[0]=='L'&&head[1]=='I'&&head[2]=='T'&&head[3]=='E'&&head[4]=='R'&&head[5]=='T'&&head[6]=='L'&&head[7]=='M')return "litertlm";
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return null;
    }

    internal static AiRadarResult Scan(AiRadarOptions options,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var result=new AiRadarResult();
        result.ActiveProcesses=(options.ActiveProcessProvider??DetectActiveProcesses)();
        var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int emittedCount=0;
        void NotifyFound(){
            var cb=options.OnItemFound;
            if(cb==null){emittedCount=result.Items.Count;return;}
            while(emittedCount<result.Items.Count)cb(result.Items[emittedCount++]);
        }
        void ReportStage(string phase,string label,long files=0,long bytes=0,long totalBytes=0,int done=0,int total=0)=>
            options.OnProgress?.Invoke(new(phase,label??"",files,bytes,totalBytes,done,total));

        var ollamaRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dockerRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hfRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lmRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var comfyRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var comfyModelRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var janRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var koboldRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modelRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var namedWeightRoots=new List<(string path,string platform,HashSet<string> extensions)>();
        var coverages=new List<(string path,RootCoverage kind)>();
        bool CoverageIncludes(RootCoverage kind,string root,string full) {
            if(kind==RootCoverage.Full)return true;
            if(kind is RootCoverage.Ollama or RootCoverage.DockerModels)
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
            string platform=cache??(set==ollamaRoots?"Ollama":set==dockerRoots?"Docker Model Runner":set==hfRoots?"Hugging Face":set==lmRoots?"LM Studio":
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
            catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            result.Locations.Add(new(platform,source,full,status,index));
            if(status!="Active"){
                if(status!="Covered by another folder"&&(source!="Default"||status!="Path not found"))result.Skipped++;
                return false;
            }
            set?.Add(full);
            coverages.Add((full,coverage));
            return true;
        }
        void AddWeightRoot(string path,string platform,HashSet<string> extensions,string source="Default"){
            if(string.IsNullOrWhiteSpace(path))return;
            if(TryAddRoot(null,path,source,cache:platform)){
                string norm=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)));
                namedWeightRoots.Add((norm,platform,extensions));
            }
        }

        // 1. Ollama
        if(!string.IsNullOrWhiteSpace(options.OllamaModelsEnv))TryAddRoot(ollamaRoots,options.OllamaModelsEnv,"Environment",coverage:RootCoverage.Ollama);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(ollamaRoots,Path.Combine(options.UserProfile,".ollama","models"),coverage:RootCoverage.Ollama);
        foreach(var root in ollamaRoots){ReportStage("scan","Ollama");ScanOllama(root,options.MinModelBytes,result,seenPaths,token);NotifyFound();}

        // 1b. Docker Model Runner (OCI blobs/manifests, read-only inventory to keep Docker Desktop store intact)
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(dockerRoots,Path.Combine(options.UserProfile,".docker","models"),coverage:RootCoverage.DockerModels);
        foreach(var root in dockerRoots){ReportStage("scan","Docker Model Runner");ScanDockerModelRunner(root,result,seenPaths,token);NotifyFound();}

        // 2. HuggingFace Hub & ModelScope (models--* and .incomplete only for HF; never datasets--* or configs)
        if(!string.IsNullOrWhiteSpace(options.HfHubCacheEnv))TryAddRoot(hfRoots,options.HfHubCacheEnv,"Environment",coverage:RootCoverage.HuggingFaceHub);
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))TryAddRoot(hfRoots,Path.Combine(options.HfHomeEnv,"hub"),"Environment",coverage:RootCoverage.HuggingFaceHub);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(hfRoots,Path.Combine(options.UserProfile,".cache","huggingface","hub"),coverage:RootCoverage.HuggingFaceHub);
        foreach(var root in hfRoots){ReportStage("scan","HuggingFace");ScanHuggingFace(root,result,seenPaths,token);NotifyFound();}

        if(!string.IsNullOrWhiteSpace(options.ModelScopeCacheEnv)){
            string msHub=Path.Combine(options.ModelScopeCacheEnv,"hub");
            AddWeightRoot(Directory.Exists(msHub)?msHub:options.ModelScopeCacheEnv,"ModelScope",ModelExtensions,"Environment");
        }
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            AddWeightRoot(Path.Combine(options.UserProfile,".cache","modelscope","hub"),"ModelScope",ModelExtensions);

        // 3. LM Studio (0.3/0.4, llmster, Bionic, .lmstudio-home-pointer, settings.json downloadsFolder)
        var lmHomes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(!string.IsNullOrWhiteSpace(options.LmStudioHomeEnv)&&FileGuard.IsAbsoluteDrivePath(options.LmStudioHomeEnv))
            lmHomes.Add(options.LmStudioHomeEnv);
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            string pointer=ReadLmStudioPointer(Path.Combine(options.UserProfile,".lmstudio-home-pointer"));
            if(!string.IsNullOrWhiteSpace(pointer)){
                lmHomes.Add(pointer);
                TryAddRoot(lmRoots,Path.Combine(pointer,"models"),"Config");
            }
            lmHomes.Add(Path.Combine(options.UserProfile,".lmstudio"));
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".cache","lm-studio","models"));
            TryAddRoot(lmRoots,Path.Combine(options.UserProfile,".lmstudio","models"));
        }
        if(!string.IsNullOrWhiteSpace(options.AppData))lmHomes.Add(Path.Combine(options.AppData,"LM Studio"));
        foreach(var home in lmHomes){
            foreach(var configured in ReadJsonPaths(Path.Combine(home,"settings.json"),"downloadsFolder","modelsDirectory","modelDirectory"))
                TryAddRoot(lmRoots,configured,"Config");
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))TryAddRoot(lmRoots,Path.Combine(options.LocalAppData,"LM-Studio","models"));
        foreach(var root in lmRoots){ReportStage("scan","LM Studio");ScanWeightDirectory(root,"LM Studio",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);NotifyFound();}

        // 3b. Modern 2026 Windows LLM / Edge / ONNX runtimes
        if(!string.IsNullOrWhiteSpace(options.LlamaCacheEnv))
            AddWeightRoot(options.LlamaCacheEnv,"llama.cpp",LmStudioExtensions,"Environment");
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))
            AddWeightRoot(Path.Combine(options.LocalAppData,"llama.cpp"),"llama.cpp",LmStudioExtensions);

        if(!string.IsNullOrWhiteSpace(options.FoundryCacheEnv))
            AddWeightRoot(options.FoundryCacheEnv,"Foundry Local",LmStudioExtensions,"Environment");
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            foreach(var cfg in ReadJsonPaths(Path.Combine(options.UserProfile,".foundry","foundry.config.json"),"cacheDirectoryPath","cacheDir","modelsDir"))
                AddWeightRoot(cfg,"Foundry Local",LmStudioExtensions,"Config");
            AddWeightRoot(Path.Combine(options.UserProfile,".foundry","cache","models"),"Foundry Local",LmStudioExtensions);
        }

        if(!string.IsNullOrWhiteSpace(options.LemonadeCacheEnv))
            AddWeightRoot(options.LemonadeCacheEnv,"Lemonade",LmStudioExtensions,"Environment");
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            foreach(var cfg in ReadJsonPaths(Path.Combine(options.UserProfile,".config","lemonade","config.json"),"extra_models_dir","cache_dir"))
                AddWeightRoot(cfg,"Lemonade",LmStudioExtensions,"Config");
            AddWeightRoot(Path.Combine(options.UserProfile,".cache","lemonade"),"Lemonade",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,".unsloth","models"),"Unsloth",LmStudioExtensions);
        }

        // Atomic Chat, AnythingLLM, Open WebUI Desktop, GPT4All, Msty, LocalAI
        if(!string.IsNullOrWhiteSpace(options.AppData)){
            foreach(var cfg in ReadJsonPaths(Path.Combine(options.AppData,"Atomic Chat","settings.json"),"dataFolder","data_folder"))
                AddWeightRoot(Path.Combine(cfg,"models"),"Atomic Chat",LmStudioExtensions,"Config");
            AddWeightRoot(Path.Combine(options.AppData,"Atomic Chat","data","llamacpp-upstream","models"),"Atomic Chat",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"Atomic Chat","data","llamacpp","models"),"Atomic Chat",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"Atomic Chat","models"),"Atomic Chat",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"anythingllm-desktop","storage","models"),"AnythingLLM",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"Open WebUI","models"),"Open WebUI",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"Msty","models"),"Msty",LmStudioExtensions);
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAppData)){
            AddWeightRoot(Path.Combine(options.LocalAppData,"Open WebUI","models"),"Open WebUI",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.LocalAppData,"nomic.ai","GPT4All"),"GPT4All",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.LocalAppData,"Msty","models"),"Msty",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.LocalAppData,"LocalAI","models"),"LocalAI",LmStudioExtensions);
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAiModelsEnv))
            AddWeightRoot(options.LocalAiModelsEnv,"LocalAI",LmStudioExtensions,"Environment");
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            AddWeightRoot(Path.Combine(options.UserProfile,".open-webui","models"),"Open WebUI",LmStudioExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"localai","models"),"LocalAI",LmStudioExtensions);
        }

        // 4. ComfyUI & Diffusion / Audio suites (Stability Matrix, InvokeAI, SwarmUI, A1111/Forge/SD.Next, Whisper/TTS)
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(comfyRoots,Path.Combine(options.UserProfile,"Documents","ComfyUI"),coverage:RootCoverage.ComfyRoot);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(comfyRoots,Path.Combine(options.UserProfile,"ComfyUI"),coverage:RootCoverage.ComfyRoot);
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))
            TryAddRoot(comfyRoots,Path.Combine(options.LocalAppData,"Programs","@comfyorgcomfyui-electron","resources","ComfyUI"),coverage:RootCoverage.ComfyRoot);

        if(!string.IsNullOrWhiteSpace(options.AppData)){
            foreach(var lib in ReadJsonPaths(Path.Combine(options.AppData,"StabilityMatrix","settings.json"),"LibraryDir")){
                string smModels=Path.Combine(lib,"Models");
                AddWeightRoot(Directory.Exists(smModels)?smModels:Path.Combine(lib,"Data","Models"),"Stability Matrix",ModelExtensions,"Config");
            }
            AddWeightRoot(Path.Combine(options.AppData,"StabilityMatrix","Models"),"Stability Matrix",ModelExtensions);
            AddWeightRoot(Path.Combine(options.AppData,"StabilityMatrix","Data","Models"),"Stability Matrix",ModelExtensions);
        }
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            string invokeModels=ReadInvokeAiModelsDir(Path.Combine(options.UserProfile,"invokeai","invokeai.yaml"));
            if(!string.IsNullOrWhiteSpace(invokeModels))AddWeightRoot(invokeModels,"InvokeAI",ModelExtensions,"Config");
            AddWeightRoot(Path.Combine(options.UserProfile,"invokeai","models"),"InvokeAI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"SwarmUI","Models"),"SwarmUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"SwarmUI","dlbackend","ComfyUI","models"),"SwarmUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"stable-diffusion-webui-forge","models"),"Stable Diffusion WebUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"stable-diffusion-webui-reForge","models"),"Stable Diffusion WebUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"sd-next","models"),"Stable Diffusion WebUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"stable-diffusion-webui","models"),"Stable Diffusion WebUI",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,".cache","whisper"),"Whisper / Audio",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,".cache","tts"),"Whisper / Audio",ModelExtensions);
        }
        if(!string.IsNullOrWhiteSpace(options.LocalAppData)){
            AddWeightRoot(Path.Combine(options.LocalAppData,"whisper"),"Whisper / Audio",ModelExtensions);
            AddWeightRoot(Path.Combine(options.LocalAppData,"tts"),"Whisper / Audio",ModelExtensions);
        }

        // Discover only dedicated model directories, never entire projects or the agent's data.
        void Inventory(string path,string platform){
            if(!TryAddRoot(null,path,cache:platform))return;
            ReportStage("scan",platform);
            ScanWeightDirectory(path,platform,ModelExtensions,options.MinModelBytes,result,seenPaths,token,
                skipComfyOutput:true);
            NotifyFound();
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

        // 5. Jan (including settings.json data_folder)
        if(!string.IsNullOrWhiteSpace(options.AppData)){
            foreach(var dataDir in ReadJsonPaths(Path.Combine(options.AppData,"Jan","data","settings.json"),"data_folder"))
                TryAddRoot(janRoots,Path.Combine(dataDir,"models"),"Config");
        }
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            foreach(var dataDir in ReadJsonPaths(Path.Combine(options.UserProfile,"jan","settings.json"),"data_folder"))
                TryAddRoot(janRoots,Path.Combine(dataDir,"models"),"Config");
            TryAddRoot(janRoots,Path.Combine(options.UserProfile,"jan","models"));
        }
        if(!string.IsNullOrWhiteSpace(options.AppData))TryAddRoot(janRoots,Path.Combine(options.AppData,"Jan","data","models"));
        if(!string.IsNullOrWhiteSpace(options.LocalAppData))TryAddRoot(janRoots,Path.Combine(options.LocalAppData,"Jan","data","models"));
        foreach(var root in janRoots){ReportStage("scan","Jan");ScanWeightDirectory(root,"Jan",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);NotifyFound();}

        // 6. KoboldCpp & generic GGUF + user custom folders
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(koboldRoots,Path.Combine(options.UserProfile,"koboldcpp","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"models"));
        }
        foreach(var (folder,index) in (options.CustomFolders??[]).Select((path,index)=>(path,index)).OrderBy(x=>x.path?.Length)){
            if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.Exists(Path.Combine(folder,"manifests"))&&Directory.Exists(Path.Combine(folder,"blobs","sha256"))){
                if(TryAddRoot(dockerRoots,folder,"Custom",index,coverage:RootCoverage.DockerModels)){
                    ReportStage("scan","Docker Model Runner");ScanDockerModelRunner(folder,result,seenPaths,token);NotifyFound();
                }
            }else if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.Exists(Path.Combine(folder,"manifests"))&&Directory.Exists(Path.Combine(folder,"blobs"))){
                if(TryAddRoot(ollamaRoots,folder,"Custom",index,coverage:RootCoverage.Ollama)){
                    ReportStage("scan","Ollama");ScanOllama(folder,options.MinModelBytes,result,seenPaths,token);NotifyFound();
                }
            }else if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.EnumerateDirectories(folder,"models--*").Any()){
                if(TryAddRoot(hfRoots,folder,"Custom",index,coverage:RootCoverage.HuggingFaceHub)){
                    ReportStage("scan","HuggingFace");ScanHuggingFace(folder,result,seenPaths,token);NotifyFound();
                }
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
        // Legacy weights outside the Hub cannot prove ownership of shared files.
        AddWeightRoot(options.TransformersCache,"Transformers",ModelExtensions,"Environment");
        AddWeightRoot(options.DiffusersCache,"Diffusers",ModelExtensions,"Environment");
        if(!string.IsNullOrWhiteSpace(options.TorchHome))
            AddWeightRoot(Path.Combine(options.TorchHome,"hub"),"PyTorch Hub",ModelExtensions,"Environment");
        if(options.IncludeDefaultCaches&&!string.IsNullOrWhiteSpace(options.UserProfile)){
            foreach(string family in new[]{"Transformers","Diffusers"})
                AddWeightRoot(Path.Combine(options.UserProfile,".cache","huggingface",family.ToLowerInvariant()),family,ModelExtensions);
        }
        foreach(var (path,platform,extensions) in namedWeightRoots){
            ReportStage("scan",platform);
            ScanWeightDirectory(path,platform,extensions,options.MinModelBytes,result,seenPaths,token,
                skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs,
                inventoryOnly:platform is "Transformers" or "Diffusers" or "PyTorch Hub");
            NotifyFound();
        }
        foreach(var comfyRoot in comfyRoots){
            ReportStage("scan","ComfyUI");
            string modelsDir=Path.Combine(comfyRoot,"models");
            if(Directory.Exists(modelsDir)&&FileGuard.SafeDirectory(modelsDir))
                ScanWeightDirectory(modelsDir,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
            else
                ScanWeightDirectory(comfyRoot,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
            NotifyFound();

            // Parse extra_model_paths.yaml as plain text only (never execute as code)
            foreach(var extraDir in ParseComfyExtraModelPaths(Path.Combine(comfyRoot,"extra_model_paths.yaml"),protectedComfyOutputs)){
                if(TryAddRoot(comfyModelRoots,extraDir,"Config")){
                    ScanWeightDirectory(extraDir,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
                    NotifyFound();
                }
            }

            // Show ComfyUI/temp separately as a rebuildable cache; ComfyUI/output is NEVER scanned for cleanup.
            string tempDir=Path.Combine(comfyRoot,"temp");
            if(Directory.Exists(tempDir)&&FileGuard.SafeDirectory(tempDir)){
                ScanCacheDir(tempDir,"ComfyUI","ComfyUI · temp",result,seenPaths,token,formatOverride:"comfy-temp",protectedComfyOutputs:protectedComfyOutputs);
                NotifyFound();
            }
        }
        foreach(var root in koboldRoots){ReportStage("scan","KoboldCpp");ScanWeightDirectory(root,"KoboldCpp",ModelExtensions,options.MinModelBytes,result,seenPaths,token,protectedComfyOutputs:protectedComfyOutputs);NotifyFound();}
        foreach(var root in modelRoots){ReportStage("scan","GGUF / Models");ScanWeightDirectory(root,"GGUF / Models",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);NotifyFound();}

        void Cache(string path,string platform,string label,AiRadarResult output,HashSet<string> seen,CancellationToken ct){
            if(TryAddRoot(null,path,cache:platform)){
                ReportStage("scan",label);
                ScanCacheDir(path,platform,label,output,seen,ct,protectedComfyOutputs:protectedComfyOutputs);
                NotifyFound();
            }
        }
        // 7. ML & vLLM Caches (HuggingFace Xet, PyTorch, Triton, vLLM, NVIDIA/CUDA ComputeCache, AI IDE caches)
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))
            Cache(Path.Combine(options.HfHomeEnv,"xet"),"HuggingFace","HuggingFace Xet Cache",result,seenPaths,token);
        if(!string.IsNullOrWhiteSpace(options.VllmCacheRootEnv))
            if(TryAddRoot(null,options.VllmCacheRootEnv,"Environment",cache:"vLLM")){
                ReportStage("scan","vLLM Cache");
                ScanCacheDir(options.VllmCacheRootEnv,"vLLM","vLLM Cache",result,seenPaths,token,protectedComfyOutputs:protectedComfyOutputs);
                NotifyFound();
            }
        if(options.IncludeDefaultCaches){
            if(!string.IsNullOrWhiteSpace(options.UserProfile)){
                Cache(Path.Combine(options.UserProfile,".cache","huggingface","xet"),"HuggingFace","HuggingFace Xet Cache",result,seenPaths,token);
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

        // 8. Mark busy items (active runtime processes, fresh partial downloads, active HF Xet cache)
        // and detect cross-ecosystem duplicate models by full model identity
        var minPartialAge=options.PartialDownloadMinAgeMinutes>0
            ?TimeSpan.FromMinutes(options.PartialDownloadMinAgeMinutes)
            :TimeSpan.Zero;
        var nowUtc=DateTime.UtcNow;
        var protectedSnapshot=ProtectedPaths.DiscoverVirtualDiskRoots();
        bool hasFreshHfIncomplete=minPartialAge>TimeSpan.Zero && result.Items.Any(x=>
            x.Format=="hf-incomplete" && x.LastUsedUtc!=DateTime.MinValue && (nowUtc-x.LastUsedUtc)<minPartialAge);
        foreach(var item in result.Items) {
            item.ProtectedComfyOutputs=protectedComfyOutputs;
            item.Protected=!protectedSnapshot.Complete||ProtectedPaths.IsVirtualDiskPath(item.Path)||
                ProtectedPaths.IsInProtectedVirtualDiskRoot(item.Path,protectedSnapshot.Roots);
            bool freshPartial=minPartialAge>TimeSpan.Zero && item.Kind=="incomplete" &&
                item.LastUsedUtc!=DateTime.MinValue && (nowUtc-item.LastUsedUtc)<minPartialAge;
            bool activeHfXet=item.Platform=="HuggingFace" && item.Kind=="cache" &&
                (hasFreshHfIncomplete || (minPartialAge>TimeSpan.Zero && item.LastUsedUtc!=DateTime.MinValue && (nowUtc-item.LastUsedUtc)<minPartialAge));
            item.Busy=IsPlatformBusy(item.Platform,result.ActiveProcesses)||item.Partial||freshPartial||activeHfXet;
        }

        result.TotalModels=result.Items.Count(x=>x.Kind=="model");
        result.LogicalBytes=result.Items.Sum(x=>x.LogicalBytes);
        result.TotalBytes=ComputeUniqueTotalBytes(result.Items,token,out result.SharedBytes,out var physicalEntries,options.OnProgress);
        // Preserve directory locality for reads opened with pinned ancestry.
        ReadGgufMetadata(result.Items,token,options.OnProgress);
        result.Items.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
        DetectDuplicates(result,physicalEntries,token,options.OnProgress);
        result.BlobGraph=AiBlobGraph.Build(result.Items,physicalEntries);
        foreach(var item in result.Items){
            var summary=result.BlobGraph.ForModel(item.Id);
            if(summary!=null){
                item.ExclusiveBytes=summary.ExclusiveBytes;
                item.OtherModelRefs=summary.OtherModelRefs;
                item.RelationKind=summary.RelationKind;
                if(item.Kind=="model"&&summary.SharedBlobCount>item.SharedBlobCount)
                    item.SharedBlobCount=summary.SharedBlobCount;
            }
        }
        result.Hardware=(options.HardwareProvider??HardwareCapacity.Probe)();
        return result;
    }

    static void ReadGgufMetadata(List<AiRadarItem> items,CancellationToken token,Action<AiScanProgress> onProgress=null){
        FileGuard.DirectoryLease parent=null;
        string directory=null;
        int total=0,alreadyChecked=0;
        foreach(var item in items){
            string path=item.PrimaryWeightPath;
            if(item.Kind=="model"&&!item.CloudOnly&&item.SizeBytes>=GgufHeader.HeaderSize&&!string.IsNullOrEmpty(path)&&
               (item.Format is "gguf" or "ollama"||path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase))){
                if(item.GgufChecked)alreadyChecked++;
                else total++;
            }
        }
        if(total==0){
            if(alreadyChecked>0&&onProgress!=null)
                onProgress(new("metadata","",alreadyChecked,0,0,alreadyChecked,alreadyChecked));
            return;
        }
        int done=0;
        long lastTick=0;
        try {
            foreach(var item in items){
                token.ThrowIfCancellationRequested();
                string path=item.PrimaryWeightPath;
                if(item.GgufChecked||item.Kind!="model"||item.CloudOnly||item.SizeBytes<GgufHeader.HeaderSize||string.IsNullOrEmpty(path)||
                   (item.Format is not ("gguf" or "ollama")&&!path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)))continue;
                done++;
                if(onProgress!=null){
                    long now=Environment.TickCount64;
                    if(done==1||done==total||now-lastTick>=100){
                        lastTick=now;
                        onProgress(new("metadata",item.Name??"",done,0,0,done,total));
                    }
                }
                string next=Path.GetDirectoryName(path);
                if(!string.Equals(next,directory,StringComparison.Ordinal)){
                    parent?.Dispose();
                    directory=next;
                    parent=null;
                    try{parent=FileGuard.HoldDirectory(directory);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
                }
                if(parent!=null)item.Gguf=GgufHeader.TryRead(path,parent);
                if(item.Format=="ollama"&&!string.IsNullOrEmpty(item.OllamaRoot)&&!string.IsNullOrEmpty(item.Path))
                    item.Modelfile=OllamaModelfile.ReadFromManifest(item.Path,Path.Combine(item.OllamaRoot,"blobs"),item.Gguf?.ContextLength);
            }
        } finally {parent?.Dispose();}
    }
}
