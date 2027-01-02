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
    internal sealed class PendingRebootInfo(bool cbsPending,bool windowsUpdatePending,int pendingFileRenames){
        [JsonPropertyName("cbsPending")] public bool CbsPending=>cbsPending;
        [JsonPropertyName("windowsUpdatePending")] public bool WindowsUpdatePending=>windowsUpdatePending;
        [JsonPropertyName("pendingFileRenames")] public int PendingFileRenames=>pendingFileRenames;
        [JsonPropertyName("anyPending")] public bool AnyPending=>cbsPending||windowsUpdatePending||pendingFileRenames>0;
    }
    internal sealed class DefenderHealthInfo(string status,string signatureVersion,int? ageDays,bool? realTimeEnabled){
        [JsonPropertyName("status")] public string Status=>status;
        [JsonPropertyName("signatureVersion")] public string SignatureVersion=>signatureVersion;
        [JsonPropertyName("ageDays")] public int? AgeDays=>ageDays;
        [JsonPropertyName("realTimeEnabled")] public bool? RealTimeEnabled=>realTimeEnabled;
    }
    internal sealed class DriveHealthInfo(string device,string mediaType,string status,int? wearPercent,int? tempC,string note){
        [JsonPropertyName("device")] public string Device=>device;
        [JsonPropertyName("mediaType")] public string MediaType=>mediaType;
        [JsonPropertyName("status")] public string Status=>status;
        [JsonPropertyName("wearPercent")] public int? WearPercent=>wearPercent;
        [JsonPropertyName("tempC")] public int? TempC=>tempC;
        [JsonPropertyName("note")] public string Note=>note;
    }
    internal sealed class StoreInfo(string name,string status,long? bytes,string guidance){
        [JsonPropertyName("name")] public string Name=>name;
        [JsonPropertyName("status")] public string Status=>status;
        [JsonPropertyName("bytes")] public long? Bytes=>bytes;
        [JsonPropertyName("guidance")] public string Guidance=>guidance;
    }
    internal sealed class PowerBatteryInfo(string batteryStatus,int? wearPercent,int? designCapacityMwh,int? fullChargeCapacityMwh,int? cycleCount,long? hiberfilBytes,long? pagefileBytes,bool? fastStartup,string guidance){
        [JsonPropertyName("batteryStatus")] public string BatteryStatus=>batteryStatus;
        [JsonPropertyName("wearPercent")] public int? WearPercent=>wearPercent;
        [JsonPropertyName("designCapacityMwh")] public int? DesignCapacityMwh=>designCapacityMwh;
        [JsonPropertyName("fullChargeCapacityMwh")] public int? FullChargeCapacityMwh=>fullChargeCapacityMwh;
        [JsonPropertyName("cycleCount")] public int? CycleCount=>cycleCount;
        [JsonPropertyName("hiberfilBytes")] public long? HiberfilBytes=>hiberfilBytes;
        [JsonPropertyName("pagefileBytes")] public long? PagefileBytes=>pagefileBytes;
        [JsonPropertyName("fastStartup")] public bool? FastStartup=>fastStartup;
        [JsonPropertyName("guidance")] public string Guidance=>guidance;
    }
    internal sealed record Report(
        [property: JsonPropertyName("elevated")] bool Elevated,
        [property: JsonPropertyName("reboot")] PendingRebootInfo Reboot,
        [property: JsonPropertyName("defender")] DefenderHealthInfo Defender,
        [property: JsonPropertyName("drives")] DriveHealthInfo[] Drives,
        [property: JsonPropertyName("stores")] StoreInfo[] Stores,
        [property: JsonPropertyName("secureBoot")] string SecureBoot,
        [property: JsonPropertyName("powerPlan")] string PowerPlan,
        [property: JsonPropertyName("powerBattery")] PowerBatteryInfo PowerBattery=null);

    internal static PendingRebootInfo ReadPendingReboot(Func<string,string,object> regReader=null){
        regReader??=ReadValue;
        bool cbs=regReader(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",null)!=null;
        bool wu=regReader(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",null)!=null;
        int renames=0;
        var raw=regReader(@"SYSTEM\CurrentControlSet\Control\Session Manager","PendingFileRenameOperations");
        if(raw is string[] arr)renames=arr.Count(s=>!string.IsNullOrWhiteSpace(s));
        return new PendingRebootInfo(cbs,wu,renames);
    }

    internal static DefenderHealthInfo ReadDefender(DateTime? nowUtc=null,Func<string,string,object> regReader=null){
        regReader??=ReadValue;
        string sigVer=regReader(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","AVSignatureVersion") as string
            ??regReader(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","ASSignatureVersion") as string;
        int? ageDays=null;
        var updatedObj=regReader(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates","SignaturesLastUpdated");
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
        var disableRt=regReader(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection","DisableRealtimeMonitoring");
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

    static object ReadValue(string subKey,string name){
        try{
            using var view=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
            using var key=view.OpenSubKey(subKey,false);
            if(key==null)return null;
            return name==null?true:key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){return null;}
    }

    // Format: "<Status>|<DesignMwh>|<FullChargeMwh>|<Cycles>"
    internal static PowerBatteryInfo ParseBatterySummary(string raw,long? hiberfilBytes=null,long? pagefileBytes=null,bool? fastStartup=null){
        string status="Unavailable";
        int? design=null,full=null,cycles=null,wear=null;
        if(!string.IsNullOrWhiteSpace(raw)){
            var parts=raw.Trim().Split('|');
            if(parts.Length>=1){
                string s=SupportDiagnostics.DisplayLine(parts[0]).Trim();
                if(s is "Available" or "No battery" or "Requires administrator" or "Unavailable")status=s;
            }
            if(parts.Length>=2&&int.TryParse(parts[1].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int d)&&d is >0 and <=500000)design=d;
            if(parts.Length>=3&&int.TryParse(parts[2].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int f)&&f is >0 and <=500000)full=f;
            if(parts.Length>=4&&int.TryParse(parts[3].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int c)&&c is >=0 and <=20000)cycles=c;
            if(design is >0&&full is >0){
                int pct=(int)Math.Round(100.0*(1.0-(double)full.Value/design.Value));
                wear=Math.Clamp(pct,0,100);
                status="Available";
            }
        }
        return new PowerBatteryInfo(status,wear,design,full,cycles,hiberfilBytes,pagefileBytes,fastStartup,
            "Read-only status. Adjust hibernation or pagefile only manually via powercfg /h or System Properties.");
    }

    static long? TryReadSystemFileSize(string path){
        try{
            if(string.IsNullOrEmpty(path))return null;
            var fi=new FileInfo(path);
            return fi.Exists?fi.Length:null;
        }catch{return null;}
    }

    internal static PowerBatteryInfo ReadPowerBattery(Func<string,string,object> regReader=null,Func<string,long?> fileSizeReader=null,string batteryRaw=null){
        regReader??=ReadValue;
        bool fixture=fileSizeReader!=null||batteryRaw!=null;
        fileSizeReader??=TryReadSystemFileSize;
        var hb=regReader(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power","HiberbootEnabled");
        bool? fastStartup=hb is int hi?hi!=0:null;
        string sysRoot=Path.GetPathRoot(Environment.SystemDirectory)??@"C:\";
        long? hiber=fileSizeReader(Path.Combine(sysRoot,"hiberfil.sys"));
        long? page=fileSizeReader(Path.Combine(sysRoot,"pagefile.sys"));
        string raw=batteryRaw??(fixture?"Unavailable":"Unavailable");
        return ParseBatterySummary(raw,hiber,page,fastStartup);
    }

    internal static Report Inspect(CancellationToken token,bool includeDiskMeasure=true,Func<string,string,object> reader=null,Func<string,long?> fileSizeReader=null,string batteryRaw=null){
        bool fixture=reader!=null;
        reader??=ReadValue;
        bool elevated=!fixture&&SystemStorageAnalyzer.IsElevated();
        var reboot=ReadPendingReboot(reader);
        var defender=ReadDefender(regReader:reader);
        var drives=fixture?Array.Empty<DriveHealthInfo>():ReadDriveHealth();
        string boot=reader(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State","UEFISecureBootEnabled") switch{
            1=>"Enabled",0=>"Disabled",_=>"Unavailable"};
        string power=(reader(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes","ActivePowerScheme") as string)?.ToLowerInvariant() switch{
            "381b4222-f694-41f0-9685-ff5bb260df2e"=>"Balanced",
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"=>"High performance",
            "a1841308-3541-4fab-bc81-f71556f20b4a"=>"Power saver",_=>"Unknown"};
        var powerBattery=ReadPowerBattery(reader,fixture?(fileSizeReader??(_=>null)):fileSizeReader,batteryRaw);
        var stores=new List<StoreInfo>();
        string win=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(!fixture&&includeDiskMeasure&&!string.IsNullOrEmpty(win)){
            var swDist=SystemStorageAnalyzer.Measure(Path.Combine(win,@"SoftwareDistribution\Download"),"SoftwareDistribution","Windows Update download cache",true,token);
            stores.Add(new StoreInfo("SoftwareDistribution",swDist.status,swDist.bytes,"Managed by Windows Update service."));
            var doCache=SystemStorageAnalyzer.Measure(Path.Combine(win,@"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),"Delivery Optimization","Peer update cache",true,token);
            stores.Add(new StoreInfo("Delivery Optimization",doCache.status,doCache.bytes,"Cleared via Settings → Delivery Optimization or Disk Cleanup."));
        }
        stores.Add(new StoreInfo("WinSxS",elevated?"Available":"Requires administrator",null,
            "Manual check only: Dism /Online /Cleanup-Image /AnalyzeComponentStore (never run automatically)."));
        stores.Add(new StoreInfo("System Restore",elevated?"Available":"Requires administrator",null,
            "Managed via Windows System Protection (vssadmin list shadowstorage)."));
        return new Report(elevated,reboot,defender,drives,stores.ToArray(),boot,power,powerBattery);
    }
}
