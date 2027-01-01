using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CleanupStudio;

public sealed class AuditEntry {
    public string Id {get;set;}
    public string Utc {get;set;}
    public string Kind {get;set;}
    public int Count {get;set;}
    public long Bytes {get;set;}
    public string Status {get;set;}
    public bool Reversible {get;set;}
    public string Detail {get;set;}
    public string UndoKey {get;set;}
    public string[] UndoKeys {get;set;}
}

public sealed class SavingsSummary(long totalBytes,long last30DaysBytes,int totalActions,int last30DaysActions){
    [System.Text.Json.Serialization.JsonPropertyName("totalBytes")] public long TotalBytes=>totalBytes;
    [System.Text.Json.Serialization.JsonPropertyName("last30DaysBytes")] public long Last30DaysBytes=>last30DaysBytes;
    [System.Text.Json.Serialization.JsonPropertyName("totalActions")] public int TotalActions=>totalActions;
    [System.Text.Json.Serialization.JsonPropertyName("last30DaysActions")] public int Last30DaysActions=>last30DaysActions;
}

public sealed class AuditCapacity(int count,int limit,long bytes,long maxBytes,int percent,bool warning,bool paused){
    [System.Text.Json.Serialization.JsonPropertyName("count")] public int Count=>count;
    [System.Text.Json.Serialization.JsonPropertyName("limit")] public int Limit=>limit;
    [System.Text.Json.Serialization.JsonPropertyName("bytes")] public long Bytes=>bytes;
    [System.Text.Json.Serialization.JsonPropertyName("maxBytes")] public long MaxBytes=>maxBytes;
    [System.Text.Json.Serialization.JsonPropertyName("percent")] public int Percent=>percent;
    [System.Text.Json.Serialization.JsonPropertyName("warning")] public bool Warning=>warning;
    [System.Text.Json.Serialization.JsonPropertyName("paused")] public bool Paused=>paused;
}

internal sealed class AuditLogStore {
    internal static SavingsSummary SummarizeSavings(IEnumerable<AuditEntry> entries,DateTime? nowUtc=null){
        if(entries==null)return new SavingsSummary(0,0,0,0);
        DateTime cutoff=(nowUtc??DateTime.UtcNow).AddDays(-30);
        long total=0,last30=0;
        int totalCnt=0,last30Cnt=0;
        foreach(var e in entries){
            if(e==null||e.Bytes<=0)continue;
            if(string.Equals(e.Status,"Failed",StringComparison.OrdinalIgnoreCase)||
               string.Equals(e.Status,"Cancelled",StringComparison.OrdinalIgnoreCase))continue;
            if(e.Kind!=null&&(e.Kind.Contains("restore",StringComparison.OrdinalIgnoreCase)||
               e.Kind.Contains("undo",StringComparison.OrdinalIgnoreCase)||
               e.Kind.Contains("rollback",StringComparison.OrdinalIgnoreCase)))continue;
            total+=e.Bytes;
            totalCnt++;
            if(DateTime.TryParseExact(e.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var dt)&&dt>=cutoff){
                last30+=e.Bytes;
                last30Cnt++;
            }
        }
        return new SavingsSummary(total,last30,totalCnt,last30Cnt);
    }
    internal const int MaxEntries=500;
    internal const int MaxBytes=512*1024;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    readonly string dir;
    readonly string path;

    internal AuditLogStore(string local){
        dir=AppSettings.AppDataDirectory(local);
        path=Path.Combine(dir,"audit-log.json");
    }

    internal static AuditCapacity MeasureCapacity(int count,long bytes,bool writeFailed=false){
        int c=Math.Max(0,count);
        long b=Math.Max(0,bytes);
        bool paused=writeFailed||c>=MaxEntries||b>=MaxBytes;
        int pct=paused&&(c>=MaxEntries||b>=MaxBytes)?100:
            Math.Clamp(Math.Max((int)((long)c*100/MaxEntries),(int)(b*100L/MaxBytes)),0,100);
        return new(c,MaxEntries,b,MaxBytes,pct,!paused&&pct>=80,paused);
    }

    internal AuditCapacity Capacity(){
        try{
            if(!Directory.Exists(dir))return MeasureCapacity(0,0,LastWriteFailed);
            using var lockGuard=FileGuard.LockSettings(dir);
            if(!Directory.Exists(dir))return MeasureCapacity(0,0,LastWriteFailed);
            FileGuard.ValidateSettingsDirectory(dir);
            using var file=AppSettings.OpenExisting(path,false);
            if(file==null)return MeasureCapacity(0,0,LastWriteFailed);
            FileGuard.ValidateSettingsFile(file);
            long len=file.Stream.Length;
            if(len<=0)return MeasureCapacity(0,0,LastWriteFailed);
            if(len>MaxBytes)return MeasureCapacity(MaxEntries,len,true);
            var list=JsonSerializer.Deserialize<List<AuditEntry>>(file.Stream)??new List<AuditEntry>();
            int valid=list.Count(e=>e!=null&&!string.IsNullOrWhiteSpace(e.Kind)&&
                e.Id?.Length==32&&Guid.TryParseExact(e.Id,"N",out _)&&
                DateTime.TryParseExact(e.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out _));
            return MeasureCapacity(valid,len,LastWriteFailed);
        }catch{return MeasureCapacity(0,0,LastWriteFailed);}
    }

    internal AuditEntry[] Load(bool privacy=false){
        try{
            if(!Directory.Exists(dir))return [];
            using var lockGuard=FileGuard.LockSettings(dir);
            if(!Directory.Exists(dir))return [];
            FileGuard.ValidateSettingsDirectory(dir);
            using var file=AppSettings.OpenExisting(path,false);
            if(file==null)return [];
            FileGuard.ValidateSettingsFile(file);
            if(file.Stream.Length<=0||file.Stream.Length>MaxBytes)return [];
            var list=JsonSerializer.Deserialize<List<AuditEntry>>(file.Stream)??new List<AuditEntry>();
            return list
                .Where(e=>e!=null&&!string.IsNullOrWhiteSpace(e.Kind)&&
                    e.Id?.Length==32&&Guid.TryParseExact(e.Id,"N",out _)&&
                    DateTime.TryParseExact(e.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out _))
                .TakeLast(MaxEntries)
                .OrderByDescending(e=>e.Utc,StringComparer.Ordinal)
                .Select(e=>privacy?Mask(e):e)
                .ToArray();
        }catch{return [];}
    }

    internal static AuditEntry Mask(AuditEntry e)=>new(){
        Id=e.Id,
        Utc=e.Utc,
        Kind=PrivacyPolicy.Kind(e.Kind),
        Count=e.Count,
        Bytes=e.Bytes,
        Status=PrivacyPolicy.Status(e.Status),
        Reversible=e.Reversible,
        UndoKey=SafeLink(e.UndoKey),
        UndoKeys=Links(e),
        Detail=string.IsNullOrEmpty(e.Detail)?"":"••••"
    };

    // Dispose after the worker and its cleanup/settings locks have unwound, including on exceptions.
    internal sealed class Operation(AuditLogStore log,string kind,System.Threading.CancellationToken token,
        bool reversible,string detail):IDisposable {
        int count;
        long bytes;
        string status;
        readonly HashSet<string> groups=new(StringComparer.Ordinal);
        internal QuarantineStore Track(QuarantineStore store){
            store.OnMoved=entry=>{
                Record(entry.SizeBytes);
                var group=QuarantineStore.GroupKey(entry);
                if(reversible)groups.Add(group.Key);
            };
            return store;
        }
        internal void Record(long size){count++;bytes+=size;}
        internal void Complete(bool partial=false)=>status=partial?"partial":"ok";
        internal void Finish(int completed,long size,string result){count=completed;bytes=size;status=result;}
        public void Dispose()=>log.Append(kind,count,bytes,status??(token.IsCancellationRequested?"cancelled":count>0?"partial":"failed"),reversible,detail,undoKeys:groups.Count==0?null:groups.Select(key=>Link("vault",key)).ToArray());
    }

    internal bool LastWriteFailed {get;private set;}

    internal Operation Begin(string kind,System.Threading.CancellationToken token,bool reversible=true,string detail="")=>
        new(this,kind,token,reversible,detail);

    internal static string SafeLink(string key)=>key is {Length:64}&&key.All(char.IsAsciiHexDigit)?key:null;
    internal static string[] Links(AuditEntry e)=>(e.UndoKeys??[]).Prepend(e.UndoKey).Where(k=>SafeLink(k)!=null).Distinct(StringComparer.Ordinal).ToArray();
    internal static string Link(string kind,string key)=>Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Utf8.GetBytes(kind+"|"+key)));

    internal void Append(string kind,int count,long bytes,string status,bool reversible,string detail="",string undoKey=null,string[] undoKeys=null){
        if(string.IsNullOrWhiteSpace(kind))return;
        var entry=new AuditEntry{
            Id=Guid.NewGuid().ToString("N"),
            Utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            Kind=kind,
            Count=Math.Max(0,count),
            Bytes=Math.Max(0,bytes),
            Status=string.IsNullOrWhiteSpace(status)?"ok":status,
            Reversible=reversible,
            UndoKey=undoKey,
            UndoKeys=undoKeys,
            Detail=SanitizeDetail(detail)
        };
        try{
            string parent=Path.GetDirectoryName(dir);
            using var lockGuard=FileGuard.LockSettings(dir);
            using var parentLease=FileGuard.HoldDirectory(parent);
            FileGuard.CreateSettingsDirectory(dir);
            using var dirLease=FileGuard.HoldDirectory(dir);
            FileGuard.ValidateSettingsDirectory(dir);
            using var existing=AppSettings.OpenExisting(path,true);
            var list=new List<AuditEntry>();
            if(existing!=null){
                FileGuard.ValidateSettingsFile(existing);
                if(existing.Stream.Length>MaxBytes)throw new IOException("Audit history limit");
                if(existing.Stream.Length>0)list=JsonSerializer.Deserialize<List<AuditEntry>>(existing.Stream)??throw new InvalidDataException();
            }
            list.Add(entry);
            string json=JsonSerializer.Serialize(list);
            if(list.Count>MaxEntries||Utf8.GetByteCount(json)>MaxBytes)throw new IOException("Audit history limit");
            AppSettings.WriteText(path,json,Utf8,existing,settings:true);
            LastWriteFailed=false;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException){
            LastWriteFailed=true;
            System.Diagnostics.Trace.TraceWarning("AuditLog append skipped: {0}",ex.GetType().Name);
        }
    }

    internal static bool CanPrune(AuditEntry entry,DateTime cutoff)=>
        entry is {Reversible:false,UndoKey:null}&&(entry.UndoKeys==null||entry.UndoKeys.Length==0)&&
        entry.Kind is "update-check" or "system-update" or "uninstall" or "purge" or "close" or "migration"&&
        entry.Status is "ok" or "completed" or "failed" or "cancelled"&&
        DateTime.TryParseExact(entry.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var utc)&&utc<cutoff;

    internal int Prune(int days,IReadOnlySet<string> confirmed,DateTime now){
        if(days is not (90 or 180))throw new ArgumentOutOfRangeException(nameof(days));
        using var guard=FileGuard.LockSettings(dir);
        using var file=AppSettings.OpenExisting(path,true);
        if(file==null)return 0;
        FileGuard.ValidateSettingsFile(file);
        if(file.Stream.Length>MaxBytes)throw new InvalidDataException();
        var rows=JsonSerializer.Deserialize<List<AuditEntry>>(file.Stream)??throw new InvalidDataException();
        int removed=rows.RemoveAll(row=>row!=null&&confirmed.Contains(row.Id)&&CanPrune(row,now.AddDays(-days)));
        if(removed>0){AppSettings.WriteText(path,JsonSerializer.Serialize(rows),Utf8,file,true);LastWriteFailed=false;}
        return removed;
    }

    static string SanitizeDetail(string value){
        if(string.IsNullOrWhiteSpace(value))return "";
        string clean=value.Replace('\r',' ').Replace('\n',' ').Trim();
        return clean.Length>200?clean.Substring(0,200):clean;
    }

    internal static string Section(string kind)=>kind switch{
        "cleanup" or "sweeper" or "dev" or "duplicates" or "leftovers"=>"cleanup",
        "update" or "update-check" or "system-update"=>"updates",
        "vault" or "quarantine" or "restore" or "purge"=>"quarantine",
        "registry" or "shellnew" or "association" or "tweak"=>"registry",
        "startup"=>"startup",
        "ai"=>"ai",
        "rules"=>"rules",
        _=>"other"
    };

    internal static string TimelineExport(IEnumerable<AuditEntry> entries,string section,string status,int days,string format,DateTime now){
        var rows=new List<string[]>();
        foreach(var entry in entries){
            if(entry==null||!DateTime.TryParseExact(entry.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var utc)||
                utc.Kind!=DateTimeKind.Utc||utc>now||days>0&&utc<now.AddDays(-days))continue;
            string group=Section(entry.Kind);
            string state=entry.Status?.ToLowerInvariant() switch{
                "ok" when entry.Kind=="undo"=>"restored",
                "ok"=>"ok",
                "partial" or "partial-failure"=>"partial-failure",
                "restored"=>"restored",
                "failed" or "cancelled"=>"failed",
                _=>"other"
            };
            if(section!=""&&section!=group||status!=""&&status!=state)continue;
            rows.Add([utc.ToString("O",CultureInfo.InvariantCulture),group,state,
                Math.Max(0,entry.Count).ToString(CultureInfo.InvariantCulture),Math.Max(0,entry.Bytes).ToString(CultureInfo.InvariantCulture)]);
        }
        string[] columns=["utc","section","status","count","bytes"];
        return format switch{
            "csv"=>string.Join("\r\n",rows.Prepend(columns).Select(row=>string.Join(",",row)))+"\r\n",
            "json"=>JsonSerializer.Serialize(rows.Select(r=>columns.Zip(r).ToDictionary(x=>x.First,x=>x.Second))),
            "html"=>"<!doctype html><meta charset=utf-8><meta http-equiv=Content-Security-Policy content=\"default-src 'none'\"><title>Audit Timeline</title><table>"+
                string.Concat(rows.Prepend(columns).Select((row,index)=>{
                    string tag=index==0?"th":"td";
                    return "<tr>"+string.Concat(row.Select(v=>"<"+tag+">"+v+"</"+tag+">"))+"</tr>";
                }))+"</table>",
            _=>throw new FormatException()
        };
    }

    static readonly JsonSerializerOptions ExportJsonOptions=new(){WriteIndented=true};

    internal string Export(bool privacy,bool json){
        var entries=Load(privacy);
        if(json){
            return JsonSerializer.Serialize(new Dictionary<string,object>{
                ["generatedUtc"]=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
                ["privacy"]=privacy,
                ["count"]=entries.Length,
                ["entries"]=entries
            },ExportJsonOptions);
        }
        var sb=new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture,$"Cleanup Studio Audit Log · {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z · Privacy={privacy}");
        foreach(var e in entries){
            sb.AppendLine(CultureInfo.InvariantCulture,$"{e.Utc} | {e.Kind} | count={e.Count} | bytes={e.Bytes} | status={e.Status} | reversible={e.Reversible} | {e.Detail}");
        }
        return sb.ToString();
    }

    internal void SaveExport(string filePath,bool privacy,bool json){
        string ext=json?".json":".txt";
        if(string.IsNullOrWhiteSpace(filePath))throw new IOException();
        string body=Export(privacy,json);
        FileGuard.WriteNewText(filePath,ext,body);
    }
}
