using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal sealed record StorageChangeEntry(string Path,string Name,long CurrentBytes,long PreviousBytes,long DeltaBytes,string Kind);

internal sealed record StorageChangeReport(string Status,string Mode,string[] AvailableModes,string RootPath,DateTime? LatestUtc,DateTime? BaselineUtc,long LatestTotalBytes,long BaselineTotalBytes,long LogicalDeltaBytes,long? VolumeFreeDeltaBytes,long QuarantineBytes,long? QuarantineCount,long OtherDeltaBytes,StorageChangeEntry[] Grown,StorageChangeEntry[] NewFolders,StorageChangeEntry[] RemovedFolders,StorageChangeEntry[] Shrunk=null);

internal sealed class FolderGrowthTrend(string path,string name,long deltaBytes,long bytesPerWeek,double spanDays,bool shortSpan){
    [System.Text.Json.Serialization.JsonPropertyName("path")] public string Path=>path;
    [System.Text.Json.Serialization.JsonPropertyName("name")] public string Name=>name;
    [System.Text.Json.Serialization.JsonPropertyName("deltaBytes")] public long DeltaBytes=>deltaBytes;
    [System.Text.Json.Serialization.JsonPropertyName("bytesPerWeek")] public long BytesPerWeek=>bytesPerWeek;
    [System.Text.Json.Serialization.JsonPropertyName("spanDays")] public double SpanDays=>spanDays;
    [System.Text.Json.Serialization.JsonPropertyName("shortSpan")] public bool ShortSpan=>shortSpan;
}

internal static class StorageChanges {
    internal static FolderGrowthTrend[] ComputeGrowthTrends(StorageChangeReport report,int limit=10){
        if(report==null||report.Grown==null||report.Grown.Length==0||!report.LatestUtc.HasValue||!report.BaselineUtc.HasValue)
            return [];
        double spanDays=Math.Max(0.0,(report.LatestUtc.Value-report.BaselineUtc.Value).TotalDays);
        bool shortSpan=spanDays<3.0;
        double effectiveDays=Math.Max(0.25,spanDays);
        var list=new List<FolderGrowthTrend>();
        foreach(var g in report.Grown.OrderByDescending(x=>x.DeltaBytes)){
            if(g.DeltaBytes<=0)continue;
            long perWeek=(long)Math.Min(long.MaxValue,Math.Round(g.DeltaBytes*(7.0/effectiveDays)));
            list.Add(new FolderGrowthTrend(g.Path,g.Name,g.DeltaBytes,perWeek,Math.Round(spanDays,2),shortSpan));
            if(list.Count>=Math.Max(1,limit))break;
        }
        return list.ToArray();
    }
    const int MaxHistoryBytes=6*1024*1024;
    const int MaxSnapshotBytes=2*1024*1024;
    const int MaxEntriesPerGroup=25;

    readonly record struct RawChange(string Path,long Cur,long Prev,long Delta);

    static int FindParent(Dictionary<string,int>.AlternateLookup<ReadOnlySpan<char>> index,string path){
        ReadOnlySpan<char> prefix=path.AsSpan().TrimEnd('\\');
        while(true){
            int separator=prefix.LastIndexOf('\\');
            if(separator<=0)return -1;
            // Keep the separator of a drive root in its normalized key.
            int length=separator==2&&prefix[1]==':'?3:separator;
            if(index.TryGetValue(prefix[..length],out int parent))return parent;
            prefix=prefix[..separator];
        }
    }

    static bool HasParent(HashSet<string>.AlternateLookup<ReadOnlySpan<char>> set,string path){
        ReadOnlySpan<char> prefix=path.AsSpan().TrimEnd('\\');
        while(true){
            int separator=prefix.LastIndexOf('\\');
            if(separator<=0)return false;
            int length=separator==2&&prefix[1]==':'?3:separator;
            if(set.Contains(prefix[..length]))return true;
            prefix=prefix[..separator];
        }
    }

    static StorageChangeEntry[] TopCollapsed(List<RawChange> changes,string kind){
        if(changes.Count==0)return [];
        var ordered=new (RawChange Item,int Depth)[changes.Count];
        for(int i=0;i<changes.Count;i++){
            var item=changes[i];
            ordered[i]=(item,PathDepth(item.Path));
        }
        Array.Sort(ordered,(a,b)=>{
            int cmp=b.Depth.CompareTo(a.Depth);
            return cmp!=0?cmp:b.Item.Delta.CompareTo(a.Item.Delta);
        });
        var index=new Dictionary<string,int>(ordered.Length,StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<ordered.Length;i++)index.Add(ordered[i].Item.Path,i);
        var lookup=index.GetAlternateLookup<ReadOnlySpan<char>>();
        var parents=new int[ordered.Length];
        var descendantBytes=new long[ordered.Length];
        var keep=new bool[ordered.Length];
        for(int i=0;i<ordered.Length;i++){
            int parent=parents[i]=FindParent(lookup,ordered[i].Item.Path);
            long delta=ordered[i].Item.Delta;
            // A parent replaces its descendants only when they explain less than half its growth.
            keep[i]=descendantBytes[i]<=(delta-1)/2;
            if(parent>=0)descendantBytes[parent]+=keep[i]?delta:descendantBytes[i];
        }
        var covered=new bool[ordered.Length];
        var top=new PriorityQueue<RawChange,long>(MaxEntriesPerGroup+1);
        for(int i=ordered.Length-1;i>=0;i--){
            int parent=parents[i];
            covered[i]=parent>=0&&(keep[parent]||covered[parent]);
            if(keep[i]&&!covered[i]){
                var item=ordered[i].Item;
                if(top.Count<MaxEntriesPerGroup)top.Enqueue(item,item.Delta);
                else top.EnqueueDequeue(item,item.Delta);
            }
        }
        var result=new StorageChangeEntry[top.Count];
        for(int i=result.Length-1;i>=0;i--){
            var c=top.Dequeue();
            result[i]=new(c.Path,DisplayName(c.Path),c.Cur,c.Prev,c.Delta,kind);
        }
        return result;
    }

    static StorageChangeEntry[] TopRemoved(List<RawChange> rawRemoved){
        if(rawRemoved.Count==0)return [];
        var removedSet=new HashSet<string>(rawRemoved.Count,StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<rawRemoved.Count;i++)removedSet.Add(rawRemoved[i].Path);
        var lookup=removedSet.GetAlternateLookup<ReadOnlySpan<char>>();
        // Most negative delta ranks first; evict the least negative (largest) delta.
        var maxDelta=Comparer<long>.Create((a,b)=>b.CompareTo(a));
        var top=new PriorityQueue<RawChange,long>(MaxEntriesPerGroup+1,maxDelta);
        for(int i=0;i<rawRemoved.Count;i++){
            var item=rawRemoved[i];
            if(HasParent(lookup,item.Path))continue;
            if(top.Count<MaxEntriesPerGroup)top.Enqueue(item,item.Delta);
            else top.EnqueueDequeue(item,item.Delta);
        }
        var result=new StorageChangeEntry[top.Count];
        for(int i=result.Length-1;i>=0;i--){
            var c=top.Dequeue();
            result[i]=new(c.Path,DisplayName(c.Path),c.Cur,c.Prev,c.Delta,"removed");
        }
        return result;
    }

    static int PathDepth(string path){
        if(string.IsNullOrEmpty(path))return 0;
        int depth=0;
        for(int i=0;i<path.Length;i++)if(path[i]=='\\')depth++;
        return path.EndsWith('\\')?depth-1:depth;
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
        long? quarantineCount=0,
        long? volumeFreeDeltaBytes=null){
        if(latest==null)
            return new("none",mode,availableModes??[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[],[]);
        string rootKey=DiskAnalyzer.NormalizeDirKey(latest.RootPath??"");
        DateTime? latestUtc=ParseUtc(latest.CapturedAtUtc);
        if(baseline==null||!string.Equals(DiskAnalyzer.NormalizeDirKey(baseline.RootPath??""),rootKey,StringComparison.OrdinalIgnoreCase))
            return new("single",mode,availableModes??[],rootKey,latestUtc,null,latest.TotalBytes,0,0,null,quarantineBytes,quarantineCount,0,[],[],[],[]);

        DateTime? baselineUtc=ParseUtc(baseline.CapturedAtUtc);
        var prevMap=new Dictionary<string,long>(baseline.Folders?.Length??0,StringComparer.OrdinalIgnoreCase);
        foreach(var f in baseline.Folders??[]){
            if(f==null||string.IsNullOrWhiteSpace(f.Path))continue;
            string key=DiskAnalyzer.NormalizeDirKey(f.Path);
            if(string.Equals(key,rootKey,StringComparison.OrdinalIgnoreCase))continue;
            prevMap[key]=f.Bytes;
        }
        var currMap=new Dictionary<string,long>(latest.Folders?.Length??0,StringComparer.OrdinalIgnoreCase);
        foreach(var f in latest.Folders??[]){
            if(f==null||string.IsNullOrWhiteSpace(f.Path))continue;
            string key=DiskAnalyzer.NormalizeDirKey(f.Path);
            if(string.Equals(key,rootKey,StringComparison.OrdinalIgnoreCase))continue;
            currMap[key]=f.Bytes;
        }

        var rawGrowth=new List<RawChange>();
        var rawShrunk=new List<RawChange>();
        var rawAdded=new List<RawChange>();
        foreach(var (path,currBytes) in currMap){
            if(prevMap.TryGetValue(path,out long prevBytes)){
                long delta=currBytes-prevBytes;
                if(delta>0)rawGrowth.Add(new(path,currBytes,prevBytes,delta));
                else if(delta<0)rawShrunk.Add(new(path,currBytes,prevBytes,-delta));
            }else if(currBytes>0){
                rawAdded.Add(new(path,currBytes,0,currBytes));
            }
        }

        var rawRemoved=new List<RawChange>();
        foreach(var (path,prevBytes) in prevMap){
            if(!currMap.ContainsKey(path)&&prevBytes>0){
                rawRemoved.Add(new(path,0,prevBytes,-prevBytes));
            }
        }

        var grown=TopCollapsed(rawGrowth,"grown");
        var shrunk=TopCollapsed(rawShrunk,"shrunk")
            .Select(e=>e with {DeltaBytes=-e.DeltaBytes})
            .ToArray();
        var added=TopCollapsed(rawAdded,"new");
        var removed=TopRemoved(rawRemoved);

        long logicalDelta=latest.TotalBytes-baseline.TotalBytes;
        // Measured growth and shrinkage in folders present in both snapshots explain logical changes;
        // membership-only entries (new/removed due to top-N snapshot cutoff) remain separate observations.
        long explainedNet=grown.Sum(e=>e.DeltaBytes)+shrunk.Sum(e=>e.DeltaBytes);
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
            removed,
            shrunk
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
        long quarantineBytes=0;
        long? quarantineCount=null;
        try{
            (quarantineCount,quarantineBytes)=(quarantineOverride??QuarantineStore.Default()).ReadTotals();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or JsonException or ArgumentException){
            System.Diagnostics.Debug.WriteLine("StorageChanges.Quarantine: "+ex.GetType().Name);
        }

        string dir=snapshotDirOverride??Path.Combine(AppSettings.AppDataDirectory(local),"disk-snapshots");
        if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir)||!FileGuard.SafeDirectory(dir))
            return new("none",mode,[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);
        try{FileGuard.ValidateSettingsDirectory(dir);}
        catch{return new("none",mode,[],"",null,null,0,0,0,null,quarantineBytes,quarantineCount,0,[],[],[]);}

        var seriesByRoot=new Dictionary<string,List<DiskAnalyzer.DiskSnapshot>>(StringComparer.OrdinalIgnoreCase);

        void AddSnap(DiskAnalyzer.DiskSnapshot snap){
            if(!DiskAnalyzer.ValidSnapshot(snap))return;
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
                var items=JsonSerializer.Deserialize<DiskAnalyzer.DiskSnapshot[]>(read.Stream,LegacyJson.Options);
                if(items!=null)foreach(var s in items)AddSnap(s);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or JsonException){
                System.Diagnostics.Debug.WriteLine("StorageChanges.History: "+ex.GetType().Name);
            }
        }

        foreach(var file in Directory.GetFiles(dir,"snap-*.json")){
            try{
                using var read=FileGuard.OpenRegularRead(file);
                FileGuard.ValidateSettingsFile(read);
                if(read.Stream.Length<=0||read.Stream.Length>MaxSnapshotBytes)continue;
                var snap=JsonSerializer.Deserialize<DiskAnalyzer.DiskSnapshot>(read.Stream,LegacyJson.Options);
                if(snap==null||string.IsNullOrWhiteSpace(snap.RootPath))continue;
                string key=DiskAnalyzer.NormalizeDirKey(snap.RootPath);
                if(!seriesByRoot.ContainsKey(key))AddSnap(snap);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or JsonException){
                System.Diagnostics.Debug.WriteLine("StorageChanges.Snapshot: "+ex.GetType().Name);
            }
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
                .OrderByDescending(list=>list.Count>=2?1:0)
                .ThenByDescending(list=>list.Select(s=>ParseUtc(s.CapturedAtUtc)??DateTime.MinValue).Max())
                .First();
        }

        var ordered=chosenSeries
            .OrderBy(s=>ParseUtc(s.CapturedAtUtc)??DateTime.MinValue)
            .ToList();

        var newest=ordered[^1];
        var sourcePath=newest.RootPath;
        if(Path.IsPathFullyQualified(sourcePath)&&!sourcePath.StartsWith('\\')){
            bool missing=false;
            try{missing=!File.GetAttributes(FileGuard.NativePath(sourcePath)).HasFlag(FileAttributes.Directory);}
            catch(IOException e) when(e is DirectoryNotFoundException or FileNotFoundException){missing=true;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
                System.Diagnostics.Debug.WriteLine("StorageChanges.SourceCheck: "+e.GetType().Name);
            }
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
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){
                System.Diagnostics.Debug.WriteLine("StorageChanges.VolumeFree: "+ex.GetType().Name);
            }
        }

        return Compare(baseline,latest,mode,available,quarantineBytes,quarantineCount,freeDelta);
    }
}
