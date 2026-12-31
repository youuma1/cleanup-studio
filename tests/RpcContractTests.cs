using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

// Small closed subset of inline TS object declarations. Unknown constructs fail.
internal static class RpcContractTests {
    internal static void Verify(string screen,string type,object response){
        string path=Path.Combine(AppContext.BaseDirectory,@"..\..\..\..\ui",screen+".svelte");
        string declaration=File.ReadLines(path).Select(s=>s.Trim()).Single(s=>s.StartsWith($"type {type}=",StringComparison.Ordinal));
        MatchValue(JsonSerializer.SerializeToElement(response),declaration.Split('=',2)[1],type);
    }

    static void MatchValue(JsonElement value,string shape,string path){
        if(shape.EndsWith("[]",StringComparison.Ordinal)){
            if(value.GetArrayLength()==0)throw new InvalidDataException($"Missing array fixture for {path}");
            foreach(var item in value.EnumerateArray())MatchValue(item,shape[..^2],path+"[]");
            return;
        }
        if(shape.StartsWith('{')&&shape.EndsWith('}')){
            var fields=Regex.Split(shape[1..^1],@",(?![^{}]*\})");
            if(fields.Length!=value.EnumerateObject().Count())throw new InvalidDataException(path+" field count");
            foreach(string field in fields){
                string[] pair=field.Split(':',2);
                if(!value.TryGetProperty(pair[0],out var child))throw new InvalidDataException(path+"."+pair[0]);
                MatchValue(child,pair[1],path+"."+pair[0]);
            }
            return;
        }
        string actual=value.ValueKind switch{
            JsonValueKind.True or JsonValueKind.False=>"boolean",JsonValueKind.String=>"string",
            JsonValueKind.Number=>"number",JsonValueKind.Null=>"null",_=>"unsupported"
        };
        if(shape=="keyof typeof labels")shape="string";
        if(!shape.Split('|').Contains(actual))throw new InvalidDataException($"{path} expected {shape}, got {actual}");
    }
}
