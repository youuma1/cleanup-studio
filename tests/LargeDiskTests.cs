using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class LargeDiskTests {
    internal static void Benchmark() {
        // Growth ranking only. Build the same synthetic index outside the timed section.
        var disk=new DiskScanResult{Root=new DiskNode(),NodesByPath=new()};
        var folders=new Dictionary<string,DiskNode>(StringComparer.OrdinalIgnoreCase);
        var random=new Random(42);
        for(int i=0;i<100_000;i++){
            string path=@"C:\data\"+i;
            var node=new DiskNode{Parent=disk.Root,Name=path,DeltaBytes=random.Next(1,10000),TotalBytes=20000};
            folders.Add(path,node);
            disk.NodesByPath.Add((disk.Root,path),node);
        }
        var times=new double[15];
        var allocations=new long[15];
        for(int i=-3;i<times.Length;i++){
            long before=GC.GetAllocatedBytesForCurrentThread();
            long start=Stopwatch.GetTimestamp();
            disk.RebuildGrowthNodes(folders);
            if(i<0)continue;
            times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            allocations[i]=GC.GetAllocatedBytesForCurrentThread()-before;
            Require(disk.GrowthNodes.Count==DiskAnalyzer.DefaultGrowthNodesLimit,"growth ranking size");
        }
        Console.WriteLine($"Growth (100000 dirs) median ms={times.Order().ElementAt(7):F3} allocated={allocations.Order().ElementAt(7)}");

        // 1. PrivacyPolicy.FilterJson on a 2,000-row RPC payload (~350 KB)
        var rows=Enumerable.Range(0,2000).Select(i=>new {
            id=Guid.NewGuid(),
            name=$"Model-{i}.gguf",
            path=$@"C:\Users\Alice\Models\dir-{i%50}\Model-{i}.gguf",
            bytes=(long)(i+1)*1024,
            kind="model",
            detail=$"detail-{i}"
        }).ToArray();
        string rpcJson=JsonSerializer.Serialize(new {jsonrpc="2.0",id=99,result=new {
            dict=new Dictionary<string,string>{["Privacy Mode"]="Privacy Mode",["Name"]="Name"},
            total=rows.Length,rows}});
        var filterRuns=new (double ms,long bytes)[15];
        for(int i=-3;i<filterRuns.Length;i++) {
            long b0=GC.GetAllocatedBytesForCurrentThread();
            long t0=Stopwatch.GetTimestamp();
            string filtered=PrivacyPolicy.FilterJson(rpcJson);
            var dt=Stopwatch.GetElapsedTime(t0);
            long alloc=GC.GetAllocatedBytesForCurrentThread()-b0;
            Require(!filtered.Contains("Alice")&&filtered.Contains("Privacy Mode"),"benchmark FilterJson");
            if(i>=0)filterRuns[i]=(dt.TotalMilliseconds,alloc);
        }
        Console.WriteLine($"FilterJson ({rpcJson.Length} chars) median ms={filterRuns.OrderBy(r=>r.ms).ElementAt(7).ms:F3} allocated={filterRuns.OrderBy(r=>r.bytes).ElementAt(7).bytes:N0}");

        // 2. DiskAnalyzer.Analyze on synthetic 5,000-file / 250-directory tree
        string tempRoot=Path.Combine(Path.GetTempPath(),"cs-bench-"+Guid.NewGuid().ToString("N"));
        try {
            string[] exts=[".zip",".mp4",".jpg",".dll",".log",".cs",".gguf",".tmp",".pdf",".dat"];
            for(int d=0;d<250;d++) {
                string sub=Directory.CreateDirectory(Path.Combine(tempRoot,$"grp-{d/25}",$"dir-{d:D3}")).FullName;
                for(int f=0;f<20;f++) {
                    using var h=FileGuard.CreateExclusiveNewFile(Path.Combine(sub,$"file-{f:D2}{exts[(d+f)%exts.Length]}"));
                }
            }
            var scanRuns=new (double ms,long bytes)[9];
            for(int i=-2;i<scanRuns.Length;i++) {
                long b0=GC.GetAllocatedBytesForCurrentThread();
                long t0=Stopwatch.GetTimestamp();
                var res=DiskAnalyzer.Analyze(tempRoot,CancellationToken.None,null,null,null,
                    DiskAnalyzer.DefaultSnapshotMinBytes,100,100,1,0,0,0,null,null,false);
                var dt=Stopwatch.GetElapsedTime(t0);
                long alloc=GC.GetAllocatedBytesForCurrentThread()-b0;
                Require(res.Totals.Files==5000,"benchmark file count");
                if(i>=0)scanRuns[i]=(dt.TotalMilliseconds,alloc);
            }
            Console.WriteLine($"DiskAnalyzer (5000 files / 250 dirs) median ms={scanRuns.OrderBy(r=>r.ms).ElementAt(4).ms:F3} allocated={scanRuns.OrderBy(r=>r.bytes).ElementAt(4).bytes:N0}");
        } finally {
            try {Directory.Delete(tempRoot,true);} catch {}
        }
    }

    static void Require(bool ok,string message) {
        if(!ok)throw new InvalidOperationException("LargeDisk: "+message);
    }

    sealed class SampleProgress : IProgress<string> {
        readonly List<long> ticks=new();
        public void Report(string value) {
            lock(ticks)ticks.Add(Stopwatch.GetTimestamp());
        }
        internal void Check(string name) {
            Require(ticks.Count>0,name+" did not report progress");
            for(int i=10;i<ticks.Count;i++)
                Require(ticks[i]-ticks[i-10]>=Stopwatch.Frequency,name+" exceeded 10 updates per second");
        }
    }

    static void Create(string path,long size,byte first=1) {
        using var handle=FileGuard.CreateExclusiveNewFile(path);
        using var stream=new FileStream(handle,FileAccess.Write);
        stream.WriteByte(first);
        stream.SetLength(size);
    }

    static void CheckCancellation(Action<CancellationToken> scan) {
        using var source=new CancellationTokenSource();
        var saved=FastScanner.Meter.Value;
        int visited=0;
        try {
            // Cancel during native enumeration, even on a very fast volume.
            FastScanner.Meter.Value=_=>{if(++visited==75)source.Cancel();};
            scan(source.Token);
            throw new InvalidOperationException("Scan returned after cancellation");
        } catch(OperationCanceledException e) {
            Require(e.CancellationToken==source.Token && visited==75,"continued reading after cancellation");
        } finally {
            FastScanner.Meter.Value=saved;
        }
    }

    static void CheckMap(DiskNode node,int limit) {
        var tiles=JsonSerializer.SerializeToElement(node.Treemap(limit)).EnumerateArray()
            .Select(t=>(Kind:t.GetProperty("kind").GetString(),Bytes:t.GetProperty("bytes").GetInt64())).ToArray();
        var sizes=node.Children.Select(c=>c.TotalBytes).OrderByDescending(b=>b).ToArray();
        Require(tiles.Where(t=>t.Kind=="folder").Select(t=>t.Bytes).OrderByDescending(b=>b)
            .SequenceEqual(sizes.Take(limit)),"wrong Top-N");
        Require(tiles.Single(t=>t.Kind=="self").Bytes==node.SelfBytes,"missing loose files");
        var rest=sizes.Skip(limit).Sum();
        Require(rest>0 ? tiles.Single(t=>t.Kind=="other").Bytes==rest : tiles.All(t=>t.Kind!="other"),
            "incorrect remainder");
        Require(tiles.All(t=>t.Bytes>0) && tiles.Sum(t=>t.Bytes)==node.TotalBytes,"treemap does not cover 100%");
    }

    internal static void Run(string root) {
        var dir=Path.Combine(root,"large-disk");
        FileGuard.CreateSettingsDirectory(dir);
        Create(Path.Combine(dir,"loose.bin"),57);
        const int folders=100, files=100;
        for(int i=1;i<=folders;i++) {
            var folder=Path.Combine(dir,"d"+i);
            FileGuard.CreateSettingsDirectory(folder);
            for(int j=0;j<files;j++)Create(Path.Combine(folder,j+".dat"),i);
        }
        var nested=Path.Combine(dir,"d1","nested");
        FileGuard.CreateSettingsDirectory(nested);
        Create(Path.Combine(nested,"deep.dat"),11);
        const long bytes=57+11+files*folders*(folders+1)/2;
        const long count=folders*files+2;
        DiskScanResult Scan(CancellationToken token,IProgress<string> progress=null)=>
            DiskAnalyzer.Analyze(dir,token,progress,null,null,1,16,16,8);
        var progress=new SampleProgress();
        var disk=Scan(default,progress);
        progress.Check("DiskAnalyzer");
        Require(disk.Totals.Errors==0 && disk.Root.FileCount==count && disk.Root.TotalBytes==bytes
            && disk.Root.SelfBytes==57 && disk.Root.Children.Count==folders,"wrong disk totals");
        var child=disk.FindNode(nested.ToUpperInvariant());
        Require(child?.FullPath==nested && child.TotalBytes==11 && child.Parent.TotalBytes==files+11,
            "nested directory lookup");
        CheckMap(disk.Root,8);
        CheckMap(disk.Root,folders);
        CheckMap(child,8);

        progress=new SampleProgress();
        var totals=FastScanner.Analyze(dir,default,progress).Totals;
        progress.Check("FastScanner");
        Require(totals.Errors==0 && totals.Files==count && totals.Bytes==bytes,"wrong scanner totals");
        CheckCancellation(t=>FastScanner.Analyze(dir,t,null));
        CheckCancellation(t=>Scan(t));

        using var process=Process.GetCurrentProcess();
        int Handles() { process.Refresh(); return process.HandleCount; }
        int baseline=Handles();
        for(int i=0;i<12;i++) {
            Require(Scan(default).Root.TotalBytes==bytes,"inconsistent repeat scan");
            CheckCancellation(t=>Scan(t));
        }
        int after=Handles();
        Require(after<=baseline+4,$"possible handle leak ({baseline} -> {after})");

        var hashes=Path.Combine(root,"hash-candidates");
        FileGuard.CreateSettingsDirectory(hashes);
        Create(Path.Combine(hashes,"a.bin"),1048577,1);
        Create(Path.Combine(hashes,"b.bin"),1048577,2);
        Create(Path.Combine(hashes,"unique.bin"),1048578);
        progress=new SampleProgress();
        var duplicates=DuplicateFinder.Find(hashes,default,progress);
        progress.Check("DuplicateFinder");
        Require(duplicates.Totals.Errors==0 && duplicates.Totals.Files==3 && duplicates.Groups.Count==0
            && duplicates.PartialHashes==2 && duplicates.FullHashes==0,"unnecessary hashing");

        // Locked file inside scanned tree is measured via directory metadata without blocking or failing
        string lockedDir=Path.Combine(root,"locked-xray");
        FileGuard.CreateSettingsDirectory(lockedDir);
        string lockedFile=Path.Combine(lockedDir,"busy.bin");
        Create(lockedFile,4096);
        using(var hold=File.Open(lockedFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
            var lockedScan=DiskAnalyzer.Analyze(lockedDir,default,null,null,null,1,16,16,4);
            Require(lockedScan.Totals.Errors==0 && lockedScan.Totals.Files==1 && lockedScan.Root.TotalBytes==4096,
                "DiskAnalyzer measures exclusively locked file via directory metadata");
        }
        // RecycleBin rejects non-ASCII drive roots and deduplicates duplicate roots
        Require(RecycleBin.NormalizeDriveRoot("Ж:\\")==null && RecycleBin.NormalizeDriveRoot("c:/")=="C:\\",
            "RecycleBin.NormalizeDriveRoot enforces ASCII drive letters");
        var binPlan=new BinPlan();
        binPlan.Roots.Add("C:\\");
        binPlan.Roots.Add("c:\\");
        binPlan.Roots.Add("Ж:\\");
        int binCalls=0;
        var binRes=RecycleBin.Empty(binPlan,default,r=>{binCalls++;return 0;});
        Require(binCalls==1 && binRes.ClearedVolumes==1 && binRes.SkippedVolumes==1 && binRes.Errors.Count==1,
            "RecycleBin.Empty deduplicates roots and rejects invalid roots");

        Console.WriteLine($"PASS LargeDiskTests ({count} files, handles {baseline} -> {after})");
    }
}
