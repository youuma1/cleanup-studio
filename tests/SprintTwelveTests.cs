using CleanupStudio;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

internal static class SprintTwelveTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"sprint12")).FullName;

        // 1. Optional quarantine of unlinked .venv (TOCTOU, linked-project, running-python guards)
        {
            var store=new QuarantineStore(Path.Combine(work,"vault"));
            FileGuard.CreateSettingsDirectory(store.RootDirectory);

            string linkedProj=Directory.CreateDirectory(Path.Combine(work,"linked-proj")).FullName;
            File.WriteAllText(Path.Combine(linkedProj,"pyproject.toml"),"[project]\nname='a'\n");
            string linkedVenv=Directory.CreateDirectory(Path.Combine(linkedProj,".venv")).FullName;
            File.WriteAllText(Path.Combine(linkedVenv,"pyvenv.cfg"),"version = 3.12.7\n");
            var resLinked=PathAndVenvInspector.QuarantineUnlinkedEnv(linkedVenv,store);
            check(!resLinked.Moved&&resLinked.Reason=="linked-project",
                "Sprint12: venv quarantine refuses linked project environment");

            string orphanProj=Directory.CreateDirectory(Path.Combine(work,"orphan-proj")).FullName;
            string orphanVenv=Directory.CreateDirectory(Path.Combine(orphanProj,".venv")).FullName;
            File.WriteAllText(Path.Combine(orphanVenv,"pyvenv.cfg"),"version = 3.12.7\n");
            File.WriteAllBytes(Path.Combine(orphanVenv,"pkg.bin"),new byte[512]);
            var resRunning=PathAndVenvInspector.QuarantineUnlinkedEnv(orphanVenv,store,isPythonRunningUnder:_=>true);
            check(!resRunning.Moved&&resRunning.Reason=="python-running",
                "Sprint12: venv quarantine refuses when python.exe is active inside env");

            var resOk=PathAndVenvInspector.QuarantineUnlinkedEnv(orphanVenv,store,isPythonRunningUnder:_=>false);
            check(resOk.Moved&&resOk.Files==2&&resOk.Bytes>=512&&!Directory.Exists(orphanVenv),
                "Sprint12: venv quarantine moves unlinked .venv safely into QuarantineStore");
        }

        // 2. Verified UTF-16 .reg backup + SHA-256 roundtrip for dead HKCU\Software\Classes (strictly mocked)
        {
            string bdir=Path.Combine(work,"reg-backups");
            var entry=new DeadAssociationEntry("url-protocol","oldapp-proto",@"Software\Classes\oldapp-proto",@"C:\Tools\OldApp\oldapp.exe");
            bool deleted=false;
            var resStale=LeftoverScanner.RemoveDeadAssociationWithBackup(entry,bdir,_=>(true,"\"C:\\Tools\\Other\\other.exe\" \"%1\"",true),_=>deleted=true);
            check(!resStale.Removed&&resStale.Reason=="stale-changed"&&!deleted,
                "Sprint12: dead association removal refuses when registry command changed since scan");

            var resOk=LeftoverScanner.RemoveDeadAssociationWithBackup(entry,bdir,_=>(true,"\"C:\\Tools\\OldApp\\oldapp.exe\" \"%1\"",true),_=>deleted=true);
            check(resOk.Removed&&deleted&&!string.IsNullOrEmpty(resOk.BackupPath)&&File.Exists(resOk.BackupPath)&&
                  LeftoverScanner.VerifyAssociationRegBackup(File.ReadAllText(resOk.BackupPath,System.Text.Encoding.Unicode),entry.SubKey,resOk.Sha256),
                "Sprint12: dead association removal writes SHA-256 verified UTF-16 .reg backup before delete");

            var prot=new DeadAssociationEntry("open-with","AppX123",@"Software\Classes\AppX123",@"C:\Tools\x.exe");
            var resProt=LeftoverScanner.RemoveDeadAssociationWithBackup(prot,bdir,_=>(true,"\"C:\\Tools\\x.exe\"",false),_=>{});
            check(!resProt.Removed&&resProt.Reason=="protected-key",
                "Sprint12: dead association removal refuses AppX / protected keys");
        }

        // 3. Anti-FP Startup duplicate detection (same EXE + different args vs exact duplicate)
        {
            var items=new List<StartupItem>{
                new(){Name="Agent Tray",Source=StartupSource.HkcuRun,ResolvedPath=@"C:\Tools\Agent\agent.exe",Command="\"C:\\Tools\\Agent\\agent.exe\" --tray"},
                new(){Name="Agent Bg",Source=StartupSource.ScheduledTask,ResolvedPath=@"C:\Tools\Agent\agent.exe",Command="\"C:\\Tools\\Agent\\agent.exe\" --background"},
                new(){Name="Sync A",Source=StartupSource.HkcuRun,ResolvedPath=@"C:\Tools\Sync\sync.exe",Command="\"C:\\Tools\\Sync\\sync.exe\"   --SILENT"},
                new(){Name="Sync B",Source=StartupSource.UserStartupFolder,ResolvedPath=@"c:\tools\sync\sync.exe",Command="C:\\Tools\\Sync\\sync.exe --silent"}
            };
            StartupManager.MarkDuplicateTargets(items);
            check(!items[0].DuplicateTarget&&items[0].DuplicateKind=="same-exe-diff-args"&&
                  !items[1].DuplicateTarget&&items[1].DuplicateKind=="same-exe-diff-args"&&
                  items[2].DuplicateTarget&&items[2].DuplicateKind=="exact"&&
                  items[3].DuplicateTarget&&items[3].DuplicateKind=="exact",
                "Sprint12: Startup duplicate audit separates exact duplicates from same-EXE-different-args");
        }

        // 4. Anti-FP ARP BrokenUninstall (MsiExec, rundll32, ms-settings never flagged)
        {
            var msi=new InstalledAppEntry{DisplayName="MsiApp",UninstallString="MsiExec.exe /X{11111111-2222-3333-4444-555555555555}"};
            var msiI=new InstalledAppEntry{DisplayName="MsiApp2",UninstallString="msiexec /I{11111111-2222-3333-4444-555555555555}"};
            var rdll=new InstalledAppEntry{DisplayName="DllApp",UninstallString="rundll32.exe setupapi.dll,InstallHinfSection"};
            var storeApp=new InstalledAppEntry{DisplayName="StoreApp",UninstallString="ms-settings:appsfeatures"};
            check(!InstalledAppsManager.AuditEntryHealth(msi,_=>false,_=>false).BrokenUninstall&&
                  !InstalledAppsManager.AuditEntryHealth(msiI,_=>false,_=>false).BrokenUninstall&&
                  !InstalledAppsManager.AuditEntryHealth(rdll,_=>false,_=>false).BrokenUninstall&&
                  !InstalledAppsManager.AuditEntryHealth(storeApp,_=>false,_=>false).BrokenUninstall,
                "Sprint12: ARP audit never flags MsiExec, rundll32 or ms-settings as broken uninstallers");
        }

        // 5. Read-only Network/hosts/proxy diagnostics + secret stripping + RPC contract
        {
            string hostsContent="\uFEFF# comment\n127.0.0.1 localhost app.local\n::1 localhost\nbad_ip_token example.com\n10.0.0.1\n";
            var hs=NetworkDiagnostics.ParseHosts(hostsContent,hostsContent.Length);
            check(hs.Exists&&hs.ActiveEntries==3&&hs.CommentLines==1&&hs.AnomalyCount==2&&!hs.Truncated,
                "Sprint12: hosts parser handles BOM, IPv4/IPv6, comments and syntax anomalies");

            var px=NetworkDiagnostics.InspectProxy(
                name=>name=="HTTPS_PROXY"?"http://alice:ghp_1234567890abcdef@proxy.internal:8080":null,
                key=>key=="ProxyEnable"?1:null);
            string pxJson=JsonSerializer.Serialize(px);
            check(px.EnvProxySet&&px.WinInetEnabled&&px.CredentialsDetected&&
                  !pxJson.Contains("ghp_1234567890abcdef",StringComparison.Ordinal)&&
                  !pxJson.Contains("proxy.internal",StringComparison.Ordinal),
                "Sprint12: Proxy inspector flags overrides & credentials without leaking URLs or tokens");

            var netRep=new NetworkDiagnostics.NetworkReport(hs,px,"Manual guidance");
            RpcContractTests.Verify("Hub","NetworkReport",netRep);
        }

        // 6. Broken Scheduled Task script detection behind wrappers
        {
            var r1=StartupManager.InspectWrapperScriptTarget("powershell.exe -NoProfile -File \"C:\\Tools\\Scripts\\missing.ps1\"",_=>false);
            var r2=StartupManager.InspectWrapperScriptTarget("wscript.exe C:\\Tools\\Scripts\\live.vbs",p=>p.EndsWith("live.vbs",StringComparison.OrdinalIgnoreCase));
            var r3=StartupManager.InspectWrapperScriptTarget("\"C:\\Tools\\App\\app.exe\" --tray",_=>false);
            check(r1.HasScriptArg&&r1.ScriptMissing&&r2.HasScriptArg&&!r2.ScriptMissing&&!r3.HasScriptArg,
                "Sprint12: Wrapper script audit detects missing script behind powershell.exe/wscript.exe");
        }

        // 7. SupportBundleDiff (valid diff + zip-slip rejection)
        {
            string zipA=Path.Combine(work,"bundle-a.zip"),zipB=Path.Combine(work,"bundle-b.zip"),zipEvil=Path.Combine(work,"bundle-evil.zip");
            var hA=SystemHealth.Inspect(default,false,(_, _)=>null);
            var hB=hA with {PowerPlan="High performance"};
            var dA=new SupportDiagnostics.Report("2.4.0","Portable","Portable","Win","x64","x64",[]);
            SupportBundle.WriteZip(zipA,new SupportBundle.Inputs("2.4.0","Portable",true,new AppSettings.SettingsData{ThemeMode="Dark"},dA,hA,[],1,0));
            SupportBundle.WriteZip(zipB,new SupportBundle.Inputs("2.4.0","Portable",true,new AppSettings.SettingsData{ThemeMode="Light"},dA,hB,[],2,0));
            var diff=SupportBundleDiff.Compare(zipA,zipB);
            check(diff.SummaryChanged&&diff.Changes.Any(c=>c.Section=="settings-redacted.json"&&c.Key=="theme"&&c.Before=="Dark"&&c.After=="Light"),
                "Sprint12: SupportBundleDiff compares two bundles and reports changed fields");

            using(var za=ZipFile.Open(zipEvil,ZipArchiveMode.Create)){
                var e=za.CreateEntry("../evil.txt");
                using var sw=new StreamWriter(e.Open());sw.Write("boom");
            }
            reject(()=>SupportBundleDiff.Compare(zipEvil,zipB),
                "Sprint12: SupportBundleDiff rejects zip-slip traversal entries");
        }

        // 8. Unified Tabular CLI Contract Matrix (exit codes & privacy)
        {
            string validCfg=Path.Combine(work,"cli-cfg.json");
            File.WriteAllText(validCfg,SettingsBackup.Serialize(new SettingsBackup.Payload(1,"",true,"Dark","en",false,true,"Basic",[[],[],[],[]],30,15,false,false,[],[],[],new Dictionary<string,string>(),[]),true));
            string outPath=Path.Combine(work,"cli-path-audit.json");
            string bundleA=Path.Combine(work,"bundle-a.zip"),bundleB=Path.Combine(work,"bundle-b.zip");
            var matrix=new (string[] Args,int Expected)[]{
                (["--help"],0),
                (["--version"],0),
                (["--path-audit-json","--privacy","--output",outPath,"--silent"],0),
                (["--venv-scan-json",work,"--privacy","--silent"],0),
                (["--settings-validate",validCfg,"--json","--silent"],0),
                (["--support-diff",bundleA,bundleB,"--json","--silent"],0),
                (["--support-diff",bundleA],2),
                (["--settings-validate",Path.Combine(work,"missing.json"),"--silent"],2)
            };
            bool allOk=true;
            foreach(var (args,expected) in matrix){
                int rc=Cli.Run(args);
                if(rc!=expected){allOk=false;break;}
            }
            check(allOk&&File.Exists(outPath),
                "Sprint12: Tabular CLI contract matrix verifies exit codes 0/2 across read-only commands");
            var safeLocal=Path.Combine(work,"self-check");
            var input=new Cli.Inputs(work,safeLocal,work,null,null);
            foreach(var (args,expected) in new (string[],int)[]{
                (["--self-check","--json","--privacy","--silent"],0),
                (["--self-check","--privacy","--privacy"],2),
                (["--self-check","--clean-caches"],2)
            })check(Cli.Run(args,inputs:input)==expected,"CLI self-check validates aggregate-only mode");
        }

        // 9. 200-iteration seeded fuzzing across new Sprint 12 parsers
        {
            var rng=new Random(20261212);
            const string alpha="abc1234567890.:#%\"'\\/-_ \t\r\n@?=";
            string Rand(int max){int n=rng.Next(0,max+1);var c=new char[n];for(int i=0;i<n;i++)c[i]=alpha[rng.Next(alpha.Length)];return new string(c);}
            for(int i=0;i<200;i++){
                string s=Rand(160);
                _ = NetworkDiagnostics.ParseHosts(s,s.Length);
                _ = StartupManager.NormalizeStartupArgs(s,@"C:\Tools\a.exe");
                _ = StartupManager.InspectWrapperScriptTarget(s,_=>false);
                _ = InstalledAppsManager.AuditEntryHealth(new InstalledAppEntry{InstallLocation=s,UninstallString=s},_=>false,_=>false);
            }
            check(true,"Sprint12: 200-iteration seeded fuzzing across Sprint 12 parsers completed cleanly");
        }
    }
}
