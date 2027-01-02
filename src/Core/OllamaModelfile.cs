using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CleanupStudio;

internal static class OllamaModelfile {
    internal sealed record ParamsInfo(
        [property: JsonPropertyName("numCtx")] int? NumCtx,
        [property: JsonPropertyName("temperature")] double? Temperature,
        [property: JsonPropertyName("stop")] string[] Stop,
        [property: JsonPropertyName("hasSystemPrompt")] bool HasSystemPrompt,
        [property: JsonPropertyName("systemPromptLength")] int SystemPromptLength,
        [property: JsonPropertyName("contextComparison")] string ContextComparison);

    internal static ParamsInfo ParseParamsJson(string paramsJson,int systemPromptLength=0,int? ggufContextLength=null){
        int? numCtx=null;
        double? temp=null;
        var stops=new List<string>();
        if(!string.IsNullOrWhiteSpace(paramsJson)&&paramsJson.Length<=65536){
            try{
                using var doc=JsonDocument.Parse(paramsJson,new JsonDocumentOptions{MaxDepth=6});
                var root=doc.RootElement;
                if(root.ValueKind==JsonValueKind.Object){
                    if(root.TryGetProperty("num_ctx",out var nc)){
                        if(nc.ValueKind==JsonValueKind.Number&&nc.TryGetInt32(out int v)&&v is >0 and <=2_097_152)numCtx=v;
                        else if(nc.ValueKind==JsonValueKind.Array&&nc.GetArrayLength()>0&&nc[0].ValueKind==JsonValueKind.Number&&nc[0].TryGetInt32(out int av)&&av is >0 and <=2_097_152)numCtx=av;
                    }
                    if(root.TryGetProperty("temperature",out var tp)){
                        if(tp.ValueKind==JsonValueKind.Number&&tp.TryGetDouble(out double d)&&double.IsFinite(d)&&d is >=0 and <=10)temp=Math.Round(d,3);
                        else if(tp.ValueKind==JsonValueKind.Array&&tp.GetArrayLength()>0&&tp[0].ValueKind==JsonValueKind.Number&&tp[0].TryGetDouble(out double ad)&&double.IsFinite(ad)&&ad is >=0 and <=10)temp=Math.Round(ad,3);
                    }
                    if(root.TryGetProperty("stop",out var st)){
                        if(st.ValueKind==JsonValueKind.String){
                            string s=SupportDiagnostics.DisplayLine(st.GetString()??"");
                            if(s.Length is >0 and <=64)stops.Add(s);
                        }else if(st.ValueKind==JsonValueKind.Array){
                            foreach(var el in st.EnumerateArray()){
                                if(el.ValueKind==JsonValueKind.String&&stops.Count<8){
                                    string s=SupportDiagnostics.DisplayLine(el.GetString()??"");
                                    if(s.Length is >0 and <=64)stops.Add(s);
                                }
                            }
                        }
                    }
                }
            }catch{}
        }
        int safeSysLen=Math.Max(0,systemPromptLength);
        string cmp="unknown";
        if(numCtx.HasValue&&ggufContextLength is >0){
            cmp=numCtx.Value==ggufContextLength.Value?"matches":
                numCtx.Value<ggufContextLength.Value?"smaller":"larger";
        }
        if(!numCtx.HasValue&&!temp.HasValue&&stops.Count==0&&safeSysLen==0)return null;
        return new ParamsInfo(numCtx,temp,stops.ToArray(),safeSysLen>0,safeSysLen,cmp);
    }

    internal static ParamsInfo ReadFromManifest(string manifestPath,string blobsDir,int? ggufContextLength=null){
        try{
            using var file=FileGuard.OpenRegularRead(manifestPath);
            if(file.Stream.Length<=0||file.Stream.Length>512*1024)return null;
            using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(!root.TryGetProperty("layers",out var layers)||layers.ValueKind!=JsonValueKind.Array)return null;
            string paramsJson=null;
            int sysLen=0;
            foreach(var layer in layers.EnumerateArray()){
                if(layer.ValueKind!=JsonValueKind.Object)continue;
                if(!layer.TryGetProperty("mediaType",out var mt)||mt.ValueKind!=JsonValueKind.String)continue;
                string media=mt.GetString()??"";
                if(!layer.TryGetProperty("digest",out var dig)||dig.ValueKind!=JsonValueKind.String)continue;
                string d=dig.GetString()??"";
                if(!d.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)||d.Length!=71)continue;
                string blobPath=Path.Combine(blobsDir,"sha256-"+d.Substring(7).ToLowerInvariant());
                if(media.Equals("application/vnd.ollama.image.system",StringComparison.OrdinalIgnoreCase)){
                    // Read only length; never load or expose raw system prompt text.
                    if(layer.TryGetProperty("size",out var sz)&&sz.ValueKind==JsonValueKind.Number&&sz.TryGetInt32(out int s)&&s>0)
                        sysLen=s;
                    else if(File.Exists(blobPath)){
                        try{var fi=new FileInfo(blobPath);if(fi.Length is >0 and <=int.MaxValue)sysLen=(int)fi.Length;}catch{}
                    }
                }else if(media.Equals("application/vnd.ollama.image.params",StringComparison.OrdinalIgnoreCase)&&File.Exists(blobPath)){
                    try{
                        using var opened=FileGuard.OpenRegularRead(blobPath);
                        if(opened.Stream.Length is >0 and <=65536){
                            using var sr=new StreamReader(opened.Stream);
                            paramsJson=sr.ReadToEnd();
                        }
                    }catch{}
                }
            }
            return ParseParamsJson(paramsJson,sysLen,ggufContextLength);
        }catch{return null;}
    }
}
