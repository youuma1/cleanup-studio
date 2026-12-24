using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal sealed record StorageChangeEntry(
    string Path,
    string Name,
    long CurrentBytes,
    long PreviousBytes,
    long DeltaBytes,
    string Kind
);

internal sealed record StorageChangeReport(
    string Status,
    string Mode,
    string[] AvailableModes,
    string RootPath,
    DateTime? LatestUtc,
    DateTime? BaselineUtc,
    long LatestTotalBytes,
    long BaselineTotalBytes,
    long LogicalDeltaBytes,
    long? VolumeFreeDeltaBytes,
    long QuarantineBytes,
    long QuarantineCount,
    long OtherDeltaBytes,
    StorageChangeEntry[] Grown,
    StorageChangeEntry[] NewFolders,
    StorageChangeEntry[] RemovedFolders
);

internal static class StorageChanges {
    const int MaxHistoryBytes=6*1024*1024;
    const int MaxSnapshotBytes=2*1024*1024;
    const int MaxEntriesPerGroup=25;

    internal static bool IsAncestor(string ancestor,string candidate){
        if(string.IsNullOrEmpty(ancestor)||string.IsNullOrEmpty(candidate))return false;
        string prefix=ancestor.TrimEnd('\\')+"\\";
        return candidate.Length>prefix.Length&&candidate.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
    }

    static int PathDepth(string path){
        if(string.IsNullOrEmpty(path))return 0;
        int depth=0;
        for(int i=0;i<path.Length;i++)if(path[i]=='\\')depth++;
        return depth;
    }

    static string DisplayName(string path){
        string trimmed=(path??"").TrimEnd('\\');
        string name=Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name)?path??"":name;
    }

    static DateTime? ParseUtc(string raw){
        if(string.IsNullOrWhiteSpace(raw))return null;
        return DateTime.TryParse(raw,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var dt)
            ?dt.ToUniversalTime():null;
    }

    internal static StorageChangeReport Compare(
        DiskAnalyzer.DiskSnapshot baseline,
        DiskAnalyzer.DiskSnapshot latest,
        string mode,
        string[] availableModes,
        long quarantineBytes,
        long quarantineCount=0,
        long? volumeFreeDeltaBytes=null){
        if(latest==null)
            return new("none",mode,availableModes??[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        string rootKey=DiskAnalyzer.NormalizeDirKey(latest.RootPath??"");
        DateTime? latestUtc=ParseUtc(latest.CapturedAtUtc);
        if(baseline==null||!string.Equals(DiskAnalyzer.NormalizeDirKey(baseline.RootPath??""),rootKey,StringComparison.OrdinalIgnoreCase))
            return new("single",mode,availableModes??[],rootKey,latestUtc,null,latest.TotalBytes,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);

        DateTime? baselineUtc=ParseUtc(baseline.CapturedAtUtc);
        var prevMap=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in baseline.Folders??[]){
            if(f==null||string.IsNullOrWhiteSpace(f.Path))continue;
            string key=DiskAnalyzer.NormalizeDirKey(f.Path);
            if(string.Equals(key,rootKey,StringComparison.OrdinalIgnoreCase))continue;
            prevMap[key]=f.Bytes;
        }
        var currMap=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in latest.Folders??[]){
            if(f==null||string.IsNullOrWhiteSpace(f.Path))continue;
            string key=DiskAnalyzer.NormalizeDirKey(f.Path);
            if(string.Equals(key,rootKey,StringComparison.OrdinalIgnoreCase))continue;
            currMap[key]=f.Bytes;
        }

        var rawPositive=new List<StorageChangeEntry>();
        foreach(var (path,currBytes) in currMap){
            if(prevMap.TryGetValue(path,out long prevBytes)){
                long delta=currBytes-prevBytes;
                if(delta>0)rawPositive.Add(new(path,DisplayName(path),currBytes,prevBytes,delta,"grown"));
            }else if(currBytes>0){
                rawPositive.Add(new(path,DisplayName(path),currBytes,0,currBytes,"new"));
            }
        }

        var rawRemoved=new List<StorageChangeEntry>();
        foreach(var (path,prevBytes) in prevMap){
            if(!currMap.ContainsKey(path)&&prevBytes>0){
                rawRemoved.Add(new(path,DisplayName(path),0,prevBytes,-prevBytes,"removed"));
            }
        }

        // Deduplicate nested positive growth: never double-count parent and child.
        var nonOverlappingPositive=new List<StorageChangeEntry>();
        foreach(var entry in rawPositive.OrderByDescending(e=>PathDepth(e.Path)).ThenByDescending(e=>e.DeltaBytes)){
            var descendants=nonOverlappingPositive.Where(x=>IsAncestor(entry.Path,x.Path)).ToList();
            if(descendants.Count==0){
                nonOverlappingPositive.Add(entry);
                continue;
            }
            long descSum=descendants.Sum(x=>x.DeltaBytes);
            if(descSum*2<entry.DeltaBytes){
                foreach(var d in descendants)nonOverlappingPositive.Remove(d);
                nonOverlappingPositive.Add(entry);
            }
        }

        // Deduplicate nested removed folders: keep top-most removed ancestor.
        var nonOverlappingRemoved=new List<StorageChangeEntry>();
        foreach(var entry in rawRemoved.OrderBy(e=>PathDepth(e.Path)).ThenBy(e=>e.DeltaBytes)){
            if(!nonOverlappingRemoved.Any(a=>IsAncestor(a.Path,entry.Path)))
                nonOverlappingRemoved.Add(entry);
        }

        var grown=nonOverlappingPositive.Where(e=>e.Kind=="grown").OrderByDescending(e=>e.DeltaBytes).Take(MaxEntriesPerGroup).ToArray();
        var added=nonOverlappingPositive.Where(e=>e.Kind=="new").OrderByDescending(e=>e.DeltaBytes).Take(MaxEntriesPerGroup).ToArray();
        var removed=nonOverlappingRemoved.OrderBy(e=>e.DeltaBytes).Take(MaxEntriesPerGroup).ToArray();

        long logicalDelta=latest.TotalBytes-baseline.TotalBytes;
        long explainedNet=grown.Sum(e=>e.DeltaBytes)+added.Sum(e=>e.DeltaBytes)+removed.Sum(e=>e.DeltaBytes);
        long otherDelta=logicalDelta-explainedNet;

        long? freeDelta=volumeFreeDeltaBytes;
        if(!freeDelta.HasValue&&latest.VolumeFreeBytes.HasValue&&baseline.VolumeFreeBytes.HasValue)
            freeDelta=latest.VolumeFreeBytes.Value-baseline.VolumeFreeBytes.Value;

        return new(
            "ready",
            mode,
            availableModes??["last"],
            rootKey,
            latestUtc,
            baselineUtc,
            latest.TotalBytes,
            baseline.TotalBytes,
            logicalDelta,
            freeDelta,
            quarantineBytes,
            quarantineCount,
            otherDelta,
            grown,
            added,
            removed
        );
    }

    internal static (DiskAnalyzer.DiskSnapshot baseline,string[] available) SelectBaseline(IReadOnlyList<DiskAnalyzer.DiskSnapshot> ordered,string mode){
        if(ordered==null||ordered.Count<2)return (null,[]);
        var latest=ordered[^1];
        DateTime latestUtc=ParseUtc(latest.CapturedAtUtc)??DateTime.UtcNow;

        DiskAnalyzer.DiskSnapshot FindForWindow(int targetDays,double minSpanDays,double maxSpanDays){
            var target=latestUtc.AddDays(-targetDays);
            DiskAnalyzer.DiskSnapshot best=null;
            double bestDist=double.MaxValue;
            for(int i=0;i<ordered.Count-1;i++){
                var dt=ParseUtc(ordered[i].CapturedAtUtc);
                if(!dt.HasValue)continue;
                double span=(latestUtc-dt.Value).TotalDays;
                if(span<minSpanDays||span>maxSpanDays)continue;
                double dist=Math.Abs((dt.Value-target).TotalHours);
                if(dist<bestDist){bestDist=dist;best=ordered[i];}
            }
            return best;
        }

        var modes=new List<string>{"last"};
        // A window is only offered when its baseline is plausibly close to the target
        // interval; a 25-hour history must not be presented as "7 days" and an 8-day
        // history must not be presented as "30 days".
        var b7=FindForWindow(7,3,14);
        var b30=FindForWindow(30,14,60);
        if(b7!=null)modes.Add("7d");
        if(b30!=null)modes.Add("30d");

        DiskAnalyzer.DiskSnapshot chosen=mode switch {
            "7d"=>b7,
            "30d"=>b30,
            _=>ordered[^2]
        };
        return (chosen,modes.ToArray());
    }

    internal static StorageChangeReport LoadSaved(
        string local,
        string mode="last",
        string preferredRoot=null,
        string snapshotDirOverride=null,
        QuarantineStore quarantineOverride=null,bool skipTemporary=false){
        mode=mode is "7d" or "30d"?mode:"last";
        long quarantineBytes=0,quarantineCount=0;
        try{
            var liveEntries=(quarantineOverride??QuarantineStore.Default()).ListEntries(out _,presentOnly:true);
            quarantineCount=liveEntries.Length;
            quarantineBytes=liveEntries.Sum(e=>e.SizeBytes);
        }catch{}

        string dir=snapshotDirOverride??Path.Combine(AppSettings.AppDataDirectory(local),"disk-snapshots");
        if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir)||!FileGuard.SafeDirectory(dir))
            return new("none",mode,[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        try{FileGuard.ValidateSettingsDirectory(dir);}
        catch{return new("none",mode,[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);}

        var seriesByRoot=new Dictionary<string,List<DiskAnalyzer.DiskSnapshot>>(StringComparer.OrdinalIgnoreCase);

        void AddSnap(DiskAnalyzer.DiskSnapshot snap){
            if(snap==null||string.IsNullOrWhiteSpace(snap.RootPath)||snap.Folders==null)return;
            string key=DiskAnalyzer.NormalizeDirKey(snap.RootPath);
            if(skipTemporary&&ProtectedPaths.IsUnderRoot(key,Path.GetTempPath()))return;
            if(!seriesByRoot.TryGetValue(key,out var list))seriesByRoot[key]=list=[];
            list.Add(snap);
        }

        foreach(var file in Directory.GetFiles(dir,"hist-*.json")){
            try{
                using var read=FileGuard.OpenRegularRead(file);
                FileGuard.ValidateSettingsFile(read);
                if(read.Stream.Length<=0||read.Stream.Length>MaxHistoryBytes)continue;
                var items=JsonSerializer.Deserialize<DiskAnalyzer.DiskSnapshot[]>(read.Stream);
                if(items!=null)foreach(var s in items)AddSnap(s);
            }catch{}
        }

        foreach(var file in Directory.GetFiles(dir,"snap-*.json")){
            try{
                using var read=FileGuard.OpenRegularRead(file);
                FileGuard.ValidateSettingsFile(read);
                if(read.Stream.Length<=0||read.Stream.Length>MaxSnapshotBytes)continue;
                var snap=JsonSerializer.Deserialize<DiskAnalyzer.DiskSnapshot>(read.Stream);
                if(snap==null||string.IsNullOrWhiteSpace(snap.RootPath))continue;
                string key=DiskAnalyzer.NormalizeDirKey(snap.RootPath);
                if(!seriesByRoot.ContainsKey(key))AddSnap(snap);
            }catch{}
        }

        if(seriesByRoot.Count==0)
            return new("none",mode,[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);

        List<DiskAnalyzer.DiskSnapshot> chosenSeries=null;
        if(!string.IsNullOrWhiteSpace(preferredRoot)){
            string prefKey=DiskAnalyzer.NormalizeDirKey(preferredRoot);
            seriesByRoot.TryGetValue(prefKey,out chosenSeries);
        }
        if(chosenSeries==null){
            chosenSeries=seriesByRoot.Values
                .OrderByDescending(list=>list.Select(s=>ParseUtc(s.CapturedAtUtc)??DateTime.MinValue).Max())
                .First();
        }

        var ordered=chosenSeries
            .OrderBy(s=>ParseUtc(s.CapturedAtUtc)??DateTime.MinValue)
            .ToList();

        var newest=ordered[^1];
        var sourcePath=newest.RootPath;
        if(Path.IsPathFullyQualified(sourcePath)&&!sourcePath.StartsWith(@"\")){
            bool missing=false;
            try{missing=!File.GetAttributes(sourcePath).HasFlag(FileAttributes.Directory);}
            catch(IOException e) when(e is DirectoryNotFoundException or FileNotFoundException){missing=true;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){}
            if(missing)return new("missing",mode,[],DiskAnalyzer.NormalizeDirKey(sourcePath),ParseUtc(newest.CapturedAtUtc),null,newest.TotalBytes,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        }
        if(ordered.Count<2){
            var only=ordered[0];
            return new("single",mode,[],DiskAnalyzer.NormalizeDirKey(only.RootPath),ParseUtc(only.CapturedAtUtc),null,only.TotalBytes,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        }

        var (baseline,available)=SelectBaseline(ordered,mode);
        if(baseline==null){
            var latestOnly=ordered[^1];
            return new("insufficientWindow",mode,available,DiskAnalyzer.NormalizeDirKey(latestOnly.RootPath),ParseUtc(latestOnly.CapturedAtUtc),null,latestOnly.TotalBytes,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        }

        var latest=ordered[^1];
        long? freeDelta=null;
        if(latest.VolumeFreeBytes.HasValue&&baseline.VolumeFreeBytes.HasValue){
            freeDelta=latest.VolumeFreeBytes.Value-baseline.VolumeFreeBytes.Value;
        }else if(!string.IsNullOrWhiteSpace(local)){
            try{
                string vol=Path.GetPathRoot(latest.RootPath);
                if(!string.IsNullOrEmpty(vol)){
                    var di=new DriveInfo(vol);
                    if(di.IsReady){
                        var history=DiagnosticsService.ReadSpaceSnapshots(local,di.Name,di.TotalSize,DateTime.Today);
                        DateTime? bDate=ParseUtc(baseline.CapturedAtUtc)?.ToLocalTime().Date;
                        DateTime? lDate=ParseUtc(latest.CapturedAtUtc)?.ToLocalTime().Date;
                        if(bDate.HasValue&&lDate.HasValue){
                            var bSample=history.Samples.FirstOrDefault(s=>s.Date.Date==bDate.Value);
                            var lSample=history.Samples.FirstOrDefault(s=>s.Date.Date==lDate.Value);
                            if(bSample!=null&&lSample!=null)freeDelta=lSample.Free-bSample.Free;
                        }
                    }
                }
            }catch{}
        }

        return Compare(baseline,latest,mode,available,quarantineBytes,quarantineCount,freeDelta);
    }
}
