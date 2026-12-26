using CleanupStudio;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class StorageBench {
    const int Count=20_000;

    internal static void Run(){
        string root=Directory.CreateTempSubdirectory("CleanupBench-").FullName;
        try{
            string tree=Directory.CreateDirectory(Path.Combine(root,"tree")).FullName;
            for(int d=0;d<200;d++){
                string dir=Directory.CreateDirectory(Path.Combine(tree,string.Concat(Enumerable.Repeat(@"deep\",d%12)),d.ToString())).FullName;
                for(int i=1;i<=100;i++){
                    using var file=File.Open(Path.Combine(dir,i+".gguf"),FileMode.CreateNew);
                    file.SetLength(d*100+i);
                }
            }
            var store=new QuarantineStore(Path.Combine(root,"store"));
            FileGuard.CreateSettingsDirectory(store.RootDirectory);
            var records=Enumerable.Range(1,Count).Select(i=>new QuarantineEntry{
                Id=i.ToString("D8"),FileCount=1,Kind=QuarantineKind.Downloads,OriginalPath=Path.Combine(root,i+".bin"),
                SizeBytes=i,QuarantinedAtUtc="2026-01-01T00:00:00.0000000Z",GroupId=(i/2).ToString()
            }).ToArray();
            File.WriteAllBytes(store.ManifestPath,JsonSerializer.SerializeToUtf8Bytes(new QuarantineManifest{Version=1,Entries=records}));
            Measure("Walk",()=>FastScanner.Walk(tree,new(),default,false,false,default).Count());
            Measure("Disk",()=>DiskAnalyzer.Analyze(tree,default,null,null,null,0,100,100,1,0,0,0,null,null,false).Totals.Files);
            var options=new AiRadarOptions{CustomFolders=[tree],IncludeDefaultCaches=false,MinModelBytes=1,ActiveProcessProvider=()=>[]};
            Measure("AI",()=>AiRadar.Scan(options,default).Items.Count);
            Measure("Manifest",()=>store.ListEntries(out _).Length);
            Measure("Groups",()=>records.GroupBy(QuarantineStore.GroupKey).Sum(g=>QuarantineStore.Summarize(g.ToArray()).Count));
        }finally{Directory.Delete(root,true);}
    }

    internal static void CompareChanges(){
        const string root=@"C:\CleanupBench";
        var before=new DiskAnalyzer.DiskSnapshot{RootPath=root,TotalBytes=Count};
        var after=new DiskAnalyzer.DiskSnapshot{RootPath=root,TotalBytes=Count};
        before.Folders=Enumerable.Range(0,Count).Select(i=>new DiskAnalyzer.SnapshotFolderEntry{
            Path=$@"{root}\old\branch-{i/10}\leaf-{i}",Bytes=1
        }).ToArray();
        after.Folders=Enumerable.Range(0,Count).Select(i=>new DiskAnalyzer.SnapshotFolderEntry{
            Path=$@"{root}\new\branch-{i/10}\leaf-{i}",Bytes=1
        }).ToArray();
        Measure("Snapshot changes",()=>{
            var result=StorageChanges.Compare(before,after,"last",["last"],0);
            if(result.NewFolders.Length!=25||result.RemovedFolders.Length!=25||result.OtherDeltaBytes!=0)
                throw new InvalidDataException("Unexpected comparison result");
            return Count;
        });
    }

    internal static void Workshop(){
        const int games=1000;
        var root=Directory.CreateTempSubdirectory("CleanupWorkshop-");
        try{
            string apps=Path.Combine(root.FullName,"steamapps");
            for(int i=1;i<=games;i++){
                string id=i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Directory.CreateDirectory(Path.Combine(apps,"common",id));
                string mods=Directory.CreateDirectory(Path.Combine(apps,"workshop","content",id)).FullName;
                File.WriteAllBytes(Path.Combine(mods,"mod.bin"),[1]);
                File.WriteAllText(Path.Combine(apps,"appmanifest_"+id+".acf"),
                    $"\"AppState\" {{ \"appid\" \"{id}\" \"name\" \"Game {id}\" \"installdir\" \"{id}\" }}");
            }
            var library=new GameLibrary();
            library.Steam(root.FullName);
            if(library.Games.Sum(x=>x.workshop)!=games)throw new InvalidDataException("Invalid workshop fixture");
            Measure("Workshop",()=>{
                library.Detect();
                if(library.Findings.Count!=0||library.skipped!=0)throw new InvalidDataException("Unexpected findings");
                return library.Games.Count;
            },games);
        }finally{root.Delete(true);}
    }

    static void Measure(string name,Func<long> run,int expected=Count){
        using var process=Process.GetCurrentProcess();
        if(run()!=expected)throw new InvalidDataException(name);
        GC.Collect();GC.WaitForPendingFinalizers();
        int handles=process.HandleCount,collections=GC.CollectionCount(0);
        double[] times=new double[5];
        long[] bytes=new long[5];
        for(int i=0;i<times.Length;i++){
            long start=GC.GetTotalAllocatedBytes(true),ticks=Stopwatch.GetTimestamp();
            if(run()!=expected)throw new InvalidDataException(name);
            times[i]=Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
            bytes[i]=GC.GetTotalAllocatedBytes(true)-start;
        }
        Array.Sort(times);Array.Sort(bytes);
        process.Refresh();
        Console.WriteLine($"{name} n={expected} median_ms={times[2]:F2} alloc={bytes[2]} gen0={GC.CollectionCount(0)-collections} handles={handles}->{process.HandleCount} process_peak={process.PeakWorkingSet64}");
    }
}
