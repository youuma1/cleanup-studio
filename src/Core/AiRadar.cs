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

internal sealed class AiRadarOptions {
    internal string UserProfile {get;set;}
    internal string LocalAppData {get;set;}
    internal string AppData {get;set;}
    internal string PortableComfyModels {get;set;}
    internal string OllamaModelsEnv {get;set;}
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
    internal bool Linked,Unverified,InventoryOnly,DirectOnly;
    internal string Fingerprint;
    internal string PhysicalKey;
    internal bool Reviewable=>!InventoryOnly&&!Busy&&!Partial&&!Linked&&!Unverified&&
        (SharedBlobCount==0||(Platform=="Ollama"&&Kind=="model"))&&
        !ProtectedPaths.IsVirtualDiskPath(Path)&&!AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs);
    internal bool CanDirectDelete=>Reviewable||(DirectOnly&&!Busy&&!Partial&&!Linked&&!Unverified&&
        !ProtectedPaths.IsVirtualDiskPath(Path)&&!AiRadar.IsProtectedComfyOutput(Path,ProtectedComfyOutputs));
    internal string BlockReason=>CanDirectDelete?null:
        Busy?"busy":
        CloudOnly?"cloud":
        Partial?"partial":
        Linked?"linked":
        Kind=="component"&&InventoryOnly?"shared-component":
        InventoryOnly?"inventory":"protected";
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
                }catch{}finally{proc.Dispose();}
            }
        }catch{}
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

    internal static AiRadarResult ScanDefault(string[] customFolders,CancellationToken token){
        var options=new AiRadarOptions{
            UserProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            PortableComfyModels=Path.Combine(Path.GetPathRoot(Environment.SystemDirectory),"AI","ComfyUI_windows_portable","ComfyUI","models"),
            OllamaModelsEnv=Environment.GetEnvironmentVariable("OLLAMA_MODELS"),
            HfHomeEnv=Environment.GetEnvironmentVariable("HF_HOME"),
            HfHubCacheEnv=Environment.GetEnvironmentVariable("HF_HUB_CACHE")??Environment.GetEnvironmentVariable("HUGGINGFACE_HUB_CACHE"),
            LlamaCacheEnv=Environment.GetEnvironmentVariable("LLAMA_CACHE"),
            LmStudioHomeEnv=Environment.GetEnvironmentVariable("LMSTUDIO_HOME"),
            ModelScopeCacheEnv=Environment.GetEnvironmentVariable("MODELSCOPE_CACHE"),
            FoundryCacheEnv=Environment.GetEnvironmentVariable("FOUNDRY_CACHE_DIR")??Environment.GetEnvironmentVariable("FOUNDRY_LOCAL_CACHE"),
            LemonadeCacheEnv=Environment.GetEnvironmentVariable("LEMONADE_CACHE_DIR"),
            LocalAiModelsEnv=Environment.GetEnvironmentVariable("LOCALAI_MODELS_PATH"),
            VllmCacheRootEnv=Environment.GetEnvironmentVariable("VLLM_CACHE_ROOT"),
            CustomFolders=customFolders??[]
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
        }catch{}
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
        }catch{}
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
        }catch{}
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
        }catch{}
        return null;
    }

    internal static AiRadarResult Scan(AiRadarOptions options,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var result=new AiRadarResult();
        result.ActiveProcesses=(options.ActiveProcessProvider??DetectActiveProcesses)();
        var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
        foreach(var root in ollamaRoots)ScanOllama(root,result,seenPaths,token);

        // 1b. Docker Model Runner (OCI blobs/manifests, read-only inventory to keep Docker Desktop store intact)
        if(!string.IsNullOrWhiteSpace(options.UserProfile))
            TryAddRoot(dockerRoots,Path.Combine(options.UserProfile,".docker","models"),coverage:RootCoverage.DockerModels);
        foreach(var root in dockerRoots)ScanDockerModelRunner(root,result,seenPaths,token);

        // 2. HuggingFace Hub & ModelScope (models--* and .incomplete only for HF; never datasets--* or configs)
        if(!string.IsNullOrWhiteSpace(options.HfHubCacheEnv))TryAddRoot(hfRoots,options.HfHubCacheEnv,"Environment",coverage:RootCoverage.HuggingFaceHub);
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))TryAddRoot(hfRoots,Path.Combine(options.HfHomeEnv,"hub"),"Environment",coverage:RootCoverage.HuggingFaceHub);
        if(!string.IsNullOrWhiteSpace(options.UserProfile))TryAddRoot(hfRoots,Path.Combine(options.UserProfile,".cache","huggingface","hub"),coverage:RootCoverage.HuggingFaceHub);
        foreach(var root in hfRoots)ScanHuggingFace(root,result,seenPaths,token);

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
        foreach(var root in lmRoots)ScanWeightDirectory(root,"LM Studio",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);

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
            AddWeightRoot(Path.Combine(options.UserProfile,"stable-diffusion-webui-forge","models"),"GGUF / Models",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"stable-diffusion-webui-reForge","models"),"GGUF / Models",ModelExtensions);
            AddWeightRoot(Path.Combine(options.UserProfile,"sd-next","models"),"GGUF / Models",ModelExtensions);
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
        foreach(var root in janRoots)ScanWeightDirectory(root,"Jan",LmStudioExtensions,options.MinModelBytes,result,seenPaths,token);

        // 6. KoboldCpp & Stable Diffusion / generic GGUF + user custom folders
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            TryAddRoot(koboldRoots,Path.Combine(options.UserProfile,"koboldcpp","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"stable-diffusion-webui","models"));
            TryAddRoot(modelRoots,Path.Combine(options.UserProfile,"models"));
        }
        foreach(var (folder,index) in (options.CustomFolders??[]).Select((path,index)=>(path,index)).OrderBy(x=>x.path?.Length)){
            if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.Exists(Path.Combine(folder,"manifests"))&&Directory.Exists(Path.Combine(folder,"blobs","sha256"))){
                if(TryAddRoot(dockerRoots,folder,"Custom",index,coverage:RootCoverage.DockerModels))
                    ScanDockerModelRunner(folder,result,seenPaths,token);
            }else if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.Exists(Path.Combine(folder,"manifests"))&&Directory.Exists(Path.Combine(folder,"blobs"))){
                if(TryAddRoot(ollamaRoots,folder,"Custom",index,coverage:RootCoverage.Ollama))
                    ScanOllama(folder,result,seenPaths,token);
            }else if(!string.IsNullOrWhiteSpace(folder)&&FileGuard.SafeDirectory(folder)&&
                Directory.EnumerateDirectories(folder,"models--*").Any()){
                if(TryAddRoot(hfRoots,folder,"Custom",index,coverage:RootCoverage.HuggingFaceHub))
                    ScanHuggingFace(folder,result,seenPaths,token);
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
        foreach(var (path,platform,extensions) in namedWeightRoots)
            ScanWeightDirectory(path,platform,extensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
        foreach(var comfyRoot in comfyRoots){
            string modelsDir=Path.Combine(comfyRoot,"models");
            if(Directory.Exists(modelsDir)&&FileGuard.SafeDirectory(modelsDir))
                ScanWeightDirectory(modelsDir,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);
            else
                ScanWeightDirectory(comfyRoot,"ComfyUI",ModelExtensions,options.MinModelBytes,result,seenPaths,token,skipComfyOutput:true,protectedComfyOutputs:protectedComfyOutputs);

            // Parse extra_model_paths.yaml as plain text only (never execute as code)
            foreach(var extraDir in ParseComfyExtraModelPaths(Path.Combine(comfyRoot,"extra_model_paths.yaml"),protectedComfyOutputs)){
                if(TryAddRoot(comfyModelRoots,extraDir,"Config"))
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
        // 7. ML & vLLM Caches (HuggingFace Xet, PyTorch, Triton, vLLM, NVIDIA/CUDA ComputeCache, AI IDE caches)
        if(!string.IsNullOrWhiteSpace(options.HfHomeEnv))
            Cache(Path.Combine(options.HfHomeEnv,"xet"),"HuggingFace","HuggingFace Xet Cache",result,seenPaths,token);
        if(!string.IsNullOrWhiteSpace(options.VllmCacheRootEnv))
            if(TryAddRoot(null,options.VllmCacheRootEnv,"Environment",cache:"vLLM"))
                ScanCacheDir(options.VllmCacheRootEnv,"vLLM","vLLM Cache",result,seenPaths,token,protectedComfyOutputs:protectedComfyOutputs);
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
        bool hasFreshHfIncomplete=minPartialAge>TimeSpan.Zero && result.Items.Any(x=>
            x.Format=="hf-incomplete" && x.LastUsedUtc!=DateTime.MinValue && (nowUtc-x.LastUsedUtc)<minPartialAge);
        foreach(var item in result.Items) {
            item.ProtectedComfyOutputs=protectedComfyOutputs;
            bool freshPartial=minPartialAge>TimeSpan.Zero && item.Kind=="incomplete" &&
                item.LastUsedUtc!=DateTime.MinValue && (nowUtc-item.LastUsedUtc)<minPartialAge;
            bool activeHfXet=item.Platform=="HuggingFace" && item.Kind=="cache" &&
                (hasFreshHfIncomplete || (minPartialAge>TimeSpan.Zero && item.LastUsedUtc!=DateTime.MinValue && (nowUtc-item.LastUsedUtc)<minPartialAge));
            item.Busy=IsPlatformBusy(item.Platform,result.ActiveProcesses)||item.Partial||freshPartial||activeHfXet;
        }

        result.TotalModels=result.Items.Count(x=>x.Kind=="model");
        result.LogicalBytes=result.Items.Sum(x=>x.LogicalBytes);
        result.TotalBytes=ComputeUniqueTotalBytes(result.Items,token,out result.SharedBytes,out var physicalEntries);
        // Preserve directory locality until physical IDs have been read.
        result.Items.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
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

        // Detect interrupted/partial Ollama downloads in blobs/ (e.g. sha256-<hex>-partial) not referenced by any manifest.
        var blobTotals=new ScanTotals();
        foreach(var blob in FastScanner.Walk(blobsDir,blobTotals,token,false,false,DateTime.MinValue,false)){
            token.ThrowIfCancellationRequested();
            if(blob.Directory||blob.Length<=0)continue;
            if(!blob.Name.StartsWith("sha256-",StringComparison.OrdinalIgnoreCase)||
               !blob.Name.Contains("-partial",StringComparison.OrdinalIgnoreCase))continue;
            if(refCounts.ContainsKey(blob.Path)||!seenPaths.Add(blob.Path))continue;
            result.Items.Add(new AiRadarItem{
                Platform="Ollama",
                Kind="incomplete",
                Format="ollama-partial",
                Name="Ollama · "+blob.Name,
                Expected=blob,Path=blob.Path,
                OllamaRoot=root,
                SizeBytes=blob.Length,
                UniqueBytes=blob.Length,
                LastUsedUtc=blob.Written,
                IsDirectory=false
            });
        }
        RecordTotals(result,"Ollama",blobTotals);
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
            bool downloading=false;
            DateTime latest=dir.Written;
            string largestWeight=null;
            long largestWeightSize=-1;

            foreach(var item in FastScanner.Walk(dir.Path,innerTotals,token,false,false,DateTime.MinValue,false)){
                if(item.Directory)continue;
                if(item.Written>latest)latest=item.Written;
                if(item.Name.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase)){
                    downloading=true;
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
                bool directOnly=!downloading&&innerTotals.Skipped!=0&&innerTotals.Errors==0&&innerTotals.CloudOnly==0&&
                    HasOnlyInternalHfSymlinks(dir.Path,token,out _,out _);
                result.Items.Add(new AiRadarItem{
                    Platform="HuggingFace",
                    Kind="model",
                    Format="hf-model",
                    InventoryOnly=downloading||innerTotals.Skipped!=0||innerTotals.Errors!=0||innerTotals.CloudOnly!=0,
                    DirectOnly=directOnly,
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

    static bool HasOnlyInternalHfSymlinks(string modelDir,CancellationToken token,out List<string> internalSymlinks,out bool hasIncomplete){
        internalSymlinks=new List<string>();
        hasIncomplete=false;
        try{
            if(string.IsNullOrWhiteSpace(modelDir)||!FileGuard.SafeDirectory(modelDir))return false;
            string normModel=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(modelDir)));
            string blobsDir=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.Combine(normModel,"blobs"))));
            string snapshotsDir=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.Combine(normModel,"snapshots"))));
            if(!Directory.Exists(FileGuard.NativePath(blobsDir))||!FileGuard.SafeDirectory(blobsDir))return false;
            string blobsPrefix=blobsDir+"\\";
            string snapshotsPrefix=snapshotsDir+"\\";
            var stack=new Stack<string>();
            stack.Push(normModel);
            while(stack.Count>0){
                token.ThrowIfCancellationRequested();
                string cur=stack.Pop();
                foreach(string entry in Directory.EnumerateFileSystemEntries(FileGuard.NativePath(cur))){
                    token.ThrowIfCancellationRequested();
                    string cleanEntry=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(entry));
                    var attr=File.GetAttributes(entry);
                    if((attr&FileAttributes.Directory)!=0){
                        if((attr&FileAttributes.ReparsePoint)!=0)return false;
                        stack.Push(cleanEntry);
                        continue;
                    }
                    if((attr&FileAttributes.ReparsePoint)!=0){
                        if(!cleanEntry.StartsWith(snapshotsPrefix,StringComparison.OrdinalIgnoreCase))return false;
                        var info=new FileInfo(entry);
                        string target=info.LinkTarget;
                        if(string.IsNullOrWhiteSpace(target))return false;
                        string resolved=Path.IsPathRooted(target)?target:Path.Combine(Path.GetDirectoryName(cleanEntry)??"",target);
                        resolved=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(resolved));
                        if(!resolved.StartsWith(blobsPrefix,StringComparison.OrdinalIgnoreCase))return false;
                        if(ProtectedPaths.IsVirtualDiskPath(resolved))return false;
                        internalSymlinks.Add(cleanEntry);
                        continue;
                    }
                    if(cleanEntry.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))hasIncomplete=true;
                }
            }
            return internalSymlinks.Count>0;
        }catch(OperationCanceledException){throw;}
        catch{return false;}
    }

    static List<ModelFile> EnumerateHfRegularFiles(string modelDir,CancellationToken token,out List<string> dirs,out List<string> symlinks,out bool hasIncomplete){
        dirs=new List<string>();
        var files=new List<ModelFile>();
        hasIncomplete=false;
        if(!HasOnlyInternalHfSymlinks(modelDir,token,out symlinks,out hasIncomplete))return null;
        try{
            string normModel=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(modelDir)));
            var stack=new Stack<string>();
            stack.Push(normModel);
            while(stack.Count>0){
                token.ThrowIfCancellationRequested();
                string cur=stack.Pop();
                foreach(string entry in Directory.EnumerateFileSystemEntries(FileGuard.NativePath(cur))){
                    token.ThrowIfCancellationRequested();
                    string cleanEntry=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(entry));
                    var attr=File.GetAttributes(entry);
                    if((attr&FileAttributes.Directory)!=0){
                        if((attr&FileAttributes.ReparsePoint)!=0)return null;
                        dirs.Add(cleanEntry);
                        stack.Push(cleanEntry);
                        continue;
                    }
                    if((attr&FileAttributes.ReparsePoint)!=0)continue;
                    var info=new FileInfo(entry);
                    string rel=cleanEntry.Length>normModel.Length?cleanEntry[(normModel.Length+1)..]:info.Name;
                    files.Add(new ModelFile{Path=cleanEntry,Relative=rel,Length=info.Length});
                }
            }
            return files;
        }catch(OperationCanceledException){throw;}
        catch{return null;}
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
                bool block=value.StartsWith('|')||value.StartsWith('>');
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
                    if(value.StartsWith('[')&&value.EndsWith(']')){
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

    static void ScanDockerModelRunner(string root,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        string manifestsDir=Path.Combine(root,"manifests");
        string blobsDir=Path.Combine(root,"blobs","sha256");
        if(!FileGuard.SafeDirectory(root))return;
        var parsed=new List<(ScanEntry entry,List<string> blobs)>();
        var refCount=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(manifestsDir)&&FileGuard.SafeDirectory(manifestsDir)&&Directory.Exists(blobsDir)&&FileGuard.SafeDirectory(blobsDir)){
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(manifestsDir,totals,token,false,false,DateTime.MinValue,false)){
                if(entry.Directory||!seenPaths.Add(entry.Path))continue;
                if(!TryParseOciManifest(entry.Path,blobsDir,out var blobs))continue;
                parsed.Add((entry,blobs));
                foreach(var blob in blobs)refCount[blob]=refCount.TryGetValue(blob,out int n)?n+1:1;
            }
            RecordTotals(result,"Docker Model Runner",totals);
        }
        var trackedBlobs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (entry,blobs) in parsed){
            var blocks=new List<ScanEntry>();
            long totalBytes=entry.Length,uniqueBytes=entry.Length;
            int shared=0;
            bool incomplete=false;
            string primary=null;
            long largest=-1;
            DateTime latest=entry.Written;
            foreach(var blobPath in blobs){
                trackedBlobs.Add(blobPath);
                if(!File.Exists(blobPath)){incomplete=true;continue;}
                try{
                    var captured=FileGuard.Capture(blobPath,allowHardLinks:true);
                    blocks.Add(captured);
                    totalBytes+=captured.Length;
                    if(captured.Written>latest)latest=captured.Written;
                    if(captured.Length>largest){largest=captured.Length;primary=blobPath;}
                    if(refCount[blobPath]>1)shared++;
                    else uniqueBytes+=captured.Length;
                }catch{incomplete=true;}
            }
            result.Items.Add(new AiRadarItem{
                Platform="Docker Model Runner",
                Kind="model",
                Format="oci",
                Name=FormatOllamaName(manifestsDir,entry.Path),
                Expected=entry,Path=entry.Path,
                Blocks=blocks.ToArray(),
                InventoryOnly=true,
                SizeBytes=totalBytes,
                UniqueBytes=uniqueBytes,
                LastUsedUtc=latest,
                PrimaryWeightPath=primary,
                SharedBlobCount=shared,
                IsDirectory=false,
                Partial=incomplete
            });
        }
        if(parsed.Count==0&&Directory.Exists(blobsDir)&&FileGuard.SafeDirectory(blobsDir)){
            var blobTotals=new ScanTotals();
            foreach(var blob in FastScanner.Walk(blobsDir,blobTotals,token,false,false,DateTime.MinValue,false)){
                if(blob.Directory||blob.Length<10L*1024*1024||!seenPaths.Add(blob.Path))continue;
                string magic=TryDetectWeightMagic(blob.Path);
                if(magic==null)continue;
                result.Items.Add(new AiRadarItem{
                    Platform="Docker Model Runner",
                    Kind="model",
                    Format=magic,
                    Name=blob.Name.Length>16?string.Concat(blob.Name.AsSpan(0,16),"…"):blob.Name,
                    Expected=blob,Path=blob.Path,
                    InventoryOnly=true,
                    SizeBytes=blob.Length,
                    UniqueBytes=blob.Length,
                    LastUsedUtc=blob.Written,
                    PrimaryWeightPath=blob.Path,
                    IsDirectory=false
                });
            }
            RecordTotals(result,"Docker Model Runner",blobTotals);
        }
    }

    static bool TryParseOciManifest(string manifestPath,string blobsSha256Dir,out List<string> blobs){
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
                   digest.ValueKind!=JsonValueKind.String||!IsValidSha256Digest(digest.GetString(),out var blobName))return false;
                string hex=blobName.Substring(7); // strip "sha256-"
                string plain=Path.Combine(blobsSha256Dir,hex);
                unique.Add(File.Exists(plain)?plain:Path.Combine(blobsSha256Dir,blobName));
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

    static bool IsProjectorFile(string fileName)=>
        fileName.StartsWith("mmproj-",StringComparison.OrdinalIgnoreCase)||
        fileName.StartsWith("mtp-",StringComparison.OrdinalIgnoreCase)||
        (fileName.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)&&
         fileName.Contains("mmproj",StringComparison.OrdinalIgnoreCase));

    static bool IsOnnxDataFile(string fileName)=>
        fileName.EndsWith(".onnx.data",StringComparison.OrdinalIgnoreCase)||
        fileName.EndsWith(".onnx_data",StringComparison.OrdinalIgnoreCase);

    static bool IsPartialWeightDownload(string fileName){
        string[] partialSuffixes=[".part",".download",".tmp",".incomplete"];
        foreach(string suffix in partialSuffixes){
            if(!fileName.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))continue;
            string inner=fileName.Substring(0,fileName.Length-suffix.Length);
            if(IsOnnxDataFile(inner))return true;
            string innerExt=Path.GetExtension(inner);
            if(ModelExtensions.Contains(innerExt))return true;
        }
        return false;
    }

    static void ScanWeightDirectory(string root,string platform,HashSet<string> allowedExtensions,long minBytes,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token,bool skipComfyOutput=false,string[] protectedComfyOutputs=null,bool inventoryOnly=false){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        var totals=new ScanTotals();
        var byDir=new Dictionary<string,List<ScanEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue,false,includeCloud:true)){
            token.ThrowIfCancellationRequested();
            if(item.Directory)continue;
            if((skipComfyOutput||protectedComfyOutputs!=null)&&IsProtectedComfyOutput(item.Path,protectedComfyOutputs))continue;
            string dir=Path.GetDirectoryName(item.Path)??root;
            if(!byDir.TryGetValue(dir,out var list))byDir[dir]=list=new List<ScanEntry>();
            list.Add(item);
        }
        foreach(var (_,files) in byDir){
            token.ThrowIfCancellationRequested();
            var consumed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var shardGroups=new Dictionary<(string Base,string Ext),(int Total,List<(int Idx,ScanEntry Entry)> Shards)>();
            var projectors=new List<ScanEntry>();
            var onnxFiles=new List<ScanEntry>();
            var partialDownloads=new List<ScanEntry>();
            var standalone=new List<(ScanEntry Entry,string Format)>();

            foreach(var item in files){
                if(IsPartialWeightDownload(item.Name)){
                    if(item.LogicalBytes>=minBytes)partialDownloads.Add(item);
                    continue;
                }
                string ext=Path.GetExtension(item.Name);
                if(IsProjectorFile(item.Name)&&allowedExtensions.Contains(".gguf")){
                    projectors.Add(item);
                    continue;
                }
                var m=item.Name.Contains("-of-",StringComparison.OrdinalIgnoreCase)?ShardRegex.Match(item.Name):Match.Empty;
                if(m.Success&&allowedExtensions.Contains(m.Groups["ext"].Value)){
                    string baseName=m.Groups["base"].Value;
                    string shardExt=m.Groups["ext"].Value.ToLowerInvariant();
                    int idx=int.Parse(m.Groups["idx"].Value,System.Globalization.CultureInfo.InvariantCulture);
                    int total=int.Parse(m.Groups["total"].Value,System.Globalization.CultureInfo.InvariantCulture);
                    var key=(baseName.ToLowerInvariant(),shardExt);
                    if(!shardGroups.TryGetValue(key,out var grp))shardGroups[key]=grp=(total,new List<(int,ScanEntry)>());
                    grp.Shards.Add((idx,item));
                    continue;
                }
                if(ext.Equals(".onnx",StringComparison.OrdinalIgnoreCase)&&allowedExtensions.Contains(".onnx")){
                    onnxFiles.Add(item);
                    continue;
                }
                if(IsOnnxDataFile(item.Name)||item.Name.EndsWith(".index.json",StringComparison.OrdinalIgnoreCase))
                    continue;
                string format=null;
                if(allowedExtensions.Contains(ext)){
                    if(ext.Equals(".bin",StringComparison.OrdinalIgnoreCase)){
                        if(item.LogicalBytes>100L*1024*1024)format="bin";
                        else if(item.LogicalBytes>=minBytes&&!item.CloudOnly)format=TryDetectWeightMagic(item.Path);
                    }else if(item.LogicalBytes>=minBytes){
                        format=ext.TrimStart('.').ToLowerInvariant();
                    }
                }else if(string.IsNullOrEmpty(ext)&&item.LogicalBytes>=minBytes&&!item.CloudOnly){
                    format=TryDetectWeightMagic(item.Path);
                }
                if(format!=null)standalone.Add((item,format));
            }

            // Count primary GGUF models in this directory to decide exclusive vs shared mmproj ownership.
            int ggufModels=shardGroups.Keys.Count(k=>k.Ext==".gguf")+standalone.Count(s=>s.Format=="gguf");
            bool attachProjectors=!inventoryOnly&&ggufModels==1&&projectors.Count>0;

            void AddBundle(ScanEntry primary,List<ScanEntry> companions,string format,string displayName,bool isComponent=false,bool forceReadOnly=false){
                var all=new List<ScanEntry>(1+companions.Count){primary};
                all.AddRange(companions);
                foreach(var f in all)if(seenPaths.Contains(f.Path))return;
                foreach(var f in all){seenPaths.Add(f.Path);consumed.Add(f.Path);}
                long diskBytes=0,logicalBytes=0;
                DateTime latest=primary.Written;
                bool anyCloud=false;
                foreach(var f in all){
                    diskBytes+=f.Length;
                    logicalBytes+=f.LogicalBytes;
                    if(f.Written>latest)latest=f.Written;
                    if(f.CloudOnly)anyCloud=true;
                }
                if(logicalBytes<minBytes)return;
                result.Items.Add(new AiRadarItem{
                    Platform=platform,
                    Kind=isComponent?"component":"model",
                    InventoryOnly=inventoryOnly||forceReadOnly||format=="basalt",
                    Format=format,
                    Name=displayName,
                    Expected=primary,Path=primary.Path,
                    Blocks=companions.ToArray(),
                    LogicalBytesOverride=anyCloud?logicalBytes:null,
                    Unverified=anyCloud,
                    SizeBytes=diskBytes,
                    UniqueBytes=diskBytes,
                    LastUsedUtc=latest,
                    PrimaryWeightPath=primary.Path,
                    IsDirectory=false
                });
            }

            // 1. Sharded GGUF & Safetensors bundles (plus .index.json and exclusive mmproj)
            foreach(var ((_,shardExt),(total,shards)) in shardGroups){
                shards.Sort((a,b)=>a.Idx.CompareTo(b.Idx));
                var ordered=shards.Select(s=>s.Entry).ToList();
                var primary=ordered[0];
                var companions=ordered.Skip(1).ToList();
                var firstMatch=ShardRegex.Match(primary.Name);
                string rawBase=firstMatch.Groups["base"].Value;
                int totalWidth=firstMatch.Groups["total"].Value.Length;
                if(shardExt is ".safetensors" or ".bin"){
                    var indexFile=files.FirstOrDefault(f=>
                        f.Name.Equals(rawBase+shardExt+".index.json",StringComparison.OrdinalIgnoreCase)||
                        (shardExt==".safetensors"&&shardGroups.Keys.Count(k=>k.Ext==".safetensors")==1&&f.Name.Equals("model.safetensors.index.json",StringComparison.OrdinalIgnoreCase)));
                    if(indexFile!=null&&!consumed.Contains(indexFile.Path))companions.Add(indexFile);
                }
                bool withMmproj=attachProjectors&&shardExt==".gguf";
                if(withMmproj)companions.AddRange(projectors);
                string shardTag=ordered.Count==total?$"{ordered.Count} shards":$"{ordered.Count}/{total} shards";
                string label=$"{rawBase}{shardExt} ({shardTag}{(withMmproj?" + mmproj":"")})";
                bool complete=ordered.Count==total&&shards.Select((s,i)=>{
                    var sm=ShardRegex.Match(s.Entry.Name);
                    return s.Idx==i+1&&
                        sm.Groups["total"].Value.Length==totalWidth&&
                        int.Parse(sm.Groups["total"].Value,System.Globalization.CultureInfo.InvariantCulture)==total;
                }).All(ok=>ok);
                AddBundle(primary,companions,shardExt.TrimStart('.'),label,forceReadOnly:!complete);
            }

            // 2. ONNX models + external weight data (.onnx.data / .onnx_data / <stem>.data)
            foreach(var onnx in onnxFiles){
                string stem=Path.GetFileNameWithoutExtension(onnx.Name);
                var dataFiles=files.Where(f=>!consumed.Contains(f.Path)&&(
                    f.Name.Equals(onnx.Name+".data",StringComparison.OrdinalIgnoreCase)||
                    f.Name.Equals(stem+".onnx_data",StringComparison.OrdinalIgnoreCase)||
                    f.Name.Equals(stem+".data",StringComparison.OrdinalIgnoreCase)||
                    (onnxFiles.Count==1&&IsOnnxDataFile(f.Name)))).ToList();
                long combinedLogical=onnx.LogicalBytes+dataFiles.Sum(d=>d.LogicalBytes);
                if(combinedLogical<minBytes)continue;
                string label=dataFiles.Count>0?$"{onnx.Name} (+ data)":onnx.Name;
                AddBundle(onnx,dataFiles,"onnx",label);
            }

            // 3. Standalone weights (+ exclusive mmproj for single GGUF in directory)
            foreach(var (entry,format) in standalone){
                var companions=new List<ScanEntry>();
                bool withMmproj=attachProjectors&&format=="gguf";
                if(withMmproj)companions.AddRange(projectors);
                string label=withMmproj?$"{entry.Name} (+ mmproj)":entry.Name;
                AddBundle(entry,companions,format,label);
            }

            // 4. Remaining projectors (shared across 2+ GGUFs -> read-only component; orphaned -> deletable component)
            if(!attachProjectors){
                foreach(var proj in projectors){
                    if(consumed.Contains(proj.Path))continue;
                    bool sharedWithModels=inventoryOnly||ggufModels>0;
                    AddBundle(proj,[],"gguf",proj.Name,isComponent:true,forceReadOnly:sharedWithModels);
                }
            }

            // 5. Interrupted weight downloads (*.gguf.part, *.safetensors.download, etc.)
            foreach(var part in partialDownloads){
                if(consumed.Contains(part.Path)||!seenPaths.Add(part.Path))continue;
                result.Items.Add(new AiRadarItem{
                    Platform=platform,
                    Kind="incomplete",
                    Format="partial-download",
                    Name=part.Name,
                    Expected=part,Path=part.Path,
                    InventoryOnly=inventoryOnly,
                    Unverified=part.CloudOnly,
                    SizeBytes=part.Length,
                    UniqueBytes=part.Length,
                    LastUsedUtc=part.Written,
                    IsDirectory=false
                });
            }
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
        var buffer=ArrayPool<byte>.Shared.Rent(SampleWindow);
        try{
            long last=Math.Max(0,stream.Length-SampleWindow);
            foreach(long offset in new[]{0L,last/2,last}){
                token.ThrowIfCancellationRequested();
                stream.Position=offset;
                int count=(int)Math.Min(SampleWindow,stream.Length-offset);
                stream.ReadExactly(buffer,0,count);
                hash.AppendData(buffer,0,count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    static string ComputeFileSha256(string path,CancellationToken token){
        const int BufferSize=262144;
        using var verified=FileGuard.OpenRegularRead(path,false,true,sequentialScan:true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{
            int read;
            while((read=verified.Stream.Read(buffer,0,BufferSize))>0){
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    static string HashText(string value){
        var enc=System.Text.Encoding.UTF8;
        int maxBytes=enc.GetMaxByteCount(value.Length);
        Span<byte> digest=stackalloc byte[32];
        if(maxBytes<=256){
            Span<byte> buffer=stackalloc byte[maxBytes];
            int written=enc.GetBytes(value.AsSpan(),buffer);
            SHA256.HashData(buffer[..written],digest);
        }else{
            SHA256.HashData(enc.GetBytes(value),digest);
        }
        return Convert.ToHexStringLower(digest);
    }

    static string HashKeyAndLength(string key,long length){
        if(key.Length>120)return HashText(key+":"+length);
        Span<byte> buf=stackalloc byte[192];
        int written=System.Text.Encoding.UTF8.GetBytes(key.AsSpan(),buf);
        buf[written++]=(byte)':';
        if(!System.Buffers.Text.Utf8Formatter.TryFormat(length,buf[written..],out int lenBytes))
            return HashText(key+":"+length);
        Span<byte> digest=stackalloc byte[32];
        SHA256.HashData(buf[..(written+lenBytes)],digest);
        return Convert.ToHexStringLower(digest);
    }

    static string PhysicalFileKey(string path){
        if(FileGuard.TryGetFileIdentity(path,out var key,out _))
            return "id:"+key.Key;
        return "path:"+FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).ToUpperInvariant();
    }

    static List<ModelFile> ModelFiles(AiRadarItem item,CancellationToken token){
        var files=new List<ModelFile>();
        if(!item.IsDirectory&&item.Blocks is {Length:>0}) {
            if(item.Partial&&item.Platform is "Ollama" or "Docker Model Runner")return null;
            try {
                if(string.IsNullOrWhiteSpace(item.Path)||!File.Exists(item.Path))return null;
                files.Add(new ModelFile{Path=item.Path,Length=new FileInfo(item.Path).Length});
                foreach(var block in item.Blocks) {
                    if(block==null||string.IsNullOrWhiteSpace(block.Path)||!File.Exists(block.Path))return null;
                    files.Add(new ModelFile{Path=block.Path,Length=block.Length});
                }
                return files.Count==0?null:files;
            }catch{return null;}
        }
        if(item.IsDirectory) {
            if(string.IsNullOrWhiteSpace(item.Path)||!FileGuard.SafeDirectory(item.Path))return null;
            if(item.Format=="hf-model"&&item.DirectOnly){
                var hfFiles=EnumerateHfRegularFiles(item.Path,token,out _,out _,out bool hasInc);
                if(hfFiles==null)return null;
                if(hasInc)item.InventoryOnly=true;
                return hfFiles;
            }
            string trimmed=item.Path.TrimEnd('\\','/');
            var totals=new ScanTotals();
            try {
                foreach(var entry in FastScanner.Walk(trimmed,totals,token,false,false,DateTime.MinValue,false)) {
                    token.ThrowIfCancellationRequested();
                    if(entry.Directory)continue;
                    if(item.Format=="hf-model"&&entry.Name.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase)){item.InventoryOnly=true;continue;}
                    string relative=entry.Path.Length>trimmed.Length?entry.Path.Substring(trimmed.Length).TrimStart('\\','/'):entry.Name;
                    files.Add(new ModelFile{Path=entry.Path,Relative=relative,Length=entry.Length});
                }
            }catch(OperationCanceledException){throw;}
            catch{return null;}
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0||totals.CloudOnly!=0)return null;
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

    static ModelIdentity ModelSignature(AiRadarItem item,CancellationToken token,bool sample=false,bool useCachedSingleFile=false){
        if(item.CloudOnly)return null;
        if(useCachedSingleFile&&!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)&&
           item.Expected!=null&&!string.IsNullOrEmpty(item.PhysicalKey)&&!string.IsNullOrEmpty(item.Path)){
            string singleHash;
            try{singleHash=sample?ComputeSampleSha256(item.Path,token):ComputeFileSha256(item.Path,token);}
            catch(OperationCanceledException){throw;}
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            return new ModelIdentity{
                ContentHash=HashText("\n"+item.SizeBytes+"\n"+singleHash),
                PhysicalSignature=HashText(item.PhysicalKey),
                Bytes=item.SizeBytes
            };
        }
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
        out Dictionary<string,PhysicalBlobEntry> physicalEntries){
        var physical=new Dictionary<string,long>(items.Count,StringComparer.Ordinal);
        var entries=new Dictionary<string,PhysicalBlobEntry>(items.Count,StringComparer.Ordinal);
        physicalEntries=entries;
        var shared=new HashSet<string>(StringComparer.Ordinal);
        using var identities=new FileGuard.IdentityReader();
        string RecordPhysical(AiRadarItem item,string path,long length,string key,uint links){
            if(links>1){item.Linked=true;shared.Add(key);}
            if(!physical.TryAdd(key,length))shared.Add(key);
            int safeLinks=Math.Max(1,(int)Math.Min(int.MaxValue,links));
            if(!entries.TryGetValue(key,out var entry)){
                entry=new PhysicalBlobEntry{
                    Bytes=length,
                    Links=safeLinks,
                    FirstRef=item.Id,
                    Paths=links>1?new HashSet<string>(StringComparer.OrdinalIgnoreCase):null
                };
                entries[key]=entry;
            }else{
                if(safeLinks>entry.Links){
                    entry.Links=safeLinks;
                    entry.Paths??=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                entry.AddRef(item.Id);
            }
            entry.Paths?.Add(path);
            if(ProtectedPaths.IsVirtualDiskPath(path))item.Unverified=true;
            return key;
        }
        List<int> singleIndices=null;
        for(int idx=0;idx<items.Count;idx++){
            var item=items[idx];
            if(!item.CloudOnly&&!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                singleIndices??=new List<int>(items.Count);
                singleIndices.Add(idx);
            }
        }
        int singleCount=singleIndices?.Count??0;
        if(singleIndices!=null&&singleCount>=64&&DuplicateFinder.HashParallelism(items[singleIndices[0]].Path) is int probeParallelism and >1){
            var probed=new (bool Ok,FileGuard.FileKey Id,uint Links,long Length)[singleCount];
            var indices=singleIndices;
            int chunk=(singleCount+probeParallelism-1)/probeParallelism;
            System.Threading.Tasks.Parallel.For(0,probeParallelism,new System.Threading.Tasks.ParallelOptions{
                CancellationToken=token,MaxDegreeOfParallelism=probeParallelism
            },worker=>{
                int start=worker*chunk;
                int end=Math.Min(singleCount,start+chunk);
                if(start>=end)return;
                using var reader=new FileGuard.IdentityReader();
                for(int k=start;k<end;k++){
                    token.ThrowIfCancellationRequested();
                    var item=items[indices[k]];
                    bool ok=reader.TryRead(item.Path,out var id,out var links,out long len);
                    probed[k]=(ok,id,links,len);
                }
            });
            int pIdx=0;
            for(int idx=0;idx<items.Count;idx++){
                token.ThrowIfCancellationRequested();
                var item=items[idx];
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    var res=probed[pIdx++];
                    if(!res.Ok){item.Unverified=true;continue;}
                    string key=res.Id.Key;
                    item.PhysicalKey="id:"+key;
                    RecordPhysical(item,item.Path,res.Length,key,res.Links);
                    item.Fingerprint=HashKeyAndLength(key,res.Length);
                    continue;
                }
                var files=ModelFiles(item,token);
                if(files==null){item.Unverified=true;continue;}
                var keys=new List<string>(files.Count);
                foreach(var file in files){
                    if(!identities.TryRead(file.Path,out var id,out var links)){
                        item.Unverified=true;
                        continue;
                    }
                    string k=id.Key;
                    RecordPhysical(item,file.Path,file.Length,k,links);
                    keys.Add(k+":"+file.Length);
                }
                if(keys.Count>1)keys.Sort(StringComparer.Ordinal);
                item.Fingerprint=HashText(keys.Count==1?keys[0]:string.Join("\n",keys));
            }
        }else{
            foreach(var item in items){
                token.ThrowIfCancellationRequested();
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    if(!identities.TryRead(item.Path,out var singleId,out var singleLinks,out long singleLength)){
                        item.Unverified=true;
                        continue;
                    }
                    string key=singleId.Key;
                    item.PhysicalKey="id:"+key;
                    RecordPhysical(item,item.Path,singleLength,key,singleLinks);
                    item.Fingerprint=HashKeyAndLength(key,singleLength);
                    continue;
                }
                var files=ModelFiles(item,token);
                if(files==null){item.Unverified=true;continue;}
                var keys=new List<string>(files.Count);
                foreach(var file in files){
                    if(!identities.TryRead(file.Path,out var id,out var links)){
                        item.Unverified=true;
                        continue;
                    }
                    string k=id.Key;
                    RecordPhysical(item,file.Path,file.Length,k,links);
                    keys.Add(k+":"+file.Length);
                }
                if(keys.Count>1)keys.Sort(StringComparer.Ordinal);
                item.Fingerprint=HashText(keys.Count==1?keys[0]:string.Join("\n",keys));
            }
        }
        sharedBytes=shared.Sum(key=>physical[key]);
        return physical.Values.Sum();
    }

    internal static void VerifyPlan(AiRadarItem[] chosen,IEnumerable<AiRadarItem> all,CancellationToken token,bool confirmAllCopies=false,bool direct=false){
        ValidateKeeperSelection(chosen,all,confirmAllCopies);
        var groups=chosen.Select(x=>x.DuplicateGroup).Where(g=>!string.IsNullOrEmpty(g)).ToHashSet();
        foreach(var item in all.Where(x=>chosen.Contains(x)||groups.Contains(x.DuplicateGroup))){
            token.ThrowIfCancellationRequested();
            var before=item.Fingerprint;
            bool eligible=direct?item.CanDirectDelete:item.Reviewable;
            if(!eligible||before==null)throw new InvalidOperationException();
            ComputeUniqueTotalBytes([item],token,out _,out _);
            eligible=direct?item.CanDirectDelete:item.Reviewable;
            if(!eligible||item.Fingerprint!=before){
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
            var groupList=sizeGroup.ToList();
            int parallelism=DuplicateFinder.HashParallelism(groupList[0].Path);
            // Sampling only rejects mismatches. Groups and reclaim plans require full SHA-256.
            List<AiRadarItem> candidates=groupList;
            if(sizeGroup.Key>3*SampleWindow){
                var sampled=new List<(AiRadarItem item,string hash)>(groupList.Count);
                if(parallelism>1&&groupList.Count>=2){
                    System.Threading.Tasks.Parallel.ForEach(groupList,new System.Threading.Tasks.ParallelOptions{
                        CancellationToken=token,MaxDegreeOfParallelism=parallelism
                    },item=>{
                        string h=ModelSignature(item,token,sample:true,useCachedSingleFile:true)?.ContentHash;
                        if(h!=null)lock(sampled)sampled.Add((item,h));
                    });
                }else{
                    foreach(var item in groupList){
                        token.ThrowIfCancellationRequested();
                        string h=ModelSignature(item,token,sample:true,useCachedSingleFile:true)?.ContentHash;
                        if(h!=null)sampled.Add((item,h));
                    }
                }
                candidates=sampled.GroupBy(x=>x.hash,StringComparer.Ordinal).Where(g=>g.Count()>1).SelectMany(g=>g.Select(x=>x.item)).ToList();
            }
            if(candidates.Count<2)continue;
            var entries=new List<(AiRadarItem item,ModelIdentity identity)>(candidates.Count);
            if(parallelism>1&&candidates.Count>=2){
                System.Threading.Tasks.Parallel.ForEach(candidates,new System.Threading.Tasks.ParallelOptions{
                    CancellationToken=token,MaxDegreeOfParallelism=parallelism
                },item=>{
                    var identity=ModelSignature(item,token,sample:false,useCachedSingleFile:true);
                    if(identity!=null)lock(entries)entries.Add((item,identity));
                });
            }else{
                foreach(var item in candidates){
                    token.ThrowIfCancellationRequested();
                    var identity=ModelSignature(item,token,sample:false,useCachedSingleFile:true);
                    if(identity!=null)entries.Add((item,identity));
                }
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
        Action<int,int,long,long,string> onProgress=null,
        TimeSpan? partialMinAge=null){
        if(selected==null||selected.Length==0)return new(0,0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        var active=(activeProcessProvider??DetectActiveProcesses)();
        var effectivePartialMinAge=partialMinAge??TimeSpan.FromMinutes(DefaultPartialDownloadMinAgeMinutes);
        foreach(var item in selected){
            if(item==null||!item.Reviewable)
                throw new IOException("Protected AI item cannot be quarantined.");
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

        var ollama=selected.Where(x=>x.Platform=="Ollama"&&x.Kind=="model").ToArray();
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
        foreach(var item in selected.Where(x=>!(x.Platform=="Ollama"&&x.Kind=="model"))){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            string targetPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)).TrimEnd('\\');
            if(item.Platform=="Ollama"&&item.Kind=="incomplete"&&!string.IsNullOrWhiteSpace(item.OllamaRoot)&&
               References(item.OllamaRoot).Contains(targetPath)){
                preservedShared++;doneItems++;Report(item.Name,freed,force:true);continue;
            }
            if(IsProtectedComfyOutput(targetPath,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
            if(rules.Matches(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            if(item.IsDirectory){
                if(!FileGuard.SafeDirectory(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Platform=="HuggingFace" && item.Kind=="cache"){
                    var liveTotals=new ScanTotals();
                    var liveNow=DateTime.UtcNow;
                    foreach(var liveEntry in FastScanner.Walk(targetPath,liveTotals,token,false,false,DateTime.MinValue,false)){
                        if(!liveEntry.Directory && liveEntry.Written!=DateTime.MinValue && (liveNow-liveEntry.Written)<effectivePartialMinAge)
                            throw new IOException("Active HuggingFace Xet cache cannot be quarantined yet.");
                    }
                }
                string parent=Path.GetDirectoryName(targetPath);
                if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var parentTotals=new ScanTotals();
                var entry=FastScanner.Walk(parent,parentTotals,token,true,false,DateTime.MaxValue,true)
                    .FirstOrDefault(f=>f.Directory&&string.Equals(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(f.Path)).TrimEnd('\\'),targetPath,StringComparison.OrdinalIgnoreCase));
                if(entry==null){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var rec=store.QuarantineDirectory(item.Expected,f=>{
                    if(IsProtectedComfyOutput(f.Path,item.ProtectedComfyOutputs))throw new IOException("ComfyUI output is protected user data.");
                    if(item.Format=="hf-model"&&f.Path.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))throw new IOException("changedSinceScan");
                    if(rules.Matches(f.Path))throw new IOException("Excluded file inside target.");
                },token,QuarantineKind.AiModel);
                freed+=rec.SizeBytes;
                quarantined++;
            }else if(item.Blocks is {Length:>0}){
                var members=new List<ScanEntry>(1+item.Blocks.Length){item.Expected};
                members.AddRange(item.Blocks);
                bool valid=true;
                foreach(var member in members){
                    string mp=Normal(member.Path);
                    if(IsProtectedComfyOutput(mp,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
                    if(rules.Matches(mp)||!File.Exists(mp)){valid=false;break;}
                }
                if(!valid){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                string bundleGroup=Guid.NewGuid().ToString("N");
                foreach(var member in members){
                    token.ThrowIfCancellationRequested();
                    long baseBytes=freed;
                    var rec=store.QuarantineFile(member,null,QuarantineKind.AiModel,token,
                        onBytesProgress:(copied,_)=>Report(item.Name,baseBytes+copied),groupId:bundleGroup);
                    freed+=rec.SizeBytes;
                    quarantined++;
                }
            }else{
                string nativeTarget=FileGuard.NativePath(targetPath);
                if(!File.Exists(nativeTarget)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Kind=="incomplete"){
                    var liveWritten=File.GetLastWriteTimeUtc(nativeTarget);
                    if(liveWritten!=DateTime.MinValue && (DateTime.UtcNow-liveWritten)<effectivePartialMinAge)
                        throw new IOException("Fresh partial download cannot be quarantined yet.");
                }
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

    static long DeleteFileSafeWithExpected(ScanEntry expected,CancellationToken token){
        token.ThrowIfCancellationRequested();
        string path=FileGuard.NormalizePath(expected.Path);
        long len=expected.Length;
        using var open=FileGuard.OpenForQuarantine(path,expected,true);
        if(open.Length>0)len=open.Length;
        FileGuard.ClearReadOnlyOnHandle(open.Handle,open.Attributes,path);
        FileGuard.DeleteOpenHandle(open.Handle);
        return len;
    }

    internal static AiQuarantineOutcome DeleteSelected(
        AiRadarItem[] selected,
        Exclusions rules,
        CancellationToken token,
        Func<string[]> activeProcessProvider=null,
        Action<int,int,long,long,string> onProgress=null,
        TimeSpan? partialMinAge=null,
        Action<long> onDeleted=null){
        if(selected==null||selected.Length==0)return new(0,0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        var active=(activeProcessProvider??DetectActiveProcesses)();
        var effectivePartialMinAge=partialMinAge??TimeSpan.FromMinutes(DefaultPartialDownloadMinAgeMinutes);
        foreach(var item in selected){
            if(item==null||!item.CanDirectDelete)
                throw new IOException("Protected AI item cannot be deleted.");
            if(IsPlatformBusy(item.Platform,active))
                throw new IOException($"Active AI process blocks deletion for {item.Platform}.");
        }

        // Probe every member before starting an irreversible bundle. Each actual
        // removal repeats the identity, timestamps, link and stream checks.
        var checkedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in selected){
            if(item.IsDirectory||rules.Matches(Normal(item.Path)))continue;
            foreach(var member in item.Blocks.Prepend(item.Expected)){
                token.ThrowIfCancellationRequested();
                if(member==null||!member.HasIdentity)throw new IOException("changedSinceScan");
                string path=Normal(member.Path);
                if(rules.Matches(path)||!checkedPaths.Add(path))continue;
                if(IsProtectedComfyOutput(path,item.ProtectedComfyOutputs)||ProtectedPaths.IsVirtualDiskPath(path))
                    throw new IOException("protectedPath");
                using var probe=FileGuard.OpenForQuarantine(path,member,true);
            }
        }

        long freed=0;
        void Delete(ScanEntry entry){
            long bytes=DeleteFileSafeWithExpected(entry,token);
            freed+=bytes;
            onDeleted?.Invoke(bytes);
        }
        long totalPlanned=selected.Sum(x=>x.UniqueBytes);
        int doneItems=0;
        int deleted=0;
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

        var ollama=selected.Where(x=>x.Platform=="Ollama"&&x.Kind=="model").ToArray();
        var final=ollama.Where(x=>!rules.Matches(Normal(x.Path))).ToArray();
        skipped+=ollama.Length-final.Length;
        doneItems+=ollama.Length-final.Length;
        var roots=final.GroupBy(x=>x.OllamaRoot,StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var root in roots)References(root.Key);
        foreach(var item in final){
            Report(item.Name,freed,force:true);
            Delete(item.Expected);
            deleted++;
            doneItems++;
        }
        foreach(var root in roots){
            foreach(var block in root.SelectMany(x=>x.Blocks).DistinctBy(x=>Normal(x.Path),StringComparer.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                string bp=Normal(block.Path);
                if(rules.Matches(bp)){skipped++;continue;}
                if(References(root.Key).Contains(bp)){preservedShared++;continue;}
                Delete(block);
                deleted++;
            }
            Report("Ollama",freed,force:true);
        }
        foreach(var item in selected.Where(x=>!(x.Platform=="Ollama"&&x.Kind=="model"))){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            string targetPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)).TrimEnd('\\');
            if(item.Platform=="Ollama"&&item.Kind=="incomplete"&&!string.IsNullOrWhiteSpace(item.OllamaRoot)&&
               References(item.OllamaRoot).Contains(targetPath)){
                preservedShared++;doneItems++;Report(item.Name,freed,force:true);continue;
            }
            if(ProtectedPaths.IsVirtualDiskPath(targetPath))throw new InvalidOperationException("Virtual disk path cannot be deleted.");
            if(IsProtectedComfyOutput(targetPath,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
            if(rules.Matches(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            if(item.IsDirectory){
                if(!FileGuard.SafeDirectory(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Platform=="HuggingFace" && item.Kind=="cache"){
                    var liveTotals=new ScanTotals();
                    var liveNow=DateTime.UtcNow;
                    foreach(var liveEntry in FastScanner.Walk(targetPath,liveTotals,token,false,false,DateTime.MinValue,false)){
                        if(!liveEntry.Directory && liveEntry.Written!=DateTime.MinValue && (liveNow-liveEntry.Written)<effectivePartialMinAge)
                            throw new IOException("Active HuggingFace Xet cache cannot be deleted yet.");
                    }
                }
                if(item.Format=="hf-model"&&item.DirectOnly){
                    var hfFiles=EnumerateHfRegularFiles(targetPath,token,out var subDirs,out var symlinks,out bool hasInc);
                    if(hfFiles==null||hasInc)throw new IOException("changedSinceScan");
                    foreach(var f in hfFiles){
                        if(IsProtectedComfyOutput(f.Path,item.ProtectedComfyOutputs))throw new IOException("ComfyUI output is protected user data.");
                        if(rules.Matches(f.Path))throw new IOException("Excluded file inside target.");
                    }
                    // Unlink verified internal file symlinks in snapshots\ first without following targets.
                    string blobsPrefix=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.Combine(targetPath,"blobs"))))+"\\";
                    foreach(var link in symlinks){
                        token.ThrowIfCancellationRequested();
                        string nativeLink=FileGuard.NativePath(link);
                        var attr=File.GetAttributes(nativeLink);
                        if((attr&FileAttributes.ReparsePoint)==0||(attr&FileAttributes.Directory)!=0)throw new IOException("changedSinceScan");
                        string target=new FileInfo(nativeLink).LinkTarget;
                        if(string.IsNullOrWhiteSpace(target))throw new IOException("changedSinceScan");
                        string resolved=Path.IsPathRooted(target)?target:Path.Combine(Path.GetDirectoryName(link)??"",target);
                        resolved=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(resolved));
                        if(!resolved.StartsWith(blobsPrefix,StringComparison.OrdinalIgnoreCase))throw new IOException("changedSinceScan");
                        File.Delete(nativeLink);
                    }
                    foreach(var f in hfFiles){
                        token.ThrowIfCancellationRequested();
                        var expected=FileGuard.Capture(f.Path,allowHardLinks:false);
                        Delete(expected);
                        Report(item.Name,freed);
                    }
                    foreach(var dir in subDirs.OrderByDescending(d=>d.Length)){
                        token.ThrowIfCancellationRequested();
                        FileGuard.RemoveEmptyDirectorySafe(dir);
                    }
                    FileGuard.RemoveEmptyDirectorySafe(targetPath);
                    deleted++;
                }else{
                    var totals=new ScanTotals();
                    var subDirs=new List<string>();
                    var files=new List<ScanEntry>();
                    foreach(var entry in FastScanner.Walk(targetPath,totals,token,false,false,DateTime.MinValue,true)){
                        if(IsProtectedComfyOutput(entry.Path,item.ProtectedComfyOutputs))throw new IOException("ComfyUI output is protected user data.");
                        if(item.Format=="hf-model"&&entry.Path.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))throw new IOException("changedSinceScan");
                        if(rules.Matches(entry.Path))throw new IOException("Excluded file inside target.");
                        if(entry.Directory)subDirs.Add(entry.Path);
                        else files.Add(entry);
                    }
                    if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0)
                        throw new IOException("incompleteScan");
                    foreach(var file in files){
                        token.ThrowIfCancellationRequested();
                        Delete(file);
                        Report(item.Name,freed);
                    }
                    foreach(var dir in subDirs.OrderByDescending(d=>d.Length)){
                        token.ThrowIfCancellationRequested();
                        FileGuard.RemoveEmptyDirectorySafe(dir);
                    }
                    FileGuard.RemoveEmptyDirectorySafe(targetPath);
                    deleted++;
                }
            }else if(item.Blocks is {Length:>0}){
                var members=new List<ScanEntry>(1+item.Blocks.Length){item.Expected};
                members.AddRange(item.Blocks);
                bool valid=true;
                foreach(var member in members){
                    string mp=Normal(member.Path);
                    if(IsProtectedComfyOutput(mp,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
                    if(rules.Matches(mp)||!File.Exists(FileGuard.NativePath(mp))){valid=false;break;}
                }
                if(!valid){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                foreach(var member in members){
                    token.ThrowIfCancellationRequested();
                    Delete(member);
                    Report(item.Name,freed);
                    deleted++;
                }
            }else{
                string nativeTarget=FileGuard.NativePath(targetPath);
                if(!File.Exists(nativeTarget)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Kind=="incomplete"){
                    var liveWritten=File.GetLastWriteTimeUtc(nativeTarget);
                    if(liveWritten!=DateTime.MinValue && (DateTime.UtcNow-liveWritten)<effectivePartialMinAge)
                        throw new IOException("Fresh partial download cannot be deleted yet.");
                }
                Delete(item.Expected);
                deleted++;
            }
            doneItems++;
            Report(item.Name,freed,force:true);
        }

        return new(freed,deleted,preservedShared,skipped);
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
