using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace CleanupStudio;

internal static class PackageConfigAudit {
    internal sealed record ManagerConfigSummary(
        [property: JsonPropertyName("manager")] string Manager,
        [property: JsonPropertyName("detected")] bool Detected,
        [property: JsonPropertyName("sources")] string[] Sources,
        [property: JsonPropertyName("cacheBytes")] long CacheBytes,
        [property: JsonPropertyName("secretsRedacted")] bool SecretsRedacted);

    internal static ManagerConfigSummary ParseChocolateyConfig(string xmlContent,long cacheBytes=0){
        if(string.IsNullOrWhiteSpace(xmlContent)||xmlContent.Length>256*1024)
            return new("Chocolatey",false,[],cacheBytes,false);
        var sources=new List<string>();
        bool redacted=false;
        try{
            var doc=XDocument.Parse(xmlContent,LoadOptions.None);
            foreach(var el in doc.Descendants().Where(e=>e.Name.LocalName.Equals("apiKey",StringComparison.OrdinalIgnoreCase))){
                if(el.Attributes().Any(a=>!string.IsNullOrWhiteSpace(a.Value)))redacted=true;
            }
            foreach(var src in doc.Descendants().Where(e=>e.Name.LocalName.Equals("source",StringComparison.OrdinalIgnoreCase))){
                string id=src.Attribute("id")?.Value??"";
                string val=src.Attribute("value")?.Value??"";
                bool disabled=string.Equals(src.Attribute("disabled")?.Value,"true",StringComparison.OrdinalIgnoreCase);
                if(SupportBundle.ContainsSecret(val)||val.Contains('@'))redacted=true;
                string label=SupportDiagnostics.DisplayLine(string.IsNullOrWhiteSpace(id)?"source":id);
                if(disabled)label+=" (disabled)";
                if(sources.Count<32)sources.Add(label);
            }
            return new("Chocolatey",true,sources.ToArray(),Math.Max(0,cacheBytes),redacted);
        }catch{
            return new("Chocolatey",false,[],Math.Max(0,cacheBytes),redacted);
        }
    }

    internal static ManagerConfigSummary InspectScoop(string scoopRoot){
        if(string.IsNullOrWhiteSpace(scoopRoot)||!Directory.Exists(scoopRoot)||!FileGuard.SafeDirectory(scoopRoot))
            return new("Scoop",false,[],0,false);
        var buckets=new List<string>();
        string bucketsDir=Path.Combine(scoopRoot,"buckets");
        if(Directory.Exists(bucketsDir)&&FileGuard.SafeDirectory(bucketsDir)){
            try{
                foreach(string d in Directory.GetDirectories(bucketsDir).Take(32))
                    buckets.Add(SupportDiagnostics.DisplayLine(Path.GetFileName(d)));
            }catch{}
        }
        long cacheBytes=0;
        string cacheDir=Path.Combine(scoopRoot,"cache");
        if(Directory.Exists(cacheDir)&&FileGuard.SafeDirectory(cacheDir)){
            try{
                foreach(string f in Directory.EnumerateFiles(cacheDir).Take(512))
                    cacheBytes+=new FileInfo(f).Length;
            }catch{}
        }
        return new("Scoop",true,buckets.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(),cacheBytes,false);
    }
}
