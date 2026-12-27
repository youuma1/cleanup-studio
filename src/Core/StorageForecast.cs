using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal sealed record StorageForecastResult(
    string Status,
    string Drive,
    int SampleCount,
    int SpanDays,
    long CurrentFreeBytes,
    long TotalBytes,
    long BytesPerWeek,
    int? DaysUntilFull,
    string DriverName,
    string Confidence="low"
);

internal static class StorageForecast {
    const long MinDeclineBytesPerDay=1024L*1024L; // 1 MiB/day threshold for declining trend
    const int MaxForecastDays=3650; // 10 years cap; beyond that treat as stable

    internal static StorageForecastResult Compute(
        string drive,
        long currentFreeBytes,
        long totalBytes,
        IEnumerable<SpaceSample> samples,
        string driverName=null,
        DateTime? todayOverride=null){
        var today=(todayOverride??DateTime.Today).Date;
        var windowStart=today.AddDays(-30);
        var ordered=(samples??[])
            .Where(s=>s!=null&&s.Date.Date>=windowStart&&s.Date.Date<=today&&s.Free>=0)
            .GroupBy(s=>s.Date.Date)
            .Select(g=>g.OrderByDescending(x=>x.Date).First())
            .OrderBy(s=>s.Date.Date)
            .ToList();

        if(currentFreeBytes==0)return new("full",drive??"C:\\",ordered.Count,0,0,totalBytes,0,0,null);
        if(ordered.Count<2){
            // With fewer than two measurements there is no honest trend to report.
            return new("insufficient",drive??"C:\\",ordered.Count,0,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }
        if(ordered.Count<3){
            return new("insufficient",drive??"C:\\",ordered.Count,0,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }

        DateTime origin=ordered[0].Date.Date;
        int spanDays=(int)(ordered[^1].Date.Date-origin).TotalDays;
        if(spanDays<2){
            return new("insufficient",drive??"C:\\",ordered.Count,spanDays,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }

        // Ordinary Least Squares linear regression: free(t) = a + slope * t (bytes/day)
        double n=ordered.Count;
        double sumX=0,sumY=0,sumXX=0,sumXY=0;
        foreach(var s in ordered){
            double x=(s.Date.Date-origin).TotalDays;
            double y=s.Free;
            sumX+=x;
            sumY+=y;
            sumXX+=x*x;
            sumXY+=x*y;
        }

        double denom=n*sumXX-sumX*sumX;
        if(denom<=0){
            return new("insufficient",drive??"C:\\",ordered.Count,spanDays,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }

        double slopePerDay=(n*sumXY-sumX*sumY)/denom;
        double variation=ordered.Sum(s=>Math.Pow(s.Free-sumY/n,2));
        double fit=variation==0?1:slopePerDay*slopePerDay*denom/(n*variation);
        string confidence=n>=21&&fit>=0.8?"high":n>=7&&fit>=0.5?"medium":"low";
        long bytesPerWeek=(long)Math.Round(slopePerDay*7.0);
        long latestFree=currentFreeBytes>=0?currentFreeBytes:ordered[^1].Free;

        if(slopePerDay>=-MinDeclineBytesPerDay){
            return new("stable",drive??"C:\\",ordered.Count,spanDays,latestFree,Math.Max(0,totalBytes),bytesPerWeek,null,null,confidence);
        }

        double rawDays=latestFree/(-slopePerDay);
        if(double.IsNaN(rawDays)||double.IsInfinity(rawDays)||rawDays>MaxForecastDays){
            return new("stable",drive??"C:\\",ordered.Count,spanDays,latestFree,Math.Max(0,totalBytes),bytesPerWeek,null,null,confidence);
        }

        int days=Math.Max(1,(int)Math.Floor(rawDays));
        return new("declining",drive??"C:\\",ordered.Count,spanDays,latestFree,Math.Max(0,totalBytes),bytesPerWeek,days,driverName,confidence);
    }

    internal static string FindTopDriver(string local,string driveRoot,bool privacy){
        if(privacy||string.IsNullOrWhiteSpace(local)||string.IsNullOrWhiteSpace(driveRoot))return null;
        try{
            string snapDir=Path.Combine(AppSettings.AppDataDirectory(local),"disk-snapshots");
            if(!Directory.Exists(snapDir)||!FileGuard.SafeDirectory(snapDir))return null;
            FileGuard.ValidateSettingsDirectory(snapDir);
            string drivePrefix=driveRoot.TrimEnd('\\')+"\\";
            string bestFolder=null;
            long bestBytes=0;
            DateTime latestSnap=DateTime.MinValue;

            foreach(var file in Directory.GetFiles(snapDir,"snap-*.json")){
                try{
                    using var verified=FileGuard.OpenRegularRead(file);
                    FileGuard.ValidateSettingsFile(verified);
                    if(verified.Stream.Length<=0||verified.Stream.Length>2*1024*1024)continue;
                    using var doc=JsonDocument.Parse(verified.Stream);
                    var root=doc.RootElement;
                    if(!root.TryGetProperty("RootPath",out var rp)||rp.ValueKind!=JsonValueKind.String)continue;
                    string rootPath=rp.GetString()??"";
                    if(!string.Equals(rootPath.TrimEnd('\\')+"\\",drivePrefix,StringComparison.OrdinalIgnoreCase))continue;

                    DateTime captured=DateTime.MinValue;
                    if(root.TryGetProperty("CapturedAtUtc",out var cap)&&cap.ValueKind==JsonValueKind.String&&
                       !DateTime.TryParse(cap.GetString(),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out captured))
                        captured=DateTime.MinValue;
                    if(captured<latestSnap)continue;

                    if(!root.TryGetProperty("Folders",out var folders)||folders.ValueKind!=JsonValueKind.Array)continue;
                    string candidate=null;
                    long candidateBytes=0;
                    foreach(var f in folders.EnumerateArray()){
                        if(!f.TryGetProperty("Path",out var fp)||fp.ValueKind!=JsonValueKind.String)continue;
                        if(!f.TryGetProperty("Bytes",out var fb)||!fb.TryGetInt64(out var b))continue;
                        if(!f.TryGetProperty("PreviousBytes",out var prev)||prev.ValueKind!=JsonValueKind.Number||
                           !prev.TryGetInt64(out long baseline)||baseline<0||b<=baseline)continue;
                        b-=baseline;
                        string folderPath=fp.GetString()??"";
                        if(string.Equals(folderPath.TrimEnd('\\'),rootPath.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))continue;
                        if(b>candidateBytes){
                            candidateBytes=b;
                            candidate=Path.GetFileName(folderPath.TrimEnd('\\'));
                            if(string.IsNullOrEmpty(candidate))candidate=folderPath;
                        }
                    }
                    latestSnap=captured;
                    bestFolder=candidate;
                    bestBytes=candidateBytes;
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception){
                    System.Diagnostics.Debug.WriteLine("StorageForecast.Snapshot: "+ex.GetType().Name);
                }
            }
            return bestBytes>0?bestFolder:null;
        }catch{return null;}
    }

    internal static StorageForecastResult ComputeForSystemDrive(string local,bool privacy){
        var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        var history=DiagnosticsService.ReadSpaceSnapshots(local,drive.Name,drive.TotalSize,DateTime.Today);
        string driver=FindTopDriver(local,drive.Name,privacy);
        return Compute(drive.Name,drive.AvailableFreeSpace,drive.TotalSize,history.Samples,driver);
    }
}
