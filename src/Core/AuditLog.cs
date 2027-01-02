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

public sealed class AuditCapacity(int count,int limit,long bytes,long maxBytes,int percent,bool warning,bool paused,int skipped=0){
    [System.Text.Json.Serialization.JsonPropertyName("count")] public int Count=>count;
    [System.Text.Json.Serialization.JsonPropertyName("limit")] public int Limit=>limit;
    [System.Text.Json.Serialization.JsonPropertyName("bytes")] public long Bytes=>bytes;
    [System.Text.Json.Serialization.JsonPropertyName("maxBytes")] public long MaxBytes=>maxBytes;
    [System.Text.Json.Serialization.JsonPropertyName("percent")] public int Percent=>percent;
    [System.Text.Json.Serialization.JsonPropertyName("warning")] public bool Warning=>warning;
    [System.Text.Json.Serialization.JsonPropertyName("paused")] public bool Paused=>paused;
    [System.Text.Json.Serialization.JsonPropertyName("skipped")] public int Skipped=>skipped;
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
    static readonly JsonSerializerOptions RowOptions=new(){MaxDepth=32,AllowDuplicateProperties=false};
    readonly string dir;

    internal AuditLogStore(string local)=>dir=AppSettings.AppDataDirectory(local);

    internal static AuditCapacity MeasureCapacity(int count,long bytes,bool writeFailed=false,int skipped=0){
        int c=Math.Max(0,count);
        long b=Math.Max(0,bytes);
        bool paused=writeFailed||c>=MaxEntries||b>=MaxBytes;
        int pct=paused&&(c>=MaxEntries||b>=MaxBytes)?100:
            Math.Clamp(Math.Max((int)((long)c*100/MaxEntries),(int)(b*100L/MaxBytes)),0,100);
        return new(c,MaxEntries,b,MaxBytes,pct,!paused&&pct>=80,paused,skipped);
    }

    // Keep using the existing array for upgraded profiles. New profiles use JSON Lines.
    static FileGuard.VerifiedRead Open(string directory,bool replace,out string path,out bool legacy){
        path=Path.Combine(directory,"audit-log.json");
        var existing=AppSettings.OpenExisting(path,replace);
        legacy=existing!=null;
        if(legacy)return existing;
        path=Path.Combine(directory,"audit.jsonl");
        return AppSettings.OpenExisting(path,replace);
    }

    static List<(AuditEntry Entry,ReadOnlyMemory<byte> Raw)> ReadTimeline(byte[] data,bool legacy){
        var rows=new List<(AuditEntry,ReadOnlyMemory<byte>)>();
        void ReadRow(ReadOnlyMemory<byte> raw){
            AuditEntry entry=null;
            try{
                _=Utf8.GetCharCount(raw.Span);
                var candidate=JsonSerializer.Deserialize<AuditEntry>(raw.Span,RowOptions);
                if(candidate!=null&&!string.IsNullOrWhiteSpace(candidate.Kind)&&
                   Guid.TryParseExact(candidate.Id,"N",out _)&&candidate.Id.Length==32&&
                   DateTime.TryParseExact(candidate.Utc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out _))
                    entry=candidate;
            }catch(Exception e) when(e is JsonException or DecoderFallbackException){}
            rows.Add((entry,raw));
        }
        if(data.Length==0)return rows;
        if(legacy){
            using var doc=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=32});
            if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new JsonException();
            foreach(var item in doc.RootElement.EnumerateArray())ReadRow(Utf8.GetBytes(item.GetRawText()));
        }else{
            for(int offset=0;offset<data.Length;){
                int lf=Array.IndexOf(data,(byte)'\n',offset);
                int end=lf<0?data.Length:lf+1;
                ReadRow(data.AsMemory(offset,end-offset));
                offset=end;
            }
        }
        return rows;
    }

    static byte[] ReadData(FileGuard.VerifiedRead file){
        if(file==null)return [];
        FileGuard.ValidateSettingsFile(file);
        if(file.Stream.Length>MaxBytes)throw new InvalidDataException("Audit history limit");
        var data=new byte[file.Stream.Length];
        file.Stream.ReadExactly(data);
        return data;
    }

    static void WriteRows(string path,FileGuard.VerifiedRead file,bool legacy,IEnumerable<ReadOnlyMemory<byte>> rows){
        AppSettings.WriteFile(path,stream=>{
            if(legacy)stream.WriteByte((byte)'[');
            foreach(var raw in rows){
                if(legacy&&stream.Position>1)stream.WriteByte((byte)',');
                stream.Write(raw.Span);
            }
            if(legacy)stream.WriteByte((byte)']');
            if(stream.Position>MaxBytes)throw new IOException("Audit history limit");
        },file,true);
    }

    internal static (AuditCapacity Capacity,string State) Inspect(string dir,bool writeFailed=false){
        long bytes=0;
        try{
            using var lockGuard=FileGuard.LockSettings(dir);
            using var file=Open(dir,false,out _,out bool legacy);
            if(file==null)return (MeasureCapacity(0,0,writeFailed),"missing");
            FileGuard.ValidateSettingsDirectory(dir);
            bytes=file.Stream.Length;
            if(bytes>MaxBytes)return (MeasureCapacity(0,bytes,true),"unavailable");
            var rows=ReadTimeline(ReadData(file),legacy);
            int skipped=rows.Count(row=>row.Entry==null);
            var cap=MeasureCapacity(rows.Count-skipped,bytes,writeFailed,skipped);
            return (cap,skipped>0?"corrupt":cap.Paused?"paused":cap.Warning?"near-limit":"valid");
        }catch(JsonException){return (MeasureCapacity(0,bytes,true),"corrupt");}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException){
            return (MeasureCapacity(0,bytes,true),"unavailable");
        }
    }

    internal AuditCapacity Capacity()=>Inspect(dir,LastWriteFailed).Capacity;

    internal AuditEntry[] Load(bool privacy=false){
        try{
            using var lockGuard=FileGuard.LockSettings(dir);
            using var file=Open(dir,false,out _,out bool legacy);
            if(file==null)return [];
            FileGuard.ValidateSettingsDirectory(dir);
            return ReadTimeline(ReadData(file),legacy).Select(row=>row.Entry).Where(e=>e!=null)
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
            using var existing=Open(dir,true,out string path,out bool legacy);
            byte[] data=ReadData(existing);
            var rows=ReadTimeline(data,legacy);
            if(rows.Count(row=>row.Entry!=null)>=MaxEntries)throw new IOException("Audit history limit");
            var raw=rows.Select(row=>row.Raw);
            if(!legacy&&data.Length>0&&data[^1]!='\n')raw=raw.Append("\n"u8.ToArray());
            string json=JsonSerializer.Serialize(entry);
            WriteRows(path,existing,legacy,raw.Append(Utf8.GetBytes(legacy?json:json+"\n")));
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

    internal sealed record PrunePreview(bool Legacy,byte[] Data,DateTime Cutoff,int Remove,int ProtectedLinks);

    internal PrunePreview PreviewPrune(int days,DateTime now){
        if(days is not (90 or 180))throw new ArgumentOutOfRangeException(nameof(days));
        using var guard=FileGuard.LockSettings(dir);
        using var file=Open(dir,false,out _,out bool legacy);
        if(file!=null)FileGuard.ValidateSettingsDirectory(dir);
        byte[] data=ReadData(file);
        var entries=ReadTimeline(data,legacy).Select(row=>row.Entry).Where(e=>e!=null);
        var cutoff=now.AddDays(-days);
        return new(legacy,data,cutoff,entries.Count(e=>CanPrune(e,cutoff)),
            entries.SelectMany(Links).Distinct(StringComparer.Ordinal).Count());
    }

    internal int Prune(PrunePreview preview){
        if(preview.Remove==0)return 0;
        using var guard=FileGuard.LockSettings(dir);
        using var file=Open(dir,true,out string path,out bool legacy);
        if(file!=null)FileGuard.ValidateSettingsDirectory(dir);
        byte[] data=ReadData(file);
        if(legacy!=preview.Legacy||!data.AsSpan().SequenceEqual(preview.Data))throw new InvalidOperationException("Audit history changed");
        var rows=ReadTimeline(data,legacy);
        int removed=rows.RemoveAll(row=>CanPrune(row.Entry,preview.Cutoff));
        if(removed!=preview.Remove)throw new InvalidOperationException("Audit history changed");
        WriteRows(path,file,legacy,rows.Select(row=>row.Raw));
        LastWriteFailed=false;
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
