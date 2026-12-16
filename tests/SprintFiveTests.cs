using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using CleanupStudio;

internal static class SprintFiveTests {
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
    }
}
