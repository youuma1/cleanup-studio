using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CleanupStudio;

internal static class SettingsBackup {
    internal const int CurrentSchemaVersion=1;
    internal const int MaxBackupBytes=256*1024;

    internal sealed record PortableRule(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("pattern")] string Pattern,
        [property: JsonPropertyName("folder")] string Folder,
        [property: JsonPropertyName("minAgeDays")] int MinAgeDays,
        [property: JsonPropertyName("maxDepth")] int MaxDepth,
        [property: JsonPropertyName("enabled")] bool Enabled);

    internal sealed record UpdatePolicy(
        [property:JsonPropertyName("manager")] string Manager,
        [property:JsonPropertyName("id")] string Id,
        [property:JsonPropertyName("version")] string Version,
        [property:JsonPropertyName("reason")] string Reason,
        [property:JsonPropertyName("reviewOn")] DateOnly? ReviewOn);

    static bool ValidPolicy(UpdatePolicy policy)=>policy!=null&&
        UpdateSources.IsKnownSource(policy.Manager)&&UpdateSources.IsValidPackageId(policy.Manager,policy.Id)&&
        (policy.Version??"").Length<=96&&!HasSecret(policy.Version)&&UpdateIgnoreStore.ValidReason(policy.Reason);

    internal sealed record Payload(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("exportedAtUtc")] string ExportedAtUtc,
        [property: JsonPropertyName("privacyExport")] bool PrivacyExport,
        [property: JsonPropertyName("theme")] string Theme,
        [property: JsonPropertyName("language")] string Language,
        [property: JsonPropertyName("compact")] bool Compact,
        [property: JsonPropertyName("privacy")] bool Privacy,
        [property: JsonPropertyName("cleanupProfile")] string CleanupProfile,
        [property: JsonPropertyName("selections")] string[][] Selections,
        [property: JsonPropertyName("quarantineTtlDays")] int QuarantineTtlDays,
        [property: JsonPropertyName("lowDiskThresholdPercent")] int LowDiskThresholdPercent,
        [property: JsonPropertyName("minimizeToTray")] bool MinimizeToTray,
        [property: JsonPropertyName("checkUpdatesOnStartup")] bool CheckUpdatesOnStartup,
        [property: JsonPropertyName("customRules")] PortableRule[] CustomRules,
        [property: JsonPropertyName("diskBookmarks")] string[] DiskBookmarks,
        [property: JsonPropertyName("pinnedPackages")] string[] PinnedPackages,
        [property: JsonPropertyName("skippedVersions")] Dictionary<string,string> SkippedVersions,
        [property: JsonPropertyName("githubReleases")] string[] GitHubReleases,
        [property:JsonPropertyName("updatePolicies")] UpdatePolicy[] UpdatePolicies=null,
        [property:JsonPropertyName("venvRoots")] string[] VenvRoots=null);

    internal sealed record DiffRow(
        [property: JsonPropertyName("field")] string Field,
        [property: JsonPropertyName("before")] string Before,
        [property: JsonPropertyName("after")] string After);

    static readonly JsonSerializerOptions JsonOpts=new(){
        WriteIndented=true,
        PropertyNameCaseInsensitive=false,
        AllowTrailingCommas=false,
        MaxDepth=6
    };

    static string CleanValue(string s,int maxLen=128){
        string v=SupportDiagnostics.DisplayLine(s??"").Trim();
        return v.Length>maxLen?v[..maxLen]:v;
    }

    static bool HasSecret(string s)=>!string.IsNullOrEmpty(s)&&SupportBundle.ContainsSecret(s);

    internal static Payload PrepareExport(Payload input,bool privacy){
        ArgumentNullException.ThrowIfNull(input);
        var rules=(input.CustomRules??[]).Take(64).Select(r=>new PortableRule(
            CleanValue(r.Name,80),
            CleanValue(r.Pattern,160),
            privacy?"":CleanValue(r.Folder,260),
            Math.Clamp(r.MinAgeDays,0,3650),
            Math.Clamp(r.MaxDepth,0,8),
            r.Enabled)).Where(r=>!HasSecret(r.Name)&&!HasSecret(r.Pattern)&&!HasSecret(r.Folder)).ToArray();

        var bookmarks=privacy?Array.Empty<string>():(input.DiskBookmarks??[]).Take(32)
            .Select(b=>CleanValue(b,260)).Where(b=>b.Length>0&&!HasSecret(b)).ToArray();

        var pins=(input.PinnedPackages??[]).Take(256)
            .Select(p=>CleanValue(p,128)).Where(p=>p.Length>0&&!HasSecret(p)).ToArray();

        var skipped=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(input.SkippedVersions!=null){
            foreach(var kv in input.SkippedVersions.Take(256)){
                string k=CleanValue(kv.Key,128),v=CleanValue(kv.Value,64);
                if(k.Length>0&&v.Length>0&&!HasSecret(k)&&!HasSecret(v))skipped[k]=v;
            }
        }

        var gh=(input.GitHubReleases??[]).Take(64)
            .Select(r=>CleanValue(r,128)).Where(r=>r.Length>0&&!HasSecret(r)&&r.Contains('/')&&!r.Contains("://",StringComparison.Ordinal)).ToArray();

        var selections=(input.Selections??[[],[],[],[]]).Take(4)
            .Select(arr=>(arr??[]).Take(64).Select(s=>CleanValue(s,64)).Where(s=>s.Length>0&&!HasSecret(s)).ToArray()).ToArray();

        return new Payload(
            CurrentSchemaVersion,
            string.IsNullOrWhiteSpace(input.ExportedAtUtc)?DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture):input.ExportedAtUtc,
            privacy,
            CleanValue(string.IsNullOrWhiteSpace(input.Theme)?"System":input.Theme,32),
            CleanValue(string.IsNullOrWhiteSpace(input.Language)?"auto":input.Language,16),
            input.Compact,
            input.Privacy,
            CleanValue(string.IsNullOrWhiteSpace(input.CleanupProfile)?"Basic":input.CleanupProfile,32),
            selections,
            Math.Clamp(input.QuarantineTtlDays,1,365),
            Math.Clamp(input.LowDiskThresholdPercent,5,50),
            input.MinimizeToTray,
            input.CheckUpdatesOnStartup,
            rules,bookmarks,pins,skipped,gh,(input.UpdatePolicies??[]).Where(ValidPolicy).Take(256)
                .Select(p=>privacy?p with {Reason=null}:p).ToArray(),
            privacy?[]:(input.VenvRoots??[]).Take(64).Where(r=>r is {Length:>0 and <=1024}&&
                FileGuard.IsAbsoluteDrivePath(r)&&CleanValue(r,1024)==r&&!HasSecret(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    internal static string Serialize(Payload input,bool privacy)=>
        JsonSerializer.Serialize(PrepareExport(input,privacy),JsonOpts);

    internal static Payload ParseAndValidate(string json){
        if(string.IsNullOrWhiteSpace(json)||json.Length>MaxBackupBytes)
            throw new InvalidDataException("Backup JSON is empty or exceeds size limit.");
        if(SupportBundle.ContainsSecret(json))
            throw new InvalidDataException("Backup JSON contains secret-shaped values and was rejected.");
        var parsed=JsonSerializer.Deserialize<Payload>(json,JsonOpts)
            ??throw new InvalidDataException("Invalid backup JSON.");
        if(parsed.SchemaVersion!=CurrentSchemaVersion)
            throw new InvalidDataException($"Unsupported backup schemaVersion: {parsed.SchemaVersion}");
        if(parsed.QuarantineTtlDays is <1 or >365)
            throw new InvalidDataException("Invalid quarantineTtlDays.");
        if(parsed.LowDiskThresholdPercent is <5 or >50)
            throw new InvalidDataException("Invalid lowDiskThresholdPercent.");
        if((parsed.CustomRules?.Length??0)>64||(parsed.DiskBookmarks?.Length??0)>32||
           (parsed.PinnedPackages?.Length??0)>256||(parsed.GitHubReleases?.Length??0)>64||(parsed.VenvRoots?.Length??0)>64)
            throw new InvalidDataException("Backup collection exceeds safety limits.");
        if(parsed.UpdatePolicies is { } policies&&(policies.Length>256||!policies.All(ValidPolicy)))
            throw new InvalidDataException("Invalid update policy.");
        return parsed;
    }

    internal static DiffRow[] BuildDiff(Payload current,Payload incoming){
        if(current==null||incoming==null)throw new ArgumentNullException(current==null?nameof(current):nameof(incoming));
        var rows=new List<DiffRow>();
        void Add(string field,string b,string a){
            if(!string.Equals(b??"",a??"",StringComparison.Ordinal))
                rows.Add(new DiffRow(field,b??"",a??""));
        }
        Add("theme",current.Theme,incoming.Theme);
        Add("language",current.Language,incoming.Language);
        Add("compact",current.Compact.ToString(),incoming.Compact.ToString());
        Add("privacy",current.Privacy.ToString(),incoming.Privacy.ToString());
        Add("cleanupProfile",current.CleanupProfile,incoming.CleanupProfile);
        Add("quarantineTtlDays",current.QuarantineTtlDays.ToString(CultureInfo.InvariantCulture),incoming.QuarantineTtlDays.ToString(CultureInfo.InvariantCulture));
        Add("lowDiskThresholdPercent",current.LowDiskThresholdPercent.ToString(CultureInfo.InvariantCulture),incoming.LowDiskThresholdPercent.ToString(CultureInfo.InvariantCulture));
        Add("minimizeToTray",current.MinimizeToTray.ToString(),incoming.MinimizeToTray.ToString());
        Add("checkUpdatesOnStartup",current.CheckUpdatesOnStartup.ToString(),incoming.CheckUpdatesOnStartup.ToString());
        Add("customRules",(current.CustomRules?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.CustomRules?.Length??0).ToString(CultureInfo.InvariantCulture));
        Add("diskBookmarks",(current.DiskBookmarks?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.DiskBookmarks?.Length??0).ToString(CultureInfo.InvariantCulture));
        Add("pinnedPackages",(current.PinnedPackages?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.PinnedPackages?.Length??0).ToString(CultureInfo.InvariantCulture));
        Add("skippedVersions",(current.SkippedVersions?.Count??0).ToString(CultureInfo.InvariantCulture),(incoming.SkippedVersions?.Count??0).ToString(CultureInfo.InvariantCulture));
        Add("updatePolicies",(current.UpdatePolicies?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.UpdatePolicies?.Length??0).ToString(CultureInfo.InvariantCulture));
        Add("venvRoots",(current.VenvRoots?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.VenvRoots?.Length??0).ToString(CultureInfo.InvariantCulture));
        Add("githubReleases",(current.GitHubReleases?.Length??0).ToString(CultureInfo.InvariantCulture),(incoming.GitHubReleases?.Length??0).ToString(CultureInfo.InvariantCulture));
        return rows.ToArray();
    }
}
