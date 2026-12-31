using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CleanupStudio;

internal static partial class AiRadar {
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
}
