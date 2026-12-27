using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace CleanupStudio;
internal static class L {
    static Dictionary<string,string> Read(string name){
        using var stream=typeof(L).Assembly.GetManifestResourceStream("locale."+name+".br")??throw new System.IO.InvalidDataException("Missing locale "+name);
        using var reader=new BrotliStream(stream,CompressionMode.Decompress);
        if(name is not ("metadata" or "en")){
            var values=JsonSerializer.Deserialize<string[]>(reader)??throw new System.IO.InvalidDataException("Invalid locale "+name);
            if(values.Length!=English.Count)throw new System.IO.InvalidDataException("Locale length");
            var result=new Dictionary<string,string>(values.Length);
            int i=0;
            foreach(var (key,text) in English)result[key]=values[i++]??text;
            return result;
        }
        return JsonSerializer.Deserialize<Dictionary<string,string>>(reader);
    }
    internal static readonly Dictionary<string,string> Languages=Read("metadata");
    static readonly Dictionary<string,string> English=Read("en");
    internal static string Code {get;private set;}="en";
    internal static Dictionary<string,string> Dict {get;private set;}=English;
    internal static bool Valid(string choice)=>choice=="auto"||choice!=null&&Languages.ContainsKey(choice);
    internal static string Resolve(string name){
        if(string.IsNullOrEmpty(name)||name=="auto")name=CultureInfo.CurrentUICulture.Name;
        var tag=name.ToLowerInvariant();
        if(tag.StartsWith("zh-",StringComparison.Ordinal))return tag.Contains("hant",StringComparison.Ordinal)||tag.EndsWith("-tw",StringComparison.Ordinal)||tag.EndsWith("-hk",StringComparison.Ordinal)||tag.EndsWith("-mo",StringComparison.Ordinal)?"en":
            tag.StartsWith("zh-hans",StringComparison.Ordinal)||tag is "zh-cn" or "zh-sg"?"zh-CN":"en";
        while(tag.Length>0){
            foreach(var key in Languages.Keys)if(key.Equals(tag,StringComparison.OrdinalIgnoreCase))return key;
            int split=tag.LastIndexOf('-');
            if(split<0)break;
            tag=tag[..split];
        }
        return "en";
    }
    internal static void Use(string choice){
        var code=Resolve(choice);
        if(Code==code)return;
        var dict=code=="en"?English:Read(code);
        Dict=dict;
        Code=code;
    }
    internal static string T(string key,params object[] args){
        var value=Dict.GetValueOrDefault(key,key);
        return args.Length==0?value:string.Format(CultureInfo.GetCultureInfo(Code),value,args);
    }
}
