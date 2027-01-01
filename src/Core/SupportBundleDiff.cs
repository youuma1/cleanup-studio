using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CleanupStudio;

internal static class SupportBundleDiff {
    const int MaxEntries=16;
    const long MaxEntryBytes=512*1024;

    internal sealed class FieldDiff(string section,string key,string before,string after){
        [JsonPropertyName("section")] public string Section=>section;
        [JsonPropertyName("key")] public string Key=>key;
        [JsonPropertyName("before")] public string Before=>before;
        [JsonPropertyName("after")] public string After=>after;
    }

    internal sealed class DiffReport(int schemaVersion,bool summaryChanged,FieldDiff[] changes,FieldDiff[] sourceChanges=null,int auditCountDelta=0){
        [JsonPropertyName("schemaVersion")] public int SchemaVersion=>schemaVersion;
        [JsonPropertyName("summaryChanged")] public bool SummaryChanged=>summaryChanged;
        [JsonPropertyName("changes")] public FieldDiff[] Changes=>changes;
        [JsonPropertyName("sourceChanges")] public FieldDiff[] SourceChanges=>sourceChanges;
        [JsonPropertyName("auditCountDelta")] public int AuditCountDelta=>auditCountDelta;
    }

    static Dictionary<string,string> ReadSafeBundleEntries(string zipPath){
        if(string.IsNullOrWhiteSpace(zipPath)||!File.Exists(zipPath))
            throw new FileNotFoundException("Support bundle not found.",zipPath);
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using var opened=FileGuard.OpenRegularRead(zipPath);
        using var archive=new ZipArchive(opened.Stream,ZipArchiveMode.Read,leaveOpen:false);
        if(archive.Entries.Count>MaxEntries)throw new InvalidDataException("Support bundle has too many entries.");
        foreach(var entry in archive.Entries){
            string name=entry.FullName;
            if(string.IsNullOrWhiteSpace(name)||name.Contains("..",StringComparison.Ordinal)||
               name.Contains('/',StringComparison.Ordinal)||name.Contains('\\',StringComparison.Ordinal)||
               Path.IsPathRooted(name))
                throw new InvalidDataException("Unsafe entry path in support bundle: "+name);
            if(entry.Length<0||entry.Length>MaxEntryBytes)
                throw new InvalidDataException("Support bundle entry exceeds size limit: "+name);
            using var s=entry.Open();
            using var ms=new MemoryStream();
            byte[] buf=new byte[8192];
            long total=0;
            int read;
            while((read=s.Read(buf,0,buf.Length))>0){
                total+=read;
                if(total>MaxEntryBytes)throw new InvalidDataException("Support bundle entry decompressed size exceeded limit.");
                ms.Write(buf,0,read);
            }
            map[name]=System.Text.Encoding.UTF8.GetString(ms.ToArray());
        }
        return map;
    }

    static Dictionary<string,string> FlattenJson(string json,string prefix=""){
        var dict=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(string.IsNullOrWhiteSpace(json))return dict;
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
        void Walk(JsonElement el,string path){
            if(dict.Count>=256)return;
            switch(el.ValueKind){
                case JsonValueKind.Object:
                    foreach(var prop in el.EnumerateObject())
                        Walk(prop.Value,string.IsNullOrEmpty(path)?prop.Name:path+"."+prop.Name);
                    break;
                case JsonValueKind.Array:
                    dict[path]="["+el.GetArrayLength()+"]";
                    break;
                default:
                    dict[path]=SupportBundle.ScrubSecrets(el.ToString());
                    break;
            }
        }
        Walk(doc.RootElement,prefix);
        return dict;
    }

    static Dictionary<string,string> ParseSourcesMap(string json){
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(string.IsNullOrWhiteSpace(json))return map;
        try{
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
            if(!doc.RootElement.TryGetProperty("sources",out var arr)||arr.ValueKind!=JsonValueKind.Array)return map;
            foreach(var el in arr.EnumerateArray()){
                if(el.ValueKind!=JsonValueKind.Object)continue;
                string name=el.TryGetProperty("name",out var nv)&&nv.ValueKind==JsonValueKind.String?nv.GetString()??"":"";
                if(string.IsNullOrWhiteSpace(name))continue;
                string status=el.TryGetProperty("status",out var sv)&&sv.ValueKind==JsonValueKind.String?sv.GetString()??"":"";
                string reason=el.TryGetProperty("reason",out var rv)&&rv.ValueKind==JsonValueKind.String?rv.GetString()??"":"";
                map[SupportDiagnostics.DisplayLine(name)]=SupportBundle.ScrubSecrets(string.IsNullOrEmpty(reason)?status:status+" ("+reason+")");
            }
        }catch{}
        return map;
    }

    static int CountAuditEntries(string json){
        if(string.IsNullOrWhiteSpace(json))return 0;
        try{
            using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=6});
            return doc.RootElement.ValueKind==JsonValueKind.Array?doc.RootElement.GetArrayLength():0;
        }catch{return 0;}
    }

    internal static DiffReport Compare(string bundleAPath,string bundleBPath){
        var a=ReadSafeBundleEntries(bundleAPath);
        var b=ReadSafeBundleEntries(bundleBPath);
        a.TryGetValue("summary.txt",out string sumA);
        b.TryGetValue("summary.txt",out string sumB);
        bool summaryChanged=!string.Equals(sumA??"",sumB??"",StringComparison.Ordinal);

        var changes=new List<FieldDiff>();
        foreach(string section in new[]{"settings-redacted.json","system-health.json"}){
            a.TryGetValue(section,out string ja);
            b.TryGetValue(section,out string jb);
            var fa=FlattenJson(ja);
            var fb=FlattenJson(jb);
            foreach(string key in fa.Keys.Union(fb.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(k=>k,StringComparer.OrdinalIgnoreCase)){
                fa.TryGetValue(key,out string va);
                fb.TryGetValue(key,out string vb);
                if(!string.Equals(va??"",vb??"",StringComparison.Ordinal))
                    changes.Add(new FieldDiff(section,key,va??"",vb??""));
            }
        }

        a.TryGetValue("sources.json",out string srcA);
        b.TryGetValue("sources.json",out string srcB);
        var sa=ParseSourcesMap(srcA);
        var sb=ParseSourcesMap(srcB);
        var sourceChanges=new List<FieldDiff>();
        foreach(string key in sa.Keys.Union(sb.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(k=>k,StringComparer.OrdinalIgnoreCase)){
            sa.TryGetValue(key,out string va);
            sb.TryGetValue(key,out string vb);
            if(!string.Equals(va??"",vb??"",StringComparison.Ordinal))
                sourceChanges.Add(new FieldDiff("sources.json",key,va??"",vb??""));
        }

        a.TryGetValue("recent-audit.json",out string audA);
        b.TryGetValue("recent-audit.json",out string audB);
        int auditDelta=CountAuditEntries(audB)-CountAuditEntries(audA);
        return new DiffReport(1,summaryChanged,changes.ToArray(),sourceChanges.ToArray(),auditDelta);
    }
}
