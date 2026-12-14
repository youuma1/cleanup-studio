using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class LargeDiskTests {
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
        Console.WriteLine($"PASS LargeDiskTests ({count} files, handles {baseline} -> {after})");
    }
}
