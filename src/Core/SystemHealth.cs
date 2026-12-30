using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanupStudio;

internal static class SystemHealth {
    internal sealed record PendingRebootInfo(
        [property: JsonPropertyName("cbsPending")] bool CbsPending,
        [property: JsonPropertyName("windowsUpdatePending")] bool WindowsUpdatePending,
        [property: JsonPropertyName("pendingFileRenames")] int PendingFileRenames){
        [JsonPropertyName("anyPending")] public bool AnyPending=>CbsPending||WindowsUpdatePending||PendingFileRenames>0;
    }
    internal sealed record DefenderHealthInfo(
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("signatureVersion")] string SignatureVersion,
        [property: JsonPropertyName("ageDays")] int? AgeDays,
        [property: JsonPropertyName("realTimeEnabled")] bool? RealTimeEnabled);
    internal sealed record DriveHealthInfo(
        [property: JsonPropertyName("device")] string Device,
        [property: JsonPropertyName("mediaType")] string MediaType,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("wearPercent")] int? WearPercent,
        [property: JsonPropertyName("tempC")] int? TempC,
        [property: JsonPropertyName("note")] string Note);
    internal sealed record StoreInfo(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("bytes")] long? Bytes,
        [property: JsonPropertyName("guidance")] string Guidance);
    internal sealed record Report(
        [property: JsonPropertyName("elevated")] bool Elevated,
        [property: JsonPropertyName("reboot")] PendingRebootInfo Reboot,
        [property: JsonPropertyName("defender")] DefenderHealthInfo Defender,
        [property: JsonPropertyName("drives")] DriveHealthInfo[] Drives,
        [property: JsonPropertyName("stores")] StoreInfo[] Stores);

    internal static PendingRebootInfo ReadPendingReboot(Func<string,string,object> regReader=null){
        object ReadVal(string subKey,string name){
            if(regReader!=null)return regReader(subKey,name);
            try{
                using var view=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
                using var k=view.OpenSubKey(subKey,false);
                if(k==null)return null;
                return name==null?true:k.GetValue(name);
            }catch{return null;}
        }
        bool cbs=ReadVal(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",null)!=null;
        bool wu=ReadVal(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",null)!=null;
        int renames=0;
        var raw=ReadVal(@"SYSTEM\CurrentControlSet\Control\Session Manager","PendingFileRenameOperations");
        if(raw is string[] arr)renames=arr.Count(s=>!string.IsNullOrWhiteSpace(s));
        return new PendingRebootInfo(cbs,wu,renames);
    }

    internal static DefenderHealthInfo ReadDefender(DateTime? nowUtc=null,Func<string,string,object> regReader=null){
        object ReadVal(string subKey,string name){
            if(regReader!=null)return regReader(subKey,name);
            try{
                using var view=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
                using var k=view.OpenSubKey(subKey,false);
                return k?.GetValue(name);
            }catch{return null;}
        }
        string sigVer=ReadVal(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","AVSignatureVersion") as string
            ??ReadVal(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","ASSignatureVersion") as string;
        int? ageDays=null;
        var updatedObj=ReadVal(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","SignaturesLastUpdated");
        if(updatedObj is byte[] bytes&&bytes.Length==8){
            long ft=BitConverter.ToInt64(bytes,0);
            if(ft>0&&ft<=2650467743999999999L){
                try{
                    var dt=DateTime.FromFileTimeUtc(ft);
                    ageDays=Math.Max(0,(int)((nowUtc??DateTime.UtcNow)-dt).TotalDays);
                }catch(ArgumentOutOfRangeException){}
            }
        }
        bool? rtEnabled=null;
        var disableRt=ReadVal(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection","DisableRealtimeMonitoring");
        if(disableRt is int d)rtEnabled=d==0;
        string status=string.IsNullOrWhiteSpace(sigVer)?"Unavailable":
            rtEnabled==false?"Disabled":
            ageDays is >7?"Outdated":"Healthy";
        return new DefenderHealthInfo(status,SupportDiagnostics.DisplayLine(sigVer??""),ageDays,rtEnabled);
    }

    // Parse SMART / Storage Reliability lines safely (e.g. from test fixtures or optional read-only queries).
    internal static DriveHealthInfo[] ParseSmartSummary(string raw){
        if(string.IsNullOrWhiteSpace(raw))return [];
        var list=new List<DriveHealthInfo>();
        foreach(string line in raw.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            // Format: "<Device>|<MediaType>|<HealthStatus>|<WearPct>|<TempC>"
            var parts=line.Split('|');
            if(parts.Length<3)continue;
            string dev=SupportDiagnostics.DisplayLine(parts[0]).Trim();
            string media=SupportDiagnostics.DisplayLine(parts[1]).Trim();
            string st=SupportDiagnostics.DisplayLine(parts[2]).Trim();
            if(string.IsNullOrEmpty(dev)||dev.Length>128)continue;
            int? wear=parts.Length>3&&int.TryParse(parts[3].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int w)&&w is >=0 and <=100?w:null;
            int? temp=parts.Length>4&&int.TryParse(parts[4].Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out int t)&&t is >=-20 and <=130?t:null;
            list.Add(new DriveHealthInfo(dev,string.IsNullOrEmpty(media)?"Disk":media,string.IsNullOrEmpty(st)?"Unknown":st,wear,temp,null));
            if(list.Count>=32)break;
        }
        return list.ToArray();
    }

    internal static DriveHealthInfo[] ReadDriveHealth(){
        bool elevated=SystemStorageAnalyzer.IsElevated();
        var list=new List<DriveHealthInfo>();
        try{
            foreach(var d in DriveInfo.GetDrives()){
                if(d.DriveType!=DriveType.Fixed||!d.IsReady)continue;
                string name=d.Name.TrimEnd('\\');
                string media=FileGuard.QueryVolumeSeekPenalty(d.Name) switch{false=>"SSD / NVMe",true=>"HDD",_=>"Fixed"};
                list.Add(new DriveHealthInfo(name,media,elevated?"Healthy":"Requires administrator",null,null,
                    elevated?null:"SMART wear/temperature requires administrator rights."));
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        return list.ToArray();
    }

    internal static Report Inspect(CancellationToken token,bool includeDiskMeasure=true){
        bool elevated=SystemStorageAnalyzer.IsElevated();
        var reboot=ReadPendingReboot();
        var defender=ReadDefender();
        var drives=ReadDriveHealth();
        var stores=new List<StoreInfo>();
        string win=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(includeDiskMeasure&&!string.IsNullOrEmpty(win)){
            var swDist=SystemStorageAnalyzer.Measure(Path.Combine(win,@"SoftwareDistribution\Download"),"SoftwareDistribution","Windows Update download cache",true,token);
            stores.Add(new StoreInfo("SoftwareDistribution",swDist.status,swDist.bytes,"Managed by Windows Update service."));
            var doCache=SystemStorageAnalyzer.Measure(Path.Combine(win,@"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),"Delivery Optimization","Peer update cache",true,token);
            stores.Add(new StoreInfo("Delivery Optimization",doCache.status,doCache.bytes,"Cleared via Settings → Delivery Optimization or Disk Cleanup."));
        }
        stores.Add(new StoreInfo("WinSxS",elevated?"Available":"Requires administrator",null,
            "Manual check only: Dism /Online /Cleanup-Image /AnalyzeComponentStore (never run automatically)."));
        stores.Add(new StoreInfo("System Restore",elevated?"Available":"Requires administrator",null,
            "Managed via Windows System Protection (vssadmin list shadowstorage)."));
        return new Report(elevated,reboot,defender,drives,stores.ToArray());
    }
}
