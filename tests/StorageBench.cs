using CleanupStudio;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class StorageBench {
    const int Count=20_000;

    // Bound the fixture path length by controlling the prefix. Otherwise path strings
    // are allocated per file and the location of TEMP changes the measured baseline.
    static DirectoryInfo Fixture(string prefix){
        const int standardLength=78;
        int pad=standardLength-Path.GetTempPath().Length-prefix.Length-12;
        return Directory.CreateTempSubdirectory(prefix+new string('x',Math.Max(0,pad)));
    }

    internal static void DiskEndurance(){
        var root=Directory.CreateTempSubdirectory("CleanupDisk-");
        try{
            for(int d=0;d<100;d++){
                string dir=root.CreateSubdirectory(d.ToString()).FullName;
                for(int i=0;i<1000;i++)File.Create(Path.Combine(dir,i+".log")).Dispose();
            }
            Measure("Disk100kZeroByteFlat",()=>DiskAnalyzer.Analyze(root.FullName,default,null,null,null,0,100,100,1,0,0,0,null,null,false).Totals.Files,100_000);
        }finally{root.Delete(true);}

        var small=Fixture("CleanupDisk50-");
        try{
            for(int i=1;i<=50;i++)File.WriteAllBytes(Path.Combine(small.FullName,i+".dat"),[1]);
            Measure("Disk50",()=>DiskAnalyzer.Analyze(small.FullName,default,null,null,null,0,100,100,1,0,0,0,null,null,false).Totals.Files,50);
        }finally{small.Delete(true);}

        var nested=Fixture("CleanupDisk100k-");
        try{
            for(int d=0;d<200;d++){
                string dir=Directory.CreateDirectory(Path.Combine(nested.FullName,"lvl"+(d%5),"sub"+(d%10),d.ToString())).FullName;
                for(int i=1;i<=500;i++){
                    using var f=File.Open(Path.Combine(dir,i+".dat"),FileMode.CreateNew);
                    f.SetLength(d*500+i);
                }
            }
            long coldTicks=Stopwatch.GetTimestamp();
            long coldAllocStart=GC.GetTotalAllocatedBytes(true);
            long coldFiles=DiskAnalyzer.Analyze(nested.FullName,default,null,null,null,0,100,100,1,0,0,0,null,null,false).Totals.Files;
            double coldMs=Stopwatch.GetElapsedTime(coldTicks).TotalMilliseconds;
            long coldAlloc=GC.GetTotalAllocatedBytes(true)-coldAllocStart;
            if(coldFiles!=100_000)throw new InvalidDataException("Disk100kNonZero cold");
            Console.WriteLine($"Disk100kNonZeroCold n=100000 cold_ms={coldMs:F2} alloc={coldAlloc}");
            Measure("Disk100kNonZeroWarm",()=>DiskAnalyzer.Analyze(nested.FullName,default,null,null,null,0,100,100,1,0,0,0,null,null,false).Totals.Files,100_000);
        }finally{nested.Delete(true);}
    }

    internal static void Run(){
        string root=Fixture("CleanupBench-").FullName;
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
            Measure("Cleanup",()=>CleanupCore.CreatePlan("fixture",[tree],[],[],"",true,DateTime.MaxValue,Count+1,_=>false,default,true).FileCount);
            var rules=new Exclusions(Path.Combine(root,"rules"),Path.Combine(root,"profile"));
            Measure("Dev traversal",()=>{var dev=new DevSpace();dev.Scan(tree,rules,default);return dev.Items.Count;},0);
            string models=Directory.CreateDirectory(Path.Combine(root,"models")).FullName;
            for(int i=0;i<500;i++){
                File.WriteAllBytes(Path.Combine(models,i+".onnx"),[1]);
                File.WriteAllBytes(Path.Combine(models,i+".onnx.data"),[2]);
            }
            options.CustomFolders=[models];
            Measure("ONNX pairs",()=>AiRadar.Scan(options,default).Items.Count(x=>x.SizeBytes==2),500);
            var mock=new WinGetOutput{Output=JsonSerializer.Serialize(Enumerable.Range(0,200).Select(i=>new{name="lib"+i,version="1.0",latest_version="2.0"}))};
            Measure("Parallel parse",()=>Enumerable.Range(0,20).AsParallel().WithDegreeOfParallelism(UpdateSources.MaxParallelScans)
                .Sum(_=>UpdateSources.Parse("pip",mock).Rows.Length),4000);
            var rpc=records.Select(x=>new {id=x.Id,bytes=x.SizeBytes,count=x.FileCount}).ToArray();
            int wireSize=JsonSerializer.SerializeToUtf8Bytes(rpc).Length;
            Measure("JSON bytes",()=>JsonSerializer.SerializeToUtf8Bytes(rpc).Length,wireSize);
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
        long allocation=bytes[bytes.Length/2];
        long ceiling=name switch{"AI"=>78_000_000,"Disk50"=>56_000,"Disk100kNonZeroWarm"=>23_500_000,_=>0};
        if(ceiling>0&&Path.GetTempPath().Length<=53&&allocation>ceiling)
            Console.WriteLine($"WARN {name} allocation {allocation} exceeds {ceiling} bytes at the standard fixture path length");
        Console.WriteLine($"{name} n={expected} min_ms={times[0]:F2} median_ms={times[times.Length/2]:F2} p95_ms={times[^1]:F2} alloc={bytes[bytes.Length/2]} gen0={GC.CollectionCount(0)-collections} handles={handles}->{process.HandleCount} process_peak={process.PeakWorkingSet64}");
    }
}
