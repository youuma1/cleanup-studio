using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintTwentyOneTests {
    internal static void Run(Action<bool,string> check){
        var temp=Directory.CreateTempSubdirectory("CleanupS21-Test-");
        try{
            string local=temp.FullName, directory=AppSettings.AppDataDirectory(local);
            FileGuard.CreateSettingsDirectory(directory);
            var now=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc);
            string path=Path.Combine(directory,"audit-log.json");
            var log=new AuditLogStore(local);
            string[] keys=[AuditLogStore.Link("vault","a"),AuditLogStore.Link("vault","b")];
            var live=new AuditEntry{Id=Guid.NewGuid().ToString("N"),Kind="cleanup",Status="ok",Utc=now.AddDays(-365).ToString("O"),Reversible=true,UndoKeys=keys};
            foreach(string kind in new[]{"update-check","system-update","uninstall","purge","close","migration"}){
                foreach(int age in new[]{89,90,91,179,180,181}){
                    var row=new AuditEntry{Id=Guid.NewGuid().ToString("N"),Kind=kind,Status="ok",Utc=now.AddDays(-age).ToString("O")};
                    check(AuditLogStore.CanPrune(row,now.AddDays(-90))==(age>90),"Retention 90d "+kind+" "+age);
                    check(AuditLogStore.CanPrune(row,now.AddDays(-180))==(age>180),"Retention 180d "+kind+" "+age);
                }
            }
            var completed=new AuditEntry{Id=Guid.NewGuid().ToString("N"),Kind="update-check",Status="ok",Utc=now.AddDays(-200).ToString("O")};
            var backup=new AuditEntry{Id=Guid.NewGuid().ToString("N"),Kind="registry",Status="ok",Utc=live.Utc};
            File.WriteAllText(path,JsonSerializer.Serialize(new[]{live,completed,backup}));
            check(log.Prune(90,new HashSet<string>{live.Id,completed.Id,backup.Id},now)==1,"Manual trim removes only confirmed completed events");
            var remaining=log.Load(true);
            check(remaining.Length==2&&AuditLogStore.Links(remaining.Single(x=>x.Id==live.Id)).SequenceEqual(keys),"Legacy and grouped rollback rows survive trim");
            check(AuditLogStore.TimelineExport(remaining,"","",0,"json",now)==AuditLogStore.TimelineExport(log.Load(true),"","",0,"json",now),"Timeline and CLI use the same filtered projection after prune");
            var groupA=new QuarantineEntry{Id="fixture-a",GroupId="a"};
            check(keys[0]==Shell.TimelineLink(new("vault","fixture-a","Fixture",now,Members:[groupA])),"Grouped link resolves by stable group identity");
            check(keys[0]==Shell.TimelineLink(new("vault","fixture-a2","Fixture",now,Members:[new QuarantineEntry{Id="fixture-a2",GroupId="a"}])),"Partial restoration retains group identity");
            check(keys[1]!=Shell.TimelineLink(new("vault","fixture-a2","Fixture",now,Members:[groupA])),"Removed group key cannot match a remaining group");
            var random=new Random(2101);
            for(int i=0;i<256;i++){
                string secret="CANARY\u202e"+random.Next();
                var input=new AuditEntry{Kind=secret,Status=secret,UndoKeys=[secret],UndoKey=secret,Utc=live.Utc};
                if(AuditLogStore.CanPrune(input,now)||AuditLogStore.Links(input).Length!=0)throw new InvalidDataException();
            }
            check(true,"Unsafe and unknown audit links fail closed across 256 seeded inputs");
            var editor=new Exclusions(local,local);
            var preferences=new AppSettings.SettingsData();
            RpcContractTests.Verify("Settings","Settings",Shell.SettingsWire(preferences,editor,"Unavailable",null,false),true);
            check(true,"Settings response matches UI field names and types");
            RpcContractTests.Verify("Tweaks","ExecuteResult",Shell.TweakResultWire(1,[new("hidden","ok")]));
            check(true,"Tweaks execution response matches UI");
            RpcContractTests.Verify("Tools","Entry",Shell.VaultWire(Guid.NewGuid(),new(){OriginalPath="Fixture",Kind="Downloads"},
                new QuarantineSummary{Count=1,OldestUtc=now.ToString("O"),TotalBytes=123,Files=1},false,false,false));
            check(true,"Quarantine entry matches Tools UI");
            string missing=Path.Combine(local,"gone");
            File.WriteAllText(Path.Combine(directory,"venv-roots.json"),JsonSerializer.Serialize(new[]{missing}));
            File.WriteAllText(Path.Combine(directory,"github-tracked.json"),"""[{"Repo":"sample/valid"},{"Repo":"invalid"}]""");
            var payload=new SettingsBackup.Payload(1,"",false,"Dark","en",false,false,"Basic",[],30,15,false,false,[],[],[],new(),[]);
            SettingsBackup.Payload Export(bool privacy)=>SettingsBackup.ParseAndValidate(SettingsBackup.Serialize(payload with{
                VenvRoots=StoredReferences.ExportRoots(directory),
                GitHubReleases=UpdateProviderCatalog.LoadTrackedRepos(local).Select(row=>row.Repo).ToArray()
            },privacy));
            check(Export(false).VenvRoots.SequenceEqual([missing]),"Backup serializes the live venv reference store");
            check(Export(true).VenvRoots.Length==0,"Private backup omits venv paths");
            check(StoredReferences.Remove(directory,StoredReferences.Inspect(directory,"venv").Single()),"Delete vanished venv reference");
            check(StoredReferences.Remove(directory,StoredReferences.Inspect(directory,"github").Single()),"Delete malformed GitHub reference");
            var diagnostic=SelfDiagnostics.Inspect(directory,now,default);
            check(Export(false).VenvRoots.Length==0&&diagnostic.Single(x=>x.Key=="venv").Count==0,"Venv removal immediately updates backup and diagnostics");
            check(Export(false).GitHubReleases.SequenceEqual(["sample/valid"])&&diagnostic.Single(x=>x.Key=="github").Count==0,"GitHub removal leaves only valid repositories in both stores");
        }finally{temp.Delete(true);}
    }
}
