using CleanupStudio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class SprintElevenTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"sprint11")).FullName;

        // 1. Disk X-Ray folder growth trends (GB/week + shortSpan caveat)
        {
            var t0=new DateTime(2026,12,20,0,0,0,DateTimeKind.Utc);
            var t1Short=t0.AddHours(12);
            var t1Long=t0.AddDays(7);
            var grown=new[]{
                new StorageChangeEntry(@"C:\Work\Cache","Cache",5_000_000_000L,1_000_000_000L,4_000_000_000L,"grown"),
                new StorageChangeEntry(@"C:\Work\Logs","Logs",2_000_000_000L,1_000_000_000L,1_000_000_000L,"grown")
            };
            var repShort=new StorageChangeReport("ready","last",["last"],@"C:\Work",t1Short,t0,7_000_000_000L,2_000_000_000L,5_000_000_000L,null,0,0,0,grown,[],[]);
            var repLong=repShort with {LatestUtc=t1Long};
            var trShort=StorageChanges.ComputeGrowthTrends(repShort);
            var trLong=StorageChanges.ComputeGrowthTrends(repLong);
            check(trShort.Length==2&&trShort[0].Name=="Cache"&&trShort[0].ShortSpan&&trLong[0].ShortSpan==false&&trLong[0].BytesPerWeek==4_000_000_000L,
                "Sprint11: StorageChanges.ComputeGrowthTrends computes weekly rate and flags short spans (<3d)");
        }

        // 2. Personal space-saved summary from local audit log
        {
            var now=new DateTime(2026,12,31,12,0,0,DateTimeKind.Utc);
            var entries=new[]{
                new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.AddDays(-5).ToString("O"),Kind="cleanup",Bytes=2_000_000_000L,Status="Completed"},
                new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.AddDays(-45).ToString("O"),Kind="ai-quarantine",Bytes=5_000_000_000L,Status="Completed"},
                new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.AddDays(-2).ToString("O"),Kind="cleanup",Bytes=9_000_000_000L,Status="Failed"},
                new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.AddDays(-1).ToString("O"),Kind="restore",Bytes=1_000_000_000L,Status="Completed"}
            };
            var sum=AuditLogStore.SummarizeSavings(entries,now);
            RpcContractTests.Verify("Hub","SavingsSummary",sum);
            check(sum.TotalBytes==7_000_000_000L&&sum.Last30DaysBytes==2_000_000_000L&&sum.TotalActions==2&&sum.Last30DaysActions==1,
                "Sprint11: AuditLogStore.SummarizeSavings excludes failed/restore entries and splits 30d vs all-time");
        }

        // 3. Startup duplicate target detection
        {
            var items=new List<StartupItem>{
                new(){Name="App Run",Source=StartupSource.HkcuRun,ResolvedPath=@"C:\Tools\Helper\helper.exe"},
                new(){Name="App Task",Source=StartupSource.ScheduledTask,ResolvedPath=@"c:\tools\helper\helper.exe"},
                new(){Name="Unique App",Source=StartupSource.UserStartupFolder,ResolvedPath=@"C:\Tools\Other\other.exe"}
            };
            StartupManager.MarkDuplicateTargets(items);
            check(items[0].DuplicateTarget&&items[1].DuplicateTarget&&!items[2].DuplicateTarget,
                "Sprint11: StartupManager.MarkDuplicateTargets flags duplicate executable targets across sources");
        }

        // 4. InstalledAppsManager read-only ARP health audit
        {
            var appBad=new InstalledAppEntry{
                DisplayName="GhostApp",
                InstallLocation=@"C:\Tools\MissingApp",
                UninstallString="\"C:\\Tools\\MissingApp\\unins000.exe\""
            };
            var appGood=new InstalledAppEntry{
                DisplayName="GoodApp",
                InstallLocation=@"C:\Tools\LiveApp",
                UninstallString="\"C:\\Tools\\LiveApp\\unins000.exe\""
            };
            var hBad=InstalledAppsManager.AuditEntryHealth(appBad,_=>false,_=>false);
            var hGood=InstalledAppsManager.AuditEntryHealth(appGood,_=>true,_=>true);
            check(hBad.MissingLocation&&hBad.BrokenUninstall&&!hGood.MissingLocation&&!hGood.BrokenUninstall,
                "Sprint11: InstalledAppsManager.AuditEntryHealth flags missing InstallLocation and broken UninstallString");
        }

        // 5. Expanded RPC contracts (VenvScanResult, ModelfileMeta, DeadAssociation, new Rpc.Parse methods)
        {
            string proj=Directory.CreateDirectory(Path.Combine(work,"proj")).FullName;
            string venv=Directory.CreateDirectory(Path.Combine(proj,".venv")).FullName;
            File.WriteAllText(Path.Combine(venv,"pyvenv.cfg"),"version = 3.12.8\n");
            File.WriteAllBytes(Path.Combine(venv,"a.bin"),new byte[128]);
            var venvRes=PathAndVenvInspector.ScanPythonEnvs([work],default,privacy:true);
            RpcContractTests.Verify("Space","VenvScanResult",new{
                totalBytes=venvRes.TotalBytes,skipped=venvRes.Skipped,
                items=venvRes.Items.Select(item=>Shell.VenvScanRow(Guid.NewGuid(),item,"private",true)).ToArray()
            });

            var mf=OllamaModelfile.ParseParamsJson("{\"num_ctx\":8192,\"temperature\":0.6,\"stop\":[\"<|end|>\"]}",42,32768);
            RpcContractTests.Verify("AiRadar","ModelfileMeta",mf);

            var da=Shell.AssociationRow(Guid.NewGuid(),new("url-protocol","test-proto",@"Software\Classes\test-proto",@"C:\Tools\x.exe"),false);
            RpcContractTests.Verify("Hub","DeadAssociation",da);

            check(Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"hub.deadAssociations\",\"params\":{}}").Method=="hub.deadAssociations"&&
                  Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"hub.savings\",\"params\":{}}").Method=="hub.savings"&&
                  Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"dev.venvScan\",\"params\":{}}").Method=="dev.venvScan"&&
                  Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"settings.backup.export\",\"params\":{\"privacy\":true}}").Method=="settings.backup.export"&&
                  Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"settings.backup.preview\",\"params\":{}}").Method=="settings.backup.preview"&&
                  Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"settings.backup.apply\",\"params\":{\"token\":\"11111111-2222-3333-4444-555555555555\"}}").Method=="settings.backup.apply",
                "Sprint11: Rpc.Parse accepts all new Sprint 11 methods");
            reject(()=>Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"settings.backup.apply\",\"params\":{\"token\":\"00000000-0000-0000-0000-000000000000\"}}"),
                "Sprint11: Rpc.Parse rejects empty Guid token for settings.backup.apply");
        }

        // 6. CLI parity (--venv-scan-json --privacy & --settings-validate) + Canary audit
        {
            string projCanary=Directory.CreateDirectory(Path.Combine(work,"CanaryUser99-repo")).FullName;
            string venvDir=Directory.CreateDirectory(Path.Combine(projCanary,".venv")).FullName;
            File.WriteAllText(Path.Combine(venvDir,"pyvenv.cfg"),"version = 3.12.9\n");
            File.WriteAllBytes(Path.Combine(venvDir,"x.bin"),new byte[64]);
            string outFile=Path.Combine(work,"venv-out.json");
            int rcVenv=Cli.Run(["--venv-scan-json",work,"--privacy","--output",outFile,"--silent"]);
            string venvJson=File.ReadAllText(outFile);
            check(rcVenv==0&&venvJson.Contains("3.12.9",StringComparison.Ordinal),
                "Sprint11: CLI --venv-scan-json --privacy exports valid JSON and exits 0");

            string validCfg=Path.Combine(work,"valid-settings.json");
            var payload=new SettingsBackup.Payload(1,"",true,"Dark","en",false,true,"Basic",[[],[],[],[]],30,15,false,false,[],[],[],new Dictionary<string,string>(),["owner/repo"]);
            File.WriteAllText(validCfg,SettingsBackup.Serialize(payload,privacy:true));
            int rcOk=Cli.Run(["--settings-validate",validCfg,"--json","--silent"]);
            string secretCfg=Path.Combine(work,"secret-settings.json");
            File.WriteAllText(secretCfg,File.ReadAllText(validCfg).Replace("owner/repo","https://alice:ghp_1234567890abcdef@github.com/org/repo"));
            int rcBad=Cli.Run(["--settings-validate",secretCfg,"--json","--silent"]);
            check(rcOk==0&&rcBad==2,
                "Sprint11: CLI --settings-validate accepts clean backup (exit 0) and rejects Git URL secret canary (exit 2)");
        }
    }
}
