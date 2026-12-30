using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class XRayTests {
    sealed class Meter(Action<object> report):IProgress<object> {
        public void Report(object value)=>report(value);
    }
    static void CheckGrowth(Action<bool,string> check){
        byte[] descriptor=new byte[36];
        descriptor[4]=36;
        descriptor[28]=17;
        check(FileGuard.ParallelStorage("NTFS",descriptor)&&!FileGuard.ParallelStorage("ReFS",descriptor)&&
            !FileGuard.ParallelStorage("NTFS",descriptor.AsSpan(0,30)),"NVMe requires NTFS and complete storage descriptor");
        descriptor[10]=1;
        check(!FileGuard.ParallelStorage("NTFS",descriptor),"Removable NVMe stays sequential");
        descriptor[10]=0;
        foreach(byte bus in new byte[]{0,7,9,14,16,255}){
            descriptor[28]=bus;
            check(!FileGuard.ParallelStorage("NTFS",descriptor),"Unknown, remote, USB and virtual media stay sequential "+bus);
        }
        var root=new DiskNode{FullPath=@"C:\data",DeltaBytes=long.MaxValue};
        var result=new DiskScanResult{Root=root,NodesByPath=new()};
        var scanned=new Dictionary<string,DiskNode>(StringComparer.OrdinalIgnoreCase){[root.FullPath]=root};
        for(int i=999;i>=0;i--){
            string name=(i%2==0?"Я":"a")+i.ToString("D4");
            var child=new DiskNode{Name=name,Parent=root,DeltaBytes=i%4,TotalBytes=10+i%3};
            scanned.Add(child.FullPath,child);
            result.NodesByPath.Add((root,name),child);
        }
        var expected=scanned.Values.Where(n=>n!=root&&n.DeltaBytes>0)
            .OrderByDescending(n=>n.DeltaBytes).ThenByDescending(n=>n.TotalBytes)
            .ThenBy(n=>n.FullPath,StringComparer.OrdinalIgnoreCase).Take(DiskAnalyzer.DefaultGrowthNodesLimit).ToArray();
        result.RebuildGrowthNodes(scanned);
        check(result.GrowthNodes.SequenceEqual(expected),"Growth top 200 matches full ordering across ties");
        result.RebuildGrowthNodes();
        check(result.GrowthNodes.SequenceEqual(expected),"Growth refresh without scan keys preserves order");
        check(result.GrowthNodes.Capacity<=2*DiskAnalyzer.DefaultGrowthNodesLimit,"Growth list retains bounded capacity");
        bool cancelled=false;
        try{result.RebuildGrowthNodes(scanned,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&result.GrowthNodes.SequenceEqual(expected),"Growth cancellation preserves previous ranking");
        foreach(var n in result.NodesByPath.Values)n.DeltaBytes=null;
        expected[0].DeltaBytes=-1;
        expected[1].DeltaBytes=0;
        expected[2].DeltaBytes=1;
        result.RebuildGrowthNodes(scanned);
        check(result.GrowthNodes.SequenceEqual([expected[2]]),"Growth excludes root, missing and nonpositive deltas");
        expected[2].DeltaBytes=0;
        result.RebuildGrowthNodes();
        check(result.GrowthNodes.Count==0,"Growth refresh clears stale results");
    }

    internal static void Run(string sandbox,Action<bool,string> check) {
        CheckGrowth(check);
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"SecretRoot")).FullName;
        var local=Directory.CreateDirectory(Path.Combine(sandbox,"xray-data")).FullName;
        var now=DateTime.UtcNow.AddMinutes(-1);
        void Add(string name,int size,DateTime time) {
            var path=Path.Combine(root,name);
            File.WriteAllBytes(path,new byte[size]);
            File.SetLastWriteTimeUtc(path,time);
        }
        foreach(int day in new[]{1,7,30,31})Add(day+".bin",day,now.AddDays(-day));
        Add("future",900,now.AddDays(1));
        DiskScanResult Scan()=>DiskAnalyzer.Analyze(root,CancellationToken.None,null,null,null,0,100,100,10,0,180,10,now);
        var windows=Scan().RecentFiles;
        check(windows.Select(w=>w.Count).SequenceEqual(new[]{1,2,3}) &&
            windows.All(w=>w.All(f=>f.Name!="future")),"Fresh Giants inclusive UTC windows and future exclusion");
        for(int i=1;i<=100;i++)Add(i+".dat",i,now);
        check(Scan().RecentFiles.All(w=>w.Select(f=>f.SizeBytes).SequenceEqual(
            Enumerable.Range(81,20).Reverse().Select(n=>(long)n))),"Fresh Giants bounded top 20 per window");

        Add("Secret.vhdx",5000,now);
        Add("Secret.vhd",4000,now);
        var inspector=new DropInspector();
        bool Refused(Action action){
            try{action();return false;}
            catch(Exception e) when(e is IOException or FormatException or ArgumentException){return true;}
        }
        foreach(string ext in new[]{".vhd",".vhdx"}){
            string path=Path.Combine(root,"Secret"+ext);
            var preview=inspector.Inspect([path],true).Single();
            check(preview.kind=="virtual"&&SpaceWorkflow.Destination(path)=="virtual"&&
                !JsonSerializer.Serialize(preview).Contains("Secret")&&Refused(()=>inspector.Resolve(preview.id)),
                "Virtual disk drop and changes are informational "+ext);
        }
        check(Refused(()=>inspector.Inspect(["https://example.org"],true))&&
            Refused(()=>inspector.Inspect(Enumerable.Repeat(root,33).ToArray(),true)),"Drop rejects URLs and oversized payloads");
        var folder=inspector.Inspect([root],true).Single();
        check(inspector.Resolve(folder.id)==root&&Refused(()=>inspector.Resolve(folder.id))&&
            !JsonSerializer.Serialize(folder).Contains("Secret"),"Private drop folder token is single use");
        int reads=0;
        var workflow=new SpaceWorkflow(local,sandbox,()=>0L,()=>root,()=>{reads++;return ProtectedPaths.ProtectedVirtualDiskRoots();});
        var req=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="disk.analyze",@params=new{system=true}}));
        JsonElement RunScan(IProgress<object> meter)=>JsonSerializer.SerializeToElement(
            workflow.Dispatch(req,()=>throw new Exception("unexpected picker"),(_,_)=>false,meter:meter).GetAwaiter().GetResult());
        var progress=new List<string>();
        var result=RunScan(new Meter(value=>progress.Add(JsonSerializer.Serialize(value))));
        var rows=result.GetProperty("recent")[0].GetProperty("rows");
        check(rows[0].GetProperty("locked").GetBoolean()&&rows[1].GetProperty("locked").GetBoolean(),
            "X-Ray virtual disks locked");
        check(progress.Any(json=>json.Contains("Secret"))&&result.GetRawText().Contains("Secret")&&
            progress.Append(result.GetRawText()).All(json=>!PrivacyPolicy.FilterJson(json).Contains("Secret")),"X-Ray privacy for progress and results");
        check(reads==1,"Protected roots read once for all X-Ray rows");
        JsonElement Call(string method,object data){
            var request=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=2,method,@params=data}));
            return JsonSerializer.SerializeToElement(workflow.Dispatch(request,()=>throw new Exception(),(_,_)=>false).GetAwaiter().GetResult());
        }
        check(result.GetProperty("largest").GetArrayLength()==100,"X-Ray returns flat top 100");
        var first=Call("disk.saveSnapshot",new{name="Secret A"})[0].GetProperty("id").GetGuid();
        Directory.CreateDirectory(Path.Combine(root,"SecretFolder"));
        Add(Path.Combine("SecretFolder","test.zip"),321,now);
        RunScan(null);
        var saved=Call("disk.saveSnapshot",new{name="Secret B"});
        var second=saved.EnumerateArray().Single(x=>x.GetProperty("name").GetString()=="Secret B").GetProperty("id").GetGuid();
        var diff=Call("disk.diff",new{a=first,b=second});
        var node=diff.GetProperty("groups")[2][0].GetProperty("id").GetGuid();
        check(diff.GetProperty("delta").GetInt64()==321 && Call("disk.getNode",new{id=node,offset=0}).GetProperty("trail").GetArrayLength()==2,
            "Named snapshot RPC navigates to added folder");
        check(!PrivacyPolicy.FilterJson(saved.GetRawText()).Contains("Secret") &&
            !PrivacyPolicy.FilterJson(diff.GetRawText()).Contains("Secret"),"Private snapshot names and paths");
        check(reads==2,"Protected roots refreshed on next scan");
        bool stale=false;
        try {workflow.Location(rows[0].GetProperty("id").GetGuid());}
        catch(System.Collections.Generic.KeyNotFoundException){stale=true;}
        check(stale,"Prior disk IDs cannot address current files");
        var drive=new DriveInfo(Path.GetPathRoot(root));
        check(DiagnosticsService.ReadSpaceSnapshots(local,drive.Name,drive.TotalSize,DateTime.Today).Samples.Count==1,
            "X-Ray one sample per day");
        var dir=Path.Combine(AppSettings.AppDataDirectory(local),"disk-snapshots");
        string[] History()=>Directory.GetFiles(dir).OrderBy(p=>p).Select(p=>p+Convert.ToBase64String(File.ReadAllBytes(p))).ToArray();
        var before=History();
        Add("changed",10000,now);
        bool cancelled=false;
        try {RunScan(new Meter(_=>workflow.Cancel()));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&!workflow.Busy&&before.Length>0&&before.SequenceEqual(History()),"X-Ray cancellation preserves snapshots");

        CheckParallelAndOtherExtensions(sandbox,check);
    }

    static void CheckParallelAndOtherExtensions(string sandbox,Action<bool,string> check) {
        string tree=Directory.CreateDirectory(Path.Combine(sandbox,"xray-parallel-eq")).FullName;
        var now=new DateTime(2026,6,1,12,0,0,DateTimeKind.Utc);
        void Put(string rel,int len,DateTime ts) {
            string p=Path.Combine(tree,rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p,new byte[len]);
            File.SetLastWriteTimeUtc(p,ts);
        }
        // Build multi-branch nested tree with equal-size ties, stale/recent dates, and varied "Other" extensions
        for(int b=0;b<8;b++) {
            for(int s=0;s<3;s++) {
                string sub=Path.Combine($"branch-{b:D2}",$"sub-{s:D2}");
                Put(Path.Combine(sub,"model.gguf"),500+b*10+s,now.AddDays(-1));
                Put(Path.Combine(sub,"pack.pak"),400,now.AddDays(-5)); // equal-size tie across all 24 folders
                Put(Path.Combine(sub,"clip.mp4"),300+s,now.AddDays(-200)); // stale video
                Put(Path.Combine(sub,"README"),120,now.AddDays(-10)); // extensionless "Other"
                Put(Path.Combine(sub,"shader.BIN"),80,now.AddDays(-2)); // case-insensitive .bin
            }
        }
        Put("root-model.GGUF",900,now.AddDays(-1));
        Put("root-raw",250,now.AddDays(-1));

        var seq=DiskAnalyzer.AnalyzeInternal(tree,CancellationToken.None,null,null,null,0,25,100,10,200,180,15,now,null,false,parallelOverride:false);
        var par=DiskAnalyzer.AnalyzeInternal(tree,CancellationToken.None,null,null,null,0,25,100,10,200,180,15,now,null,false,parallelOverride:true);

        bool totalsMatch=seq.Root.TotalBytes==par.Root.TotalBytes &&
            seq.Root.FileCount==par.Root.FileCount &&
            seq.Root.DirectoryCount==par.Root.DirectoryCount &&
            seq.Totals.Files==par.Totals.Files &&
            seq.Totals.Directories==par.Totals.Directories &&
            seq.Totals.Bytes==par.Totals.Bytes &&
            seq.NodesByPath.Count==par.NodesByPath.Count;
        bool topMatch=seq.TopFiles.Select(f=>(f.FullPath,f.SizeBytes)).SequenceEqual(par.TopFiles.Select(f=>(f.FullPath,f.SizeBytes)));
        bool staleMatch=seq.StaleLargeFiles.Select(f=>(f.FullPath,f.SizeBytes)).SequenceEqual(par.StaleLargeFiles.Select(f=>(f.FullPath,f.SizeBytes)));
        bool recentMatch=seq.RecentFiles.Length==par.RecentFiles.Length &&
            Enumerable.Range(0,seq.RecentFiles.Length).All(i=>seq.RecentFiles[i].Select(f=>(f.FullPath,f.SizeBytes)).SequenceEqual(par.RecentFiles[i].Select(f=>(f.FullPath,f.SizeBytes))));
        bool catMatch=seq.CategoryBreakdown.Select(c=>(c.Id,c.TotalBytes,c.FileCount)).SequenceEqual(par.CategoryBreakdown.Select(c=>(c.Id,c.TotalBytes,c.FileCount)));

        var seqOther=seq.CategoryBreakdown.Single(c=>c.Id=="other");
        var parOther=par.CategoryBreakdown.Single(c=>c.Id=="other");
        bool extMatch=seqOther.TopExtensions.SequenceEqual(parOther.TopExtensions);
        check(totalsMatch&&topMatch&&staleMatch&&recentMatch&&catMatch&&extMatch,
            "Parallel DiskAnalyzer matches sequential walk bit-for-bit across totals, heaps, categories and extensions");

        // Verify "Other" extension breakdown ranking: .gguf > .pak > "" (no ext) > .bin
        check(parOther.TopExtensions.Count==4 &&
            parOther.TopExtensions[0].Extension==".gguf" && parOther.TopExtensions[0].FileCount==25 &&
            parOther.TopExtensions[1].Extension==".pak" && parOther.TopExtensions[1].Bytes==24*400 &&
            parOther.TopExtensions[2].Extension=="" && parOther.TopExtensions[2].Bytes==24*120+250 &&
            parOther.TopExtensions[3].Extension==".bin" && parOther.TopExtensions[3].Bytes==24*80,
            "Other category TopExtensions ranks .gguf, .pak, extensionless and case-folded .bin accurately");
    }
}
