using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CleanupStudio;

internal static class HealthSnapshotDiff {
    internal const int CurrentSchemaVersion=1;
    internal const int MaxSnapshots=24;

    internal sealed record HealthSnapshot(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("capturedAtUtc")] string CapturedAtUtc,
        [property: JsonPropertyName("label")] string Label,
        [property: JsonPropertyName("freeBytes")] long FreeBytes,
        [property: JsonPropertyName("totalBytes")] long TotalBytes,
        [property: JsonPropertyName("pendingReboot")] bool PendingReboot,
        [property: JsonPropertyName("defenderStatus")] string DefenderStatus,
        [property: JsonPropertyName("secureBoot")] string SecureBoot,
        [property: JsonPropertyName("powerPlan")] string PowerPlan,
        [property: JsonPropertyName("bitLocker")] string BitLocker,
        [property: JsonPropertyName("tpm")] string Tpm,
        [property: JsonPropertyName("fastStartup")] bool? FastStartup,
        [property: JsonPropertyName("batteryWearPercent")] int? BatteryWearPercent,
        [property: JsonPropertyName("hiberfilBytes")] long? HiberfilBytes,
        [property: JsonPropertyName("pagefileBytes")] long? PagefileBytes,
        [property: JsonPropertyName("driverCount")] int DriverCount,
        [property: JsonPropertyName("driverDates")] Dictionary<string,string> DriverDates,
        [property: JsonPropertyName("eventShutdowns")] int? EventShutdowns,
        [property: JsonPropertyName("eventBugchecks")] int? EventBugchecks,
        [property: JsonPropertyName("eventCritical")] int? EventCritical,
        [property: JsonPropertyName("installedAppsCount")] int InstalledAppsCount,
        [property: JsonPropertyName("startupItemsCount")] int StartupItemsCount,
        [property: JsonPropertyName("browserCacheBytes")] long BrowserCacheBytes,
        [property: JsonPropertyName("runtimes")] Dictionary<string,string> Runtimes);

    internal sealed record FlagChange(
        [property: JsonPropertyName("field")] string Field,
        [property: JsonPropertyName("before")] string Before,
        [property: JsonPropertyName("after")] string After);

    internal sealed record DriverChange(
        [property: JsonPropertyName("key")] string Key,
        [property: JsonPropertyName("beforeDate")] string BeforeDate,
        [property: JsonPropertyName("afterDate")] string AfterDate,
        [property: JsonPropertyName("change")] string Change);

    internal sealed record RuntimeChange(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("before")] string Before,
        [property: JsonPropertyName("after")] string After);

    internal sealed record HealthDiffResult(
        [property: JsonPropertyName("beforeId")] string BeforeId,
        [property: JsonPropertyName("afterId")] string AfterId,
        [property: JsonPropertyName("beforeUtc")] string BeforeUtc,
        [property: JsonPropertyName("afterUtc")] string AfterUtc,
        [property: JsonPropertyName("freeBytesDelta")] long FreeBytesDelta,
        [property: JsonPropertyName("browserCacheDelta")] long BrowserCacheDelta,
        [property: JsonPropertyName("installedAppsDelta")] int InstalledAppsDelta,
        [property: JsonPropertyName("startupItemsDelta")] int StartupItemsDelta,
        [property: JsonPropertyName("driverCountDelta")] int DriverCountDelta,
        [property: JsonPropertyName("eventShutdownsDelta")] int? EventShutdownsDelta,
        [property: JsonPropertyName("eventBugchecksDelta")] int? EventBugchecksDelta,
        [property: JsonPropertyName("eventCriticalDelta")] int? EventCriticalDelta,
        [property: JsonPropertyName("flagChanges")] FlagChange[] FlagChanges,
        [property: JsonPropertyName("driverChanges")] DriverChange[] DriverChanges,
        [property: JsonPropertyName("runtimeChanges")] RuntimeChange[] RuntimeChanges);

    static readonly JsonSerializerOptions JsonOpts=new(){
        WriteIndented=false,
        PropertyNameCaseInsensitive=false,
        MaxDepth=6
    };

    internal static HealthSnapshot Sanitize(HealthSnapshot snap){
        var drivers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(snap.DriverDates!=null){
            foreach(var kv in snap.DriverDates.Take(64)){
                string k=SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine(kv.Key??""));
                string v=SupportDiagnostics.DisplayLine(kv.Value??"");
                if(k.Length is >0 and <=160&&v.Length<=32)drivers[k]=v;
            }
        }
        var runtimes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(snap.Runtimes!=null){
            foreach(var kv in snap.Runtimes.Take(32)){
                string k=SupportDiagnostics.DisplayLine(kv.Key??"");
                string v=SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine(kv.Value??""));
                if(k.Length is >0 and <=64&&v.Length<=64)runtimes[k]=v;
            }
        }
        string id=string.IsNullOrWhiteSpace(snap.Id)?Guid.NewGuid().ToString("N")[..12]:SupportDiagnostics.DisplayLine(snap.Id);
        string utc=string.IsNullOrWhiteSpace(snap.CapturedAtUtc)?DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture):snap.CapturedAtUtc;
        string lbl=SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine(snap.Label??""));
        if(lbl.Length>80)lbl=lbl[..80];
        return snap with {
            SchemaVersion=CurrentSchemaVersion,
            Id=id,
            CapturedAtUtc=utc,
            Label=lbl,
            DefenderStatus=SupportDiagnostics.DisplayLine(snap.DefenderStatus??"Unavailable"),
            SecureBoot=SupportDiagnostics.DisplayLine(snap.SecureBoot??"Unavailable"),
            PowerPlan=SupportDiagnostics.DisplayLine(snap.PowerPlan??"Unknown"),
            BitLocker=SupportDiagnostics.DisplayLine(snap.BitLocker??"Unavailable"),
            Tpm=SupportDiagnostics.DisplayLine(snap.Tpm??"Unavailable"),
            DriverDates=drivers,
            Runtimes=runtimes
        };
    }

    internal static HealthSnapshot[] Load(string storeDir){
        string file=Path.Combine(storeDir,"health-snapshots.json");
        if(!File.Exists(file))return [];
        try{
            using var opened=FileGuard.OpenRegularRead(file);
            if(opened.Stream.Length is <=0 or >1024*1024)return [];
            var arr=JsonSerializer.Deserialize<HealthSnapshot[]>(opened.Stream,JsonOpts);
            if(arr==null)return [];
            return arr.Where(s=>s!=null&&s.SchemaVersion==CurrentSchemaVersion).Take(MaxSnapshots).ToArray();
        }catch{return [];}
    }

    internal static HealthSnapshot[] Save(string storeDir,HealthSnapshot snapshot){
        var list=Load(storeDir).ToList();
        var clean=Sanitize(snapshot);
        list.Insert(0,clean);
        if(list.Count>MaxSnapshots)list.RemoveRange(MaxSnapshots,list.Count-MaxSnapshots);
        string file=Path.Combine(storeDir,"health-snapshots.json");
        FileGuard.CreateSettingsDirectory(storeDir);
        using var existing=AppSettings.OpenExisting(file);
        AppSettings.WriteText(file,JsonSerializer.Serialize(list.ToArray(),JsonOpts),new UTF8Encoding(false),existing,settings:true);
        return list.ToArray();
    }

    internal static HealthDiffResult Compare(HealthSnapshot before,HealthSnapshot after){
        if(before==null||after==null)throw new ArgumentNullException(before==null?nameof(before):nameof(after));
        var flags=new List<FlagChange>();
        void CheckFlag(string name,string b,string a){
            if(!string.Equals(b??"",a??"",StringComparison.OrdinalIgnoreCase))
                flags.Add(new FlagChange(name,b??"",a??""));
        }
        CheckFlag("pendingReboot",before.PendingReboot?"true":"false",after.PendingReboot?"true":"false");
        CheckFlag("defenderStatus",before.DefenderStatus,after.DefenderStatus);
        CheckFlag("secureBoot",before.SecureBoot,after.SecureBoot);
        CheckFlag("powerPlan",before.PowerPlan,after.PowerPlan);
        CheckFlag("bitLocker",before.BitLocker,after.BitLocker);
        CheckFlag("tpm",before.Tpm,after.Tpm);
        CheckFlag("fastStartup",before.FastStartup?.ToString()??"Unavailable",after.FastStartup?.ToString()??"Unavailable");
        if(before.BatteryWearPercent!=after.BatteryWearPercent)
            flags.Add(new FlagChange("batteryWearPercent",before.BatteryWearPercent?.ToString(CultureInfo.InvariantCulture)??"Unavailable",after.BatteryWearPercent?.ToString(CultureInfo.InvariantCulture)??"Unavailable"));

        var driverChanges=new List<DriverChange>();
        var bDrv=before.DriverDates??new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var aDrv=after.DriverDates??new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string key in bDrv.Keys.Union(aDrv.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(k=>k,StringComparer.OrdinalIgnoreCase)){
            bool inB=bDrv.TryGetValue(key,out string bd);
            bool inA=aDrv.TryGetValue(key,out string ad);
            if(!inB&&inA)driverChanges.Add(new DriverChange(key,"",ad,"added"));
            else if(inB&&!inA)driverChanges.Add(new DriverChange(key,bd,"","removed"));
            else if(!string.Equals(bd,ad,StringComparison.OrdinalIgnoreCase))driverChanges.Add(new DriverChange(key,bd,ad,"updated"));
        }

        var runtimeChanges=new List<RuntimeChange>();
        var bRun=before.Runtimes??new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var aRun=after.Runtimes??new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string key in bRun.Keys.Union(aRun.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(k=>k,StringComparer.OrdinalIgnoreCase)){
            bRun.TryGetValue(key,out string bv);
            aRun.TryGetValue(key,out string av);
            if(!string.Equals(bv??"",av??"",StringComparison.OrdinalIgnoreCase))
                runtimeChanges.Add(new RuntimeChange(key,bv??"",av??""));
        }

        int? Delta(int? b,int? a)=>b.HasValue&&a.HasValue?a.Value-b.Value:null;
        return new HealthDiffResult(
            before.Id,after.Id,before.CapturedAtUtc,after.CapturedAtUtc,
            after.FreeBytes-before.FreeBytes,
            after.BrowserCacheBytes-before.BrowserCacheBytes,
            after.InstalledAppsCount-before.InstalledAppsCount,
            after.StartupItemsCount-before.StartupItemsCount,
            after.DriverCount-before.DriverCount,
            Delta(before.EventShutdowns,after.EventShutdowns),
            Delta(before.EventBugchecks,after.EventBugchecks),
            Delta(before.EventCritical,after.EventCritical),
            flags.ToArray(),
            driverChanges.ToArray(),
            runtimeChanges.ToArray());
    }
}
