using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;

internal static class SupportBundle {
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    static readonly Encoding Utf8NoBom=new UTF8Encoding(false);
    static readonly Regex SecretPattern=new(
        @"(?i)(?:https?://[^\s/@:]+:[^\s/@]+@|[?&](?:sig|key|token|auth|access_token)=[^\s&""']+|\b(?:S-1-5-21-(?:\d+-){3}\d+|[\w.+-]+@[\w.-]+\.[\w-]+|hf_[A-Za-z0-9_-]{8,}|ghp_[A-Za-z0-9]{12,}|github_pat_[A-Za-z0-9_]{12,}|sk-[A-Za-z0-9_-]{12,}|Bearer\s+[A-Za-z0-9._~+/=-]{8,}|(?:api[_-]?key|token|password|secret|cookie)\s*[:=]\s*[^\s,;""']+))",
        RegexOptions.CultureInvariant);

    internal static readonly string[] EntryNames=[
        "summary.txt",
        "sources.json",
        "settings-redacted.json",
        "recent-audit.json",
        "system-health.json"
    ];

    internal sealed record Inputs(
        string Version,
        string Distribution,
        bool Portable,
        AppSettings.SettingsData Settings,
        SupportDiagnostics.Report Diagnostics,
        SystemHealth.Report Health,
        AuditEntry[] RecentAudit,
        int RulesCount,
        int SnapshotsCount,
        UpdateSources.ProbeEnv Env=null,
        string UserName=null,
        string MachineName=null,PlatformHealth.Counts Events=null);

    internal static bool ContainsSecret(string text)=>text!=null&&SecretPattern.IsMatch(text);

    internal static string ScrubSecrets(string text,UpdateSources.ProbeEnv env=null,string userName=null,string machineName=null){
        if(string.IsNullOrEmpty(text))return "";
        string scrubbed=SecretPattern.Replace(text,"[REDACTED]");
        return SupportDiagnostics.MaskPaths(scrubbed,env,userName,machineName,maskTokens:true);
    }

    internal static Dictionary<string,string> BuildEntries(Inputs input){
        string Clean(string s)=>ScrubSecrets(s,input.Env,input.UserName,input.MachineName);
        var summary=new StringBuilder(512);
        summary.AppendLine(CultureInfo.InvariantCulture,$"Cleanup Studio {input.Version} ({input.Distribution}, {(input.Portable?"Portable":"Standard")})");
        summary.AppendLine(CultureInfo.InvariantCulture,$"OS: {input.Diagnostics.Os} ({input.Diagnostics.Arch}, OS {input.Diagnostics.OsArch})");
        summary.AppendLine(CultureInfo.InvariantCulture,$"Categories: {CleanupCatalog.Rules.Length} · Custom rules: {input.RulesCount} · Disk snapshots: {input.SnapshotsCount}");
        summary.AppendLine(CultureInfo.InvariantCulture,$"Elevated: {input.Health.Elevated} · RebootPending: {input.Health.Reboot.AnyPending} · Defender: {input.Health.Defender.Status}");
        summary.AppendLine("Note: Personal paths, usernames, hostnames, tokens and file contents are omitted.");

        var settingsJson=JsonSerializer.Serialize(new JObj{
            ["schemaVersion"]=1,
            ["theme"]=input.Settings?.ThemeMode??"System",
            ["lang"]=input.Settings?.Language??"auto",
            ["privacy"]=input.Settings?.Privacy??false,
            ["profile"]=input.Settings?.CleanupProfile??"Basic",
            ["ttlDays"]=input.Settings?.QuarantineTtlDays??30,
            ["schedule"]=input.Settings?.Schedule??"Off",
            ["customRulesCount"]=input.RulesCount
        },PrettyJson);

        var auditRows=(input.RecentAudit??[]).TakeLast(20).Select(a=>new JObj{
            ["utc"]=a.Utc,
            ["action"]=SupportDiagnostics.DisplayLine(a.Kind??""),
            ["items"]=a.Count,
            ["bytes"]=a.Bytes,
            ["status"]=SupportDiagnostics.DisplayLine(a.Status??""),
            ["reversible"]=a.Reversible,
            ["detail"]=string.IsNullOrEmpty(a.Detail)?"":"[REDACTED]"
        }).ToArray();

        var healthFields=new JObj{
            ["elevated"]=input.Health.Elevated,
            ["reboot"]=input.Health.Reboot,
            ["defender"]=input.Health.Defender,
            ["drives"]=input.Health.Drives.Select(d=>new JObj{["MediaType"]=d.MediaType,["Status"]=d.Status,["WearPercent"]=d.WearPercent,["TempC"]=d.TempC}).ToArray(),
            ["stores"]=input.Health.Stores.Select(s=>new JObj{["Name"]=s.Name,["Status"]=s.Status,["Bytes"]=s.Bytes}).ToArray()
        };
        if(input.Events!=null)healthFields["systemEvents30d"]=input.Events;
        var healthJson=JsonSerializer.Serialize(healthFields,PrettyJson);

        return new Dictionary<string,string>(StringComparer.Ordinal){
            ["summary.txt"]=Clean(summary.ToString().TrimEnd()),
            ["sources.json"]=SupportDiagnostics.FormatJson(input.Diagnostics,input.Env,input.UserName,input.MachineName),
            ["settings-redacted.json"]=Clean(settingsJson),
            ["recent-audit.json"]=Clean(JsonSerializer.Serialize(auditRows,PrettyJson)),
            ["system-health.json"]=Clean(healthJson)
        };
    }

    internal static void WriteZip(string outputPath,Inputs input){
        string full=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(outputPath));
        if(!string.Equals(Path.GetExtension(full),".zip",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected .zip destination");
        string dir=Path.GetDirectoryName(full);
        if(string.IsNullOrEmpty(dir)||!FileGuard.SafeDirectory(dir))throw new IOException("Unsafe target directory");
        if(File.Exists(full)||Directory.Exists(full))throw new IOException("Target already exists");
        var entries=BuildEntries(input);
        string tmp=full+"."+Guid.NewGuid().ToString("N")+".tmp";
        var fixedStamp=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        try{
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var zip=new ZipArchive(fs,ZipArchiveMode.Create,leaveOpen:false)){
                foreach(string name in EntryNames){
                    var entry=zip.CreateEntry(name,CompressionLevel.Optimal);
                    entry.LastWriteTime=fixedStamp;
                    using var writer=new StreamWriter(entry.Open(),Utf8NoBom);
                    writer.Write(entries[name]);
                }
            }
            File.Move(tmp,full,overwrite:false);
        }catch{
            try{if(File.Exists(tmp))File.Delete(tmp);}catch{}
            throw;
        }
    }
}
