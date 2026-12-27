using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using CleanupStudio;

internal static class SprintFiveTests {
    internal static void BenchmarkVault(){
        var now=new DateTime(2026,12,23,12,0,0,DateTimeKind.Utc);
        var groups=Enumerable.Range(0,10000).Select(i=>Enumerable.Range(0,i%5==0?4:1).Select(j=>
            new QuarantineEntry{FileCount=i%3,SizeBytes=i+1,QuarantinedAtUtc=now.AddDays(-((i+j)%60)).ToString("O")}).ToArray()).ToArray();
        var times=new double[15];
        var allocations=new long[times.Length];
        long score=0;
        for(int run=-4;run<times.Length;run++){
            long start=GC.GetAllocatedBytesForCurrentThread();
            long ticks=System.Diagnostics.Stopwatch.GetTimestamp();
            score=0;
            foreach(var group in groups){
                var summary=QuarantineStore.Summarize(group);
                bool Old(int days)=>summary.OlderThan(days,now);
                score+=summary.TotalBytes+summary.Files+(Old(7)?1:0)+(Old(14)?2:0)+(Old(30)?4:0);
            }
            if(run<0)continue;
            times[run]=System.Diagnostics.Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
            allocations[run]=GC.GetAllocatedBytesForCurrentThread()-start;
        }
        Array.Sort(times);Array.Sort(allocations);
        Console.WriteLine($"Vault summary 10000 groups median={times[7]:F3}ms allocated={allocations[7]} score={score}");
    }

    sealed class Meter : IProgress<object> {
        internal JsonElement Last;
        public void Report(object value)=>Last=JsonSerializer.SerializeToElement(value);
    }

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"PrivateScan5")).FullName;
        var blocked=Directory.CreateDirectory(Path.Combine(root,"blocked"));
        SprintBTests.CreateJunction(Path.Combine(root,"link"),blocked.FullName);
        string offline=Path.Combine(root,"offline.bin");
        File.WriteAllBytes(offline,new byte[4096]);
        File.WriteAllText(Path.Combine(root,"local.txt"),"local");
        var acl=blocked.GetAccessControl();
        using var user=WindowsIdentity.GetCurrent();
        var rule=new FileSystemAccessRule(user.User,FileSystemRights.ListDirectory,AccessControlType.Deny);
        var meter=new Meter();
        DiskScanResult Scan(CancellationToken token)=>DiskAnalyzer.Analyze(root,token,null,null,
            Path.Combine(sandbox,"snap5"),0,10,10,2,0,1,10,null,meter,true);
        using var stop=new CancellationTokenSource();
        var previous=FastScanner.Meter.Value;
        try{
            FastScanner.Meter.Value=_=>stop.Cancel();
            Scan(stop.Token);
            check(false,"X-Ray cancellation ignored");
        }catch(OperationCanceledException e){
            check(e.CancellationToken==stop.Token,"X-Ray cancellation during enumeration");
        }finally{FastScanner.Meter.Value=previous;}
        try{
            File.SetAttributes(offline,FileAttributes.Offline);
            acl.AddAccessRule(rule);
            blocked.SetAccessControl(acl);
            var scan=Scan(default);
            var s=scan.Totals;
            check(s.AccessDenied==1&&s.ReparseSkipped==1&&s.CloudOnly==1&&s.CloudLogical==4096&&s.CloudPhysical==4096,
                $"X-Ray counters {JsonSerializer.Serialize(s.Breakdown)}");
            check(meter.Last.GetProperty("item").GetString()=="••••"&&!meter.Last.ToString().Contains("PrivateScan5")
                &&meter.Last.GetProperty("files").GetInt64()==s.Files,"X-Ray masked progress");
            foreach(bool md in new[]{true,false}){
                var report=StorageReport.Render(true,md,[],scan,null,[],[]);
                check(!report.Contains("PrivateScan5")&&report.Contains("pagefile.sys")&&
                    report.Replace(" ","").Replace("\n","").Replace("\r","").Contains(JsonSerializer.Serialize(s.Breakdown)),
                    "X-Ray private breakdown "+(md?"Markdown":"JSON"));
            }
        }finally{
            acl.RemoveAccessRuleSpecific(rule);
            blocked.SetAccessControl(acl);
            File.SetAttributes(offline,FileAttributes.Normal);
        }

        var store=new QuarantineStore(Path.Combine(sandbox,"Vault5"));
        QuarantineEntry Add(string name,int size){
            string path=Path.Combine(root,name);
            File.WriteAllBytes(path,new byte[size]);
            return store.QuarantineFile(path,QuarantineKind.DiskAnalyzer,default);
        }
        var old=Add("old.bin",12);
        var fresh=Add("fresh.bin",8);
        var stamp=DateTime.UtcNow.AddDays(-20).ToString("O");
        File.WriteAllText(store.ManifestPath,File.ReadAllText(store.ManifestPath).Replace(old.QuarantinedAtUtc,stamp));
        var summary=store.GetSummary();
        check(summary.Count==2&&summary.TotalBytes==20&&summary.OldestUtc==stamp,"Vault totals and age");
        old=store.GetExpiredEntries(14,DateTime.UtcNow).Single();
        File.WriteAllText(fresh.OriginalPath,"keep");
        reject(()=>store.RestoreEntry(fresh.Id,default),"Vault restore collision");
        check(File.ReadAllText(fresh.OriginalPath)=="keep","Vault preserves existing file");
        reject(()=>store.PurgeEntry(old.Id,default,[old],30),"Vault minimum age");
        reject(()=>store.PurgeEntry(old.Id,default,[fresh],14),"Vault stale confirmation");
        store.PurgeEntry(old.Id,default,[old],14);
        check(store.ListEntries().Single().Id==fresh.Id&&store.GetSummary().TotalBytes==8,"Vault selective purge");
        var snap=Add("snapshot.bin",42);
        var original=File.ReadAllBytes(store.ManifestPath);
        check(store.InspectSelection([[snap],[fresh]],default).SequenceEqual(["verified","occupied"])&&
            File.ReadAllBytes(store.ManifestPath).SequenceEqual(original),"Inspect files and conflicts without changing manifest");
        var payload=Path.Combine(store.ItemsDirectory,snap.Id);
        using(var held=File.Open(payload,FileMode.Open,FileAccess.Read,FileShare.None))
            check(store.InspectSelection([[snap]],default).Single()=="unverified","Locked payload is not reported as verified");
        string digest=snap.Sha256;
        snap.Sha256=new string('a',64);
        reject(()=>store.RestoreEntry(snap.Id,default,[snap]),"Reject stale restore digest");
        reject(()=>store.RestoreEntryTo(snap.Id,root,default,[snap]),"Reject stale alternate restore");
        reject(()=>store.PurgeEntry(snap.Id,default,[snap]),"Reject stale purge digest");
        snap.Sha256=digest;
        File.WriteAllBytes(payload,Enumerable.Repeat((byte)1,42).ToArray());
        reject(()=>store.PurgeEntry(snap.Id,default,[snap]),"Reject same-size replacement before purge");
        check(store.InspectSelection([[snap]],default).Single()=="unverified"&&File.Exists(payload)&&
            File.ReadAllBytes(store.ManifestPath).SequenceEqual(original),"Changed file retained");
        File.WriteAllBytes(payload,new byte[42]);
        File.WriteAllText(payload+":unexpected","keep");
        reject(()=>store.PurgeEntry(snap.Id,default,[snap]),"Reject ADS added after quarantine");
        check(File.ReadAllText(payload+":unexpected")=="keep","Preserve unexpected stream");
        using(var cts=new CancellationTokenSource()){
            cts.Cancel();
            try{store.InspectSelection([[snap]],cts.Token);throw new Exception("Inspection ignored cancellation");}
            catch(OperationCanceledException){check(true,"Inspection cancellation");}
        }

        string tree=Directory.CreateDirectory(Path.Combine(root,"vault-tree")).FullName;
        string child=Directory.CreateDirectory(Path.Combine(tree,"nested")).FullName;
        File.WriteAllText(Path.Combine(child,"original.bin"),"original");
        var folder=store.QuarantineDirectory(FileGuard.Capture(tree,true),null,default);
        string extra=Path.Combine(store.ItemsDirectory,folder.Id,"extra.bin");
        check(store.InspectSelection([[folder]],default).Single()=="verified","Directory fingerprint verified");
        string nested=Path.Combine(store.ItemsDirectory,folder.Id,"nested","original.bin");
        File.WriteAllText(nested,"replaced");
        reject(()=>store.PurgeEntry(folder.Id,default,[folder]),"Same-size edit blocks directory purge");
        reject(()=>store.RestoreEntry(folder.Id,default,[folder]),"Same-size edit blocks directory restore");
        File.WriteAllText(nested,"original");
        File.WriteAllText(extra,"unrelated");
        reject(()=>store.PurgeEntry(folder.Id,default,[folder]),"Additional file blocks directory purge");
        reject(()=>store.RestoreEntry(folder.Id,default,[folder]),"Additional file blocks directory restore");
        check(File.ReadAllText(extra)=="unrelated"&&!Directory.Exists(tree),"Directory change retained");
        File.Move(extra,Path.Combine(root,"saved-extra.bin"));
        store.PurgeEntry(folder.Id,default,[folder]);
        check(!Directory.Exists(Path.Combine(store.ItemsDirectory,folder.Id)),"Unchanged directory purged");

        var grouped=new QuarantineStore(Path.Combine(sandbox,"GroupedSelection"));
        QuarantineEntry Member(string name){
            string path=Path.Combine(root,name);
            File.WriteAllText(path,name);
            return grouped.QuarantineFile(FileGuard.Capture(path),null,QuarantineKind.AiModel,default,groupId:"unit");
        }
        var a=Member("model-a.bin");
        var b=Member("model-b.bin");
        var row=new Shell.UndoRow("vault",a.Id,a.OriginalPath,DateTime.Parse(a.QuarantinedAtUtc,null,
            System.Globalization.DateTimeStyles.RoundtripKind),Members:[a,b]);
        var history=new TweakHistoryStore(root);
        File.WriteAllText(b.OriginalPath,"unchanged");
        reject(()=>grouped.RestoreEntry(a.Id,default,[a,b]),"Group preflight catches second collision");
        check(!File.Exists(a.OriginalPath)&&File.ReadAllText(b.OriginalPath)=="unchanged"&&
            Shell.RollbackNonStartup(row,history,grouped,default)=="conflict","Undo checks every group member");
        File.Move(b.OriginalPath,Path.Combine(root,"saved-model.bin"));
        var c=Member("model-c.bin");
        reject(()=>grouped.RestoreEntry(a.Id,default,[a,b]),"Reject group expansion");
        check(Shell.RollbackNonStartup(row,history,grouped,default)=="conflict"&&grouped.ListEntries().Length==3,
            "Undo rejects expanded group");
        string last=Path.Combine(grouped.ItemsDirectory,c.Id);
        File.WriteAllText(last,"model-d.bin");
        reject(()=>grouped.PurgeEntry(a.Id,default,[a,b,c]),"Corrupt last group member blocks purge");
        reject(()=>grouped.RestoreEntry(a.Id,default,[a,b,c]),"Corrupt last group member blocks restore");
        check(grouped.ListEntries(true).Length==3&&!File.Exists(a.OriginalPath),"Group preflight preserves earlier members");
        File.WriteAllText(last,"model-c.bin");
        grouped.RestoreEntry(a.Id,default,[b,c,a]);
        check(File.Exists(a.OriginalPath)&&File.Exists(b.OriginalPath)&&File.Exists(c.OriginalPath),"Group snapshot order independent");
        string alternate=Directory.CreateDirectory(Path.Combine(root,"alternate location")).FullName;
        var moved=Add("alternate.bin",17);
        string destination=Path.Combine(alternate,"alternate.bin");
        File.Move(Path.Combine(store.ItemsDirectory,moved.Id),destination);
        using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(store.RootDirectory,"restore.log")),FileAccess.Write))
            log.Write(System.Text.Encoding.UTF8.GetBytes("Destination "+moved.Id+" "+destination+"\nPrepared "+JsonSerializer.Serialize(moved)+"\n"));
        check(!store.ListEntries().Any(x=>x.Id==moved.Id)&&File.Exists(destination),"Alternate target recovered from restore journal");
        var invalid=new QuarantineEntry{QuarantinedAtUtc="invalid"};
        var invalidSummary=QuarantineStore.Summarize([old,invalid]);
        check(!invalidSummary.OlderThan(14,DateTime.UtcNow)&&invalidSummary.NewestUtc==DateTime.MaxValue,"Invalid date blocks group expiry");
        check(QuarantineStore.TryParseIsoUtc("2026-12-23T12:34:56Z".AsSpan(),out var isoNoFrac)&&
              isoNoFrac==new DateTime(2026,12,23,12,34,56,DateTimeKind.Utc),"TryParseIsoUtc handles whole seconds");
        check(QuarantineStore.TryParseIsoUtc("2026-12-23T12:34:56.1Z".AsSpan(),out var iso1)&&iso1.Ticks%10_000_000==1_000_000&&
              QuarantineStore.TryParseIsoUtc("2026-12-23T12:34:56.1234567Z".AsSpan(),out var iso7)&&iso7.Ticks%10_000_000==1_234_567,
              "TryParseIsoUtc handles 1-7 fractional digits");
        check(QuarantineStore.TryParseIsoUtc("2024-02-29T00:00:00Z".AsSpan(),out _)&&
              !QuarantineStore.TryParseIsoUtc("2024-02-30T00:00:00Z".AsSpan(),out _)&&
              !QuarantineStore.TryParseIsoUtc("2025-02-29T00:00:00Z".AsSpan(),out _)&&
              !QuarantineStore.TryParseIsoUtc("2026-12-23T12:34:56.Z".AsSpan(),out _)&&
              !QuarantineStore.TryParseIsoUtc("2026-12-23T15:34:56+03:00".AsSpan(),out _),
              "TryParseIsoUtc validates leap years and rejects malformed/offset strings");
        var offsetEntry=new QuarantineEntry{QuarantinedAtUtc="2026-12-23T15:00:00+03:00",SizeBytes=10,FileCount=1};
        var offsetSummary=QuarantineStore.Summarize([offsetEntry]);
        check(offsetSummary.NewestUtc==new DateTime(2026,12,23,12,0,0,DateTimeKind.Utc)&&
              QuarantineStore.GetExpiredEntries([offsetEntry],1,new DateTime(2026,12,24,13,0,0,DateTimeKind.Utc)).Length==1&&
              QuarantineStore.GetExpiredEntries([offsetEntry],1,new DateTime(2026,12,24,11,0,0,DateTimeKind.Utc)).Length==0,
              "Quarantine date fallback handles timezone offsets");
        string legacyTree=Directory.CreateDirectory(Path.Combine(root,"legacy-tree")).FullName;
        File.WriteAllText(Path.Combine(legacyTree,"abc.dat"),"legacy");
        var legacy=grouped.QuarantineDirectory(FileGuard.Capture(legacyTree,true),null,default);
        string treeHash=legacy.Sha256;
        legacy.Sha256=null;
        File.WriteAllText(grouped.ManifestPath,JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[legacy]}));
        check(grouped.InspectSelection([[legacy]],default).Single()=="summary","Legacy folder explicitly marked summary only");
        File.WriteAllText(grouped.ManifestPath,JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[]}));
        legacy.Sha256=new string('0',64);
        using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(grouped.RootDirectory,"pending.log")),FileAccess.Write))
            log.Write(System.Text.Encoding.UTF8.GetBytes("Prepared "+JsonSerializer.Serialize(legacy)+"\nTreeHash "+legacy.Id+" "+treeHash+"\nCompleted "+legacy.Id+"\n"));
        var recovered=grouped.ListEntries().Single();
        check(recovered.Sha256==treeHash&&grouped.InspectSelection([[recovered]],default).Single()=="verified",
            "Tree fingerprint survives journal recovery");
        grouped.RestoreEntry(recovered.Id,default,[recovered]);
        check(File.ReadAllText(Path.Combine(legacyTree,"abc.dat"))=="legacy","Recovered folder restored");
        string duplicate=JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[a,a]});
        File.WriteAllText(grouped.ManifestPath,duplicate);
        reject(()=>grouped.ListEntries(),"Duplicate manifest IDs rejected");

        // Native Win32 service status, aligned kernel VBS/HVCI structs, and System32 DLL search pinning.
        foreach(var asm in new[]{typeof(QuarantineStore).Assembly,typeof(Shell).Assembly}){
            var attr=System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute>(asm);
            check(attr!=null&&attr.Paths==System.Runtime.InteropServices.DllImportSearchPath.System32,
                "Assembly pins DllImport search path to System32 "+asm.GetName().Name);
        }
        check(Readiness.CodeIntegrityStructSize==8&&Readiness.IsolatedUserModeStructSize==16&&CleanupCore.ServiceStatusStructSize==28,
            "Native NT/Win32 struct sizes match Windows ABI");
        check(!CleanupCore.UpdateServiceActive("CleanupStudioNonExistentService_Test_999"),"Missing Windows service reports inactive");
        check(CleanupCore.UpdateServiceActive("RpcSs"),"Running Windows service reports active");
        check(CleanupCore.UpdateServiceActive(""),"Empty service name fails closed");
        check(Readiness.SecurityFromKernel(true,0x03,true,0x400u,null)==("Enabled","Enabled"),"Kernel VBS+HVCI enabled");
        check(Readiness.SecurityFromKernel(true,0x00,true,0u,1)==("Configured but inactive","Disabled"),"Kernel VBS configured but inactive");
        check(Readiness.SecurityFromKernel(true,0x00,true,0u,0)==("Disabled","Disabled"),"Kernel VBS+HVCI disabled");
        check(Readiness.SecurityFromKernel(false,0x00,true,0x400u,null)==("Unknown","Enabled"),"CI fallback detects HVCI");
        check(Readiness.SecurityFromKernel(false,0x00,false,0u,null)==("Unknown","Unknown"),"Unavailable kernel query reports unknown");
        var liveReadiness=Readiness.Check();
        check(liveReadiness.Length==6&&liveReadiness.Any(x=>x.label=="VBS"&&x.status is "Enabled" or "Disabled" or "Configured but inactive" or "Unknown"),
            "Live native Readiness.Check returns valid statuses");

        // SSD/HDD seek-penalty aware parallelism: HDD and unknown/UNC volumes stay strictly sequential (1).
        check(FileGuard.QueryVolumeSeekPenalty("")==null&&FileGuard.QueryVolumeSeekPenalty(@"\\server\share\dir")==null,
            "Non-drive paths report unknown seek penalty");
        check(DuplicateFinder.HashParallelism(root,seekPenaltyOverride:true)==1&&
            DuplicateFinder.HashParallelism(@"\\server\share\dir",seekPenaltyOverride:null)==1&&
            DuplicateFinder.HashParallelism(root,seekPenaltyOverride:false)==Math.Min(4,Math.Max(1,Environment.ProcessorCount)),
            "DuplicateFinder uses sequential I/O on HDD/unknown media and bounded parallelism on SSD");

        // 3-point partial duplicate hashing (start + middle + end) avoids full read on middle-only diffs.
        string dupDir=Directory.CreateDirectory(Path.Combine(root,"dup-middle")).FullName;
        byte[] sample=new byte[1_048_576+16];
        sample[0]=0x5A; sample[^1]=0xA5;
        string midA=Path.Combine(dupDir,"mid-a.bin"), midB=Path.Combine(dupDir,"mid-b.bin"), midC=Path.Combine(dupDir,"mid-c.bin");
        File.WriteAllBytes(midA,sample);
        File.WriteAllBytes(midC,sample);
        sample[sample.Length/2]=0xFF;
        File.WriteAllBytes(midB,sample);
        var dupScan=DuplicateFinder.Find(dupDir,default,null);
        check(dupScan.PartialHashes==3&&dupScan.FullHashes==2&&dupScan.Groups.Count==1&&
            dupScan.Groups[0].Files.Select(f=>Path.GetFileName(f.Path)).SequenceEqual(["mid-a.bin","mid-c.bin"]),
            "DuplicateFinder samples middle 64 KiB and skips full hash for middle mismatch");

        // CLI --quarantine-check read-only audit, privacy redaction, and exit codes.
        var cliVault=new QuarantineStore(Path.Combine(sandbox,"CliVaultCheck"));
        string okSrc=Path.Combine(root,"cli-ok.bin"), occSrc=Path.Combine(root,"cli-occ.bin"), badSrc=Path.Combine(root,"cli-bad.bin");
        File.WriteAllText(okSrc,"alpha");
        File.WriteAllText(occSrc,"beta");
        var okRec=cliVault.QuarantineFile(okSrc,QuarantineKind.Downloads,default);
        var occRec=cliVault.QuarantineFile(occSrc,QuarantineKind.Downloads,default);
        File.WriteAllText(occSrc,"occupied");
        string cleanJsonPath=Path.Combine(root,"quarantine-clean.json");
        check(Cli.Run(["--quarantine-check","--output",cleanJsonPath,"--silent"],quarantineOverride:cliVault)==0,
            "CLI --quarantine-check exits 0 when no unverified items");
        using(var doc=JsonDocument.Parse(File.ReadAllText(cleanJsonPath))){
            var r=doc.RootElement;
            check(r.GetProperty("mode").GetString()=="quarantine-check"&&
                r.GetProperty("groups").GetInt32()==2&&
                r.GetProperty("counts").GetProperty("verified").GetInt32()==1&&
                r.GetProperty("counts").GetProperty("occupied").GetInt32()==1&&
                r.GetProperty("counts").GetProperty("unverified").GetInt32()==0,
                "CLI --quarantine-check reports exact verified/occupied counts");
        }
        string journal=Path.Combine(cliVault.RootDirectory,"pending.log");
        File.WriteAllText(journal,"Committed\n");
        var beforeRetry=cliVault.ReadTotals();
        check(beforeRetry.Count>0&&beforeRetry.Bytes>0&&File.ReadAllText(journal)=="Committed\n","Badge reads totals without replay");
        string pendingPath=Path.Combine(root,"quarantine-pending.json");
        check(Cli.Run(["--quarantine-check","--output",pendingPath,"--silent"],quarantineOverride:cliVault)==4&&
            File.ReadAllText(pendingPath).Contains("\"pendingRecovery\":true")&&File.ReadAllText(journal)=="Committed\n",
            "CLI audit reports pending recovery without replay or removal");
        check(Cli.Run(["--quarantine-retry","--silent"],quarantineOverride:cliVault)==0,"Explicit CLI journal retry");
        check(!File.Exists(journal),"Normal vault access reconciles the journal");
        File.WriteAllText(badSrc,"gamma");
        var badRec=cliVault.QuarantineFile(badSrc,QuarantineKind.Downloads,default);
        File.WriteAllText(Path.Combine(cliVault.ItemsDirectory,badRec.Id),"tampered");
        string badJsonPath=Path.Combine(root,"quarantine-bad.json");
        check(Cli.Run(["--quarantine-check","--privacy","--output",badJsonPath,"--silent"],quarantineOverride:cliVault)==4,
            "CLI --quarantine-check exits 4 on tampered payload");
        string badJson=File.ReadAllText(badJsonPath);
        check(!badJson.Contains("cli-bad.bin")&&!badJson.Contains(okRec.Id)&&badJson.Contains("\"unverified\":1")&&
            cliVault.ListEntries(true).Length==3,
            "CLI --quarantine-check --privacy masks paths/IDs and never mutates store");
        check(Cli.Run(["--quarantine-check","--scan-json","--silent"],quarantineOverride:cliVault)==2&&
            Cli.Run(["--quarantine-check","--bogus","--silent"],quarantineOverride:cliVault)==2,
            "CLI --quarantine-check rejects conflicting or unknown flags");

        File.Delete(Path.Combine(cliVault.ItemsDirectory,badRec.Id));
        string missingPath=Path.Combine(root,"quarantine-missing.json");
        check(Cli.Run(["--quarantine-check","--output",missingPath,"--silent"],quarantineOverride:cliVault)==4&&
            File.ReadAllText(missingPath).Contains("\"unverified\":1"),"CLI audit includes missing payloads");

        // Cross-volume copy cancellation deletes the open preallocated handle cleanly with zero orphan files.
        var cancelVault=new QuarantineStore(Path.Combine(sandbox,"CancelCrossVolVault"));
        string bigSrc=Path.Combine(root,"cancel-crossvol.bin");
        byte[] bigBytes=new byte[1_048_576];
        new Random(42).NextBytes(bigBytes);
        File.WriteAllBytes(bigSrc,bigBytes);
        using(var cts=new System.Threading.CancellationTokenSource()){
            bool cancelled=false;
            try{
                cancelVault.QuarantineFile(bigSrc,QuarantineKind.Downloads,cts.Token,forceCrossVolume:true,
                    onBytesProgress:(copied,_)=>{if(copied>0)cts.Cancel();});
            }catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&File.Exists(bigSrc)&&File.ReadAllBytes(bigSrc).SequenceEqual(bigBytes)&&
                (!Directory.Exists(cancelVault.ItemsDirectory)||Directory.GetFiles(cancelVault.ItemsDirectory).Length==0)&&
                cancelVault.ListEntries().Length==0,
                "Cancelled cross-volume quarantine preserves source and leaves zero preallocated orphan files");
        }
    }
}
