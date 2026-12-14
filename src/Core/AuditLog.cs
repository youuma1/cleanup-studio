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
}

internal sealed class AuditLogStore {
    const int MaxEntries=500;
    const int MaxBytes=512*1024;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    readonly string dir;
    readonly string path;

    internal AuditLogStore(string local){
        dir=AppSettings.AppDataDirectory(local);
        path=Path.Combine(dir,"audit-log.json");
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
                .Where(e=>e!=null&&!string.IsNullOrWhiteSpace(e.Utc)&&!string.IsNullOrWhiteSpace(e.Kind))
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
        Detail=string.IsNullOrEmpty(e.Detail)?"":"[private]"
    };

    internal void Append(string kind,int count,long bytes,string status,bool reversible,string detail=""){
        if(string.IsNullOrWhiteSpace(kind))return;
        var entry=new AuditEntry{
            Id=Guid.NewGuid().ToString("N"),
            Utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            Kind=kind,
            Count=Math.Max(0,count),
            Bytes=Math.Max(0,bytes),
            Status=string.IsNullOrWhiteSpace(status)?"ok":status,
            Reversible=reversible,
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
                if(existing.Stream.Length>0&&existing.Stream.Length<=MaxBytes){
                    try{list=JsonSerializer.Deserialize<List<AuditEntry>>(existing.Stream)??new List<AuditEntry>();}
                    catch{list=new List<AuditEntry>();}
                }
            }
            list.Add(entry);
            if(list.Count>MaxEntries)list=list.Skip(list.Count-MaxEntries).ToList();
            string json=JsonSerializer.Serialize(list);
            while(Utf8.GetByteCount(json)>MaxBytes&&list.Count>1){
                list.RemoveAt(0);
                json=JsonSerializer.Serialize(list);
            }
            AppSettings.WriteText(path,json,Utf8,existing,settings:true);
        }catch{}
    }

    static string SanitizeDetail(string value){
        if(string.IsNullOrWhiteSpace(value))return "";
        string clean=value.Replace('\r',' ').Replace('\n',' ').Trim();
        return clean.Length>200?clean.Substring(0,200):clean;
    }

    internal string Export(bool privacy,bool json){
        var entries=Load(privacy);
        if(json){
            return JsonSerializer.Serialize(new{
                generatedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
                privacy,
                count=entries.Length,
                entries
            },new JsonSerializerOptions{WriteIndented=true});
        }
        var sb=new StringBuilder();
        sb.AppendLine($"Cleanup Studio Audit Log · {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z · Privacy={privacy}");
        foreach(var e in entries){
            sb.AppendLine($"{e.Utc} | {e.Kind} | count={e.Count} | bytes={e.Bytes} | status={e.Status} | reversible={e.Reversible} | {e.Detail}");
        }
        return sb.ToString();
    }

    internal void SaveExport(string filePath,bool privacy,bool json){
        string ext=json?".json":".txt";
        if(string.IsNullOrWhiteSpace(filePath)||
           !string.Equals(Path.GetExtension(filePath),ext,StringComparison.OrdinalIgnoreCase)||
           !FileGuard.IsAbsoluteDrivePath(filePath))throw new IOException();
        string full=Path.GetFullPath(filePath);
        string parent=Path.GetDirectoryName(full);
        if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent))throw new IOException();
        string body=Export(privacy,json);
        using var lease=FileGuard.HoldDirectory(parent,reportPathErrors:true);
        using var existing=AppSettings.OpenExisting(full,true);
        AppSettings.WriteText(full,body,Utf8,existing,settings:false);
    }
}
