using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CleanupStudio;

internal static class PlatformHealth {
    internal sealed record Driver(string kind,string publisher,string date);
    internal sealed record Counts(int shutdowns,int bugchecks,int critical);
    internal sealed record Report(string tpm,string bitLocker,string driversStatus,Driver[] drivers,string eventsStatus,Counts events);
    // Fixed script only. No user arguments, log messages, device IDs or recovery keys.
    internal const string Query="""
        [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        function Failure($err) {
          if ($err.CategoryInfo.Category -eq 'PermissionDenied' -or $err.Exception -is [UnauthorizedAccessException]) {return 'Requires administrator'}
          return 'Unavailable'
        }
        $r=@{tpm='Unavailable';bitLocker='Unavailable';driversStatus='Unavailable';drivers=@();eventsStatus='Unavailable';events=$null}
        if (!$eventsOnly) {
        try {
          $t=Get-CimInstance -Namespace root\cimv2\Security\MicrosoftTpm -ClassName Win32_Tpm -Property IsEnabled_InitialValue
          if ($null -ne $t.IsEnabled_InitialValue) {$r.tpm=if ($t.IsEnabled_InitialValue) {'Enabled'} else {'Disabled'}}
        } catch {$r.tpm=Failure $_}
        try {
          $b=Get-CimInstance -Namespace root\cimv2\Security\MicrosoftVolumeEncryption -ClassName Win32_EncryptableVolume -Property DriveLetter,ProtectionStatus | Where-Object DriveLetter -eq $env:SystemDrive
          if ($null -ne $b.ProtectionStatus) {$r.bitLocker=switch ($b.ProtectionStatus) {0 {'Disabled'} 1 {'Enabled'} default {'Unavailable'}}}
        } catch {$r.bitLocker=Failure $_}
        try {
          $r.drivers=@(Get-CimInstance -ClassName Win32_PnPSignedDriver -Property DeviceClass,DriverProviderName,DriverDate |
            Where-Object {$_.DeviceClass -in 'DISPLAY','NET','SCSIADAPTER','HDC','SYSTEM' -and $_.DriverDate -and $_.DriverProviderName} |
            Sort-Object DeviceClass,DriverProviderName,DriverDate -Unique | Select-Object -First 64 |
            ForEach-Object {@{kind=$_.DeviceClass.ToUpperInvariant();publisher=$_.DriverProviderName;date=$_.DriverDate.ToString('yyyy-MM-dd')}})
          $r.driversStatus='Available'
        } catch {$r.driversStatus=Failure $_}
        }
        try {
          $filter='*[System[TimeCreated[timediff(@SystemTime) <= 2592000000] and (Level=1 or EventID=6008 or EventID=1001)]]'
          $log=[System.Diagnostics.Eventing.Reader.EventLogReader]::new('System',[System.Diagnostics.Eventing.Reader.PathType]::LogName,$filter)
          try {
            $c=@{shutdowns=0;bugchecks=0;critical=0}
            for ($i=0; $i -le 5000; $i++) {
              $ev=$log.ReadEvent()
              if ($null -eq $ev) {$r.events=$c;$r.eventsStatus='Available';break}
              try {
                if ($ev.Id -eq 6008 -and $ev.ProviderName -eq 'EventLog') {$c.shutdowns++}
                if ($ev.Id -eq 1001 -and $ev.ProviderName -eq 'Microsoft-Windows-WER-SystemErrorReporting') {$c.bugchecks++}
                if ($ev.Level -eq 1) {$c.critical++}
              } finally {$ev.Dispose()}
            }
          } finally {$log.Dispose()}
        } catch {$r.eventsStatus=Failure $_}
        ConvertTo-Json -InputObject $r -Depth 4 -Compress
        """;

    internal static Report Read(CancellationToken token,bool eventsOnly=false){
        var psi=WinGet.StartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoLogo","-NoProfile","-NonInteractive","-Command",eventsOnly?string.Concat("$eventsOnly=$true;",Query):Query]);
        var output=WinGet.Capture(psi,TimeSpan.FromSeconds(35),token);
        token.ThrowIfCancellationRequested();
        return Parse(output);
    }
    static readonly JsonSerializerOptions Options=new(){RespectRequiredConstructorParameters=true,AllowDuplicateProperties=false,MaxDepth=5};
    internal static Report Parse(WinGetOutput output){
        if(output.TimedOut||output.Truncated||output.ExitCode!=0||output.Output is not {Length:>0 and <=65536})throw new InvalidDataException();
        var report=JsonSerializer.Deserialize<Report>(output.Output,Options)??throw new InvalidDataException();
        static bool Valid(string s)=>s is "Unavailable" or "Requires administrator";
        if(!Valid(report.tpm)&&report.tpm is not ("Enabled" or "Disabled")||
           !Valid(report.bitLocker)&&report.bitLocker is not ("Enabled" or "Disabled")||
           !Valid(report.eventsStatus)&&report.eventsStatus!="Available"||
           !Valid(report.driversStatus)&&report.driversStatus!="Available"||
           (report.events!=null)!=(report.eventsStatus=="Available")||
           report.events is {} c&&(c.shutdowns is <0 or >5000||c.bugchecks is <0 or >5000||c.critical is <0 or >5000)||
           report.drivers is not {Length:<=64}||report.drivers.Any(d=>d==null||
               d.kind is not ("DISPLAY" or "NET" or "SCSIADAPTER" or "HDC" or "SYSTEM")||
               d.publisher is not {Length:>0 and <=160}||SupportDiagnostics.DisplayLine(d.publisher)!=d.publisher||
               !DateOnly.TryParseExact(d.date,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.None,out _)))throw new InvalidDataException();
        return report;
    }
}
