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
){
    internal SpaceSample[] History {get;init;}=[];
}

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
        var windowStart=today.AddDays(-29);
        var ordered=(samples??[])
            .Where(s=>s!=null&&s.Date.Date>=windowStart&&s.Date.Date<=today&&s.Free>=0&&(totalBytes<=0||s.Free<=totalBytes))
            .GroupBy(s=>s.Date.Date)
            .Select(g=>g.OrderByDescending(x=>x.Date).First())
            .OrderBy(s=>s.Date.Date)
            .ToArray();
        return Fit(drive,currentFreeBytes,totalBytes,ordered,driverName,today) with {History=ordered};
    }

    static StorageForecastResult Fit(string drive,long currentFreeBytes,long totalBytes,
        IReadOnlyList<SpaceSample> ordered,string driverName,DateTime today){
        if(currentFreeBytes==0)return new("full",drive??"C:\\",ordered.Count,0,0,totalBytes,0,0,null);
        DateTime origin=ordered.Count>0?ordered[0].Date.Date:today;
        int spanDays=ordered.Count>=2?(int)(ordered[^1].Date.Date-origin).TotalDays:0;
        if(ordered.Count<3 || spanDays<2){
            return new("insufficient",drive??"C:\\",ordered.Count,spanDays,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }

        // Outlier-resistant Theil-Sen median slope: immune to single-day download/cache spikes
        // while matching OLS exactly on linear trends.
        int count=ordered.Count;
        var xs=new double[count];
        var ys=new double[count];
        for(int i=0;i<count;i++){
            xs[i]=(ordered[i].Date.Date-origin).TotalDays;
            ys[i]=ordered[i].Free;
        }
        var pairwise=new List<double>(count*(count-1)/2);
        for(int i=0;i<count;i++){
            for(int j=i+1;j<count;j++){
                double dx=xs[j]-xs[i];
                if(dx>0)pairwise.Add((ys[j]-ys[i])/dx);
            }
        }
        if(pairwise.Count==0){
            return new("insufficient",drive??"C:\\",ordered.Count,spanDays,Math.Max(0,currentFreeBytes),Math.Max(0,totalBytes),0,null,null);
        }
        pairwise.Sort();
        int mid=pairwise.Count/2;
        double slopePerDay=(pairwise.Count&1)==1?pairwise[mid]:(pairwise[mid-1]+pairwise[mid])*0.5;

        var intercepts=new double[count];
        for(int i=0;i<count;i++)intercepts[i]=ys[i]-slopePerDay*xs[i];
        Array.Sort(intercepts);
        double intercept=(count&1)==1?intercepts[count/2]:(intercepts[count/2-1]+intercepts[count/2])*0.5;

        double meanY=ys.Average();
        double ssTot=0,ssRes=0;
        for(int i=0;i<count;i++){
            double dy=ys[i]-meanY;
            ssTot+=dy*dy;
            double err=ys[i]-(intercept+slopePerDay*xs[i]);
            ssRes+=err*err;
        }
        double fit=ssTot==0?1.0:Math.Clamp(1.0-(ssRes/ssTot),0.0,1.0);
        string confidence=count>=21&&fit>=0.8?"high":count>=7&&fit>=0.5?"medium":"low";
        long bytesPerWeek=(long)Math.Round(slopePerDay*7.0);
        long latestFree=currentFreeBytes>=0?currentFreeBytes:ordered[^1].Free;

        if(slopePerDay>=-MinDeclineBytesPerDay){
            return new("stable",drive??"C:\\",ordered.Count,spanDays,latestFree,Math.Max(0,totalBytes),bytesPerWeek,null,null,confidence);
        }

        // Require at least 4 samples spanning at least 4 days before warning about a declining trend.
        if(ordered.Count<4 || spanDays<4){
            return new("insufficient",drive??"C:\\",ordered.Count,spanDays,latestFree,Math.Max(0,totalBytes),0,null,null,"low");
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
                       DateTime.TryParse(cap.GetString(),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var parsed))
                        captured=parsed.Kind==DateTimeKind.Unspecified?DateTime.SpecifyKind(parsed,DateTimeKind.Utc):parsed.ToUniversalTime();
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
