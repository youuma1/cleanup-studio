using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace CleanupStudio;
internal static class PrivacyPolicy {
    // Fixed category positions only. Never echo labels, arbitrary keys or input objects.
    internal static object Card(JsonElement input){
        var mode=input.GetProperty("mode").GetString();
        if(mode is not ("disk" or "ai" or "changes" or "delete" or "quarantine" or "preview" or "processed"))
            throw new ArgumentException();
        var bytes=input.GetProperty("bytes").GetInt64();
        var count=input.GetProperty("count").GetInt64();
        var seconds=input.GetProperty("seconds").GetDouble();
        var parts=input.GetProperty("parts");
        if(bytes<0 && mode!="changes" || count<0 || !double.IsFinite(seconds) || seconds<0 || parts.GetArrayLength()!=8)
            throw new ArgumentException();
        var values=parts.EnumerateArray().Select(x=>x.GetInt64()).ToArray();
        if(values.Any(x=>x<0))throw new ArgumentException();
        return new {mode,bytes,count,seconds,parts=values};
    }

    internal static string Alias(string path,int index,bool directory=false){
        var ext=System.IO.Path.GetExtension(path)?.ToLowerInvariant();
        string kind=directory?L.T("Folder"):ext switch {
            ".gguf" or ".safetensors"=>L.T("Model"),
            ".zip" or ".7z" or ".iso" or ".rar"=>L.T("Archive"),
            _=>L.T("File")
        };
        return kind+" "+Ordinal(index);
    }
    internal static string Ordinal(int index)=>"#"+(index+1);
    internal static string Kind(string value)=>value is "ai" or "undo" or "cleanup" or "sweeper" or "dev" or "update-check" or "leftovers" or "tweak" or "purge"?value:"other";
    internal static string Status(string value)=>value is "ok" or "partial" or "declined" or "missing" or "conflict" or "completed" or "cancelled" or "failed"?value:"other";

    internal static string FilterJson(string json){
        var root=JsonNode.Parse(json);
        void Filter(JsonNode node,string field){
            if(field=="dict" && node is JsonObject)return;
            if(node is JsonObject obj){
                foreach(var pair in obj.ToArray())Filter(pair.Value,pair.Key.ToLowerInvariant());
            }else if(node is JsonArray array){
                for(int i=0;i<array.Count;i++)Filter(array[i],field);
            }else if(node is JsonValue value&&value.TryGetValue<string>(out _)&&
                field is "pixels" or "name" or "path" or "rootpath" or "info" or "error" or "detail" or "details" or
                    "drivername" or "item" or "user" or "folder" or "folders" or "files" or "command" or
                    "publisher" or "title" or "location" or "activeprocesses"){
                value.ReplaceWith("••••");
            }
        }
        Filter(root,"");
        return root.ToJsonString();
    }
}
