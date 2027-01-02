using CleanupStudio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class SprintThirteenTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"sprint13")).FullName;

        // 1. Deep .venv quarantine: Lib\site-packages, Scripts\python.exe, Read-Only file, Cyrillic/spaces, long path >= 260, and restore
        {
            var store=new QuarantineStore(Path.Combine(work,"vault"));
            FileGuard.CreateSettingsDirectory(store.RootDirectory);
            string envRoot=Directory.CreateDirectory(Path.Combine(work,"Проект Тест","old-env")).FullName;
            string scriptsDir=Directory.CreateDirectory(Path.Combine(envRoot,"Scripts")).FullName;
            string deepSite=Directory.CreateDirectory(FileGuard.NativePath(Path.Combine(
                envRoot,"Lib","site-packages",new string('a',60),new string('b',60),new string('c',60)))).FullName;
            string pyCfg=Path.Combine(envRoot,"pyvenv.cfg");
            string pyExe=Path.Combine(scriptsDir,"python.exe");
            string roFile=Path.Combine(deepSite,"readonly-metadata.dist-info");
            File.WriteAllText(pyCfg,"version = 3.12.8\n");
            File.WriteAllBytes(pyExe,new byte[256]);
            File.WriteAllBytes(FileGuard.NativePath(roFile),new byte[512]);
            File.SetAttributes(FileGuard.NativePath(roFile),FileAttributes.ReadOnly);
            check(roFile.Length>=260,"Sprint13: deep .venv fixture exercises >=260 char long path");

            var moved=PathAndVenvInspector.QuarantineUnlinkedEnv(envRoot,store,isPythonRunningUnder:_=>false);
            check(moved.Moved&&moved.Files==3&&moved.Bytes>=768&&!string.IsNullOrEmpty(moved.GroupId)&&!Directory.Exists(FileGuard.NativePath(envRoot)),
                "Sprint13: deep .venv quarantine handles Read-Only, Cyrillic/spaces and >=260 long paths cleanly");

            // Verify 1-click atomic restore of the entire GroupId
            var entries=store.ListEntries(out _).Where(e=>e.GroupId==moved.GroupId).ToArray();
            check(entries.Length==3,"Sprint13: all 3 deep .venv files recorded under single GroupId in QuarantineStore");
            store.RestoreEntry(entries[0].Id,default);
            check(File.Exists(pyCfg)&&File.Exists(pyExe)&&File.Exists(FileGuard.NativePath(roFile))&&
                  store.ListEntries(out _).All(e=>e.GroupId!=moved.GroupId),
                "Sprint13: single RestoreEntry restores entire .venv GroupId including >=260 long path");
            File.SetAttributes(FileGuard.NativePath(roFile),FileAttributes.Normal);

            // Junction inside .venv must refuse with incomplete-scan (reparse skipped)
            string jEnv=Directory.CreateDirectory(Path.Combine(work,"junction-env")).FullName;
            File.WriteAllText(Path.Combine(jEnv,"pyvenv.cfg"),"version = 3.12.8\n");
            string outside=Directory.CreateDirectory(Path.Combine(work,"outside-target")).FullName;
            File.WriteAllText(Path.Combine(outside,"secret.txt"),"keep");
            string jLink=Path.Combine(jEnv,"link-out");
            FileGuard.CreateJunction(jLink,outside);
            var jRes=PathAndVenvInspector.QuarantineUnlinkedEnv(jEnv,store,isPythonRunningUnder:_=>false);
            check(!jRes.Moved&&jRes.Reason=="incomplete-scan"&&File.Exists(Path.Combine(outside,"secret.txt")),
                "Sprint13: .venv quarantine refuses when a junction/reparse exists inside env and preserves target");
            FileGuard.DeleteJunction(jLink);
        }

        // 2. SupportBundleDiff 2.0 (sources.json + recent-audit.json count delta)
        {
            string zA=Path.Combine(work,"s13-a.zip"),zB=Path.Combine(work,"s13-b.zip");
            var h=SystemHealth.Inspect(default,false,(_,_)=>null);
            var dA=new SupportDiagnostics.Report("2.4.0","Portable","Portable","Win","x64","x64",[new("WinGet","Found","","")]);
            var dB=new SupportDiagnostics.Report("2.4.0","Portable","Portable","Win","x64","x64",[new("WinGet","TimedOut","timeout",""),new("uv","Found","","")]);
            var audA=new[]{new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc="2026-12-29T00:00:00.0000000Z",Kind="cleanup",Count=1,Bytes=100,Status="Completed",Detail="CANARY_FREE_TEXT_A"}};
            var audB=new[]{audA[0],new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc="2026-12-30T00:00:00.0000000Z",Kind="cleanup",Count=2,Bytes=200,Status="Completed",Detail="CANARY_FREE_TEXT_B"}};
            SupportBundle.WriteZip(zA,new SupportBundle.Inputs("2.4.0","Portable",true,new AppSettings.SettingsData(),dA,h,audA,0,0));
            SupportBundle.WriteZip(zB,new SupportBundle.Inputs("2.4.0","Portable",true,new AppSettings.SettingsData(),dB,h,audB,0,0));
            var diff=SupportBundleDiff.Compare(zA,zB);
            string diffJson=JsonSerializer.Serialize(diff);
            check(diff.SourceChanges.Length==2&&diff.AuditCountDelta==1&&
                  diff.SourceChanges.Any(c=>c.Key=="WinGet"&&c.Before=="Found"&&c.After.StartsWith("TimedOut",StringComparison.Ordinal))&&
                  !diffJson.Contains("CANARY_FREE_TEXT",StringComparison.Ordinal),
                "Sprint13: SupportBundleDiff 2.0 diffs sources.json and audit count delta without leaking free text");
        }

        // 3. NetworkDiagnostics (PAC scheme without URL/query leak, duplicate hosts, hosts.ics, IPv6 zone ID)
        {
            string hDir=Directory.CreateDirectory(Path.Combine(work,"etc")).FullName;
            string hFile=Path.Combine(hDir,"hosts");
            File.WriteAllText(hFile,"127.0.0.1 localhost\n127.0.0.1 localhost app.local\nfe80::1%12 link.local\n");
            File.WriteAllText(Path.Combine(hDir,"hosts.ics"),"192.168.137.1 host.mshome.net\n");
            var rep=NetworkDiagnostics.Inspect(
                hostsPathOverride:hFile,
                envReader:_=>null,
                winInetReader:k=>k=="AutoConfigURL"?"https://pac.corp.test/proxy.pac?token=PAC_SECRET_99":null);
            string netJson=JsonSerializer.Serialize(rep);
            var contractRep=NetworkDiagnostics.Inspect(
                hostsPathOverride:hFile,
                envReader:n=>n=="HTTP_PROXY"?"http://proxy.invalid:8080":null,
                winInetReader:k=>k=="AutoConfigURL"?"https://pac.corp.test/proxy.pac":null);
            RpcContractTests.Verify("Hub","NetworkReport",contractRep);
            check(rep.Hosts.ActiveEntries==4&&rep.Hosts.DuplicateHosts==1&&rep.Hosts.HostsIcsExists&&
                  rep.Proxy.WinInetAutoConfig&&rep.Proxy.WinInetAutoConfigScheme=="https"&&rep.Proxy.CredentialsDetected&&
                  !netJson.Contains("PAC_SECRET_99",StringComparison.Ordinal)&&!netJson.Contains("pac.corp.test",StringComparison.Ordinal),
                "Sprint13: NetworkDiagnostics detects duplicate hosts, hosts.ics, IPv6 zone ID and PAC scheme without leaking URL/token");
        }

        // 4. InspectWrapperScriptTarget (-EncodedCommand opaque, UNC skipped, WorkingDirectory relative script)
        {
            var enc=StartupManager.InspectWrapperScriptTarget("powershell.exe -NoProfile -EncodedCommand SQBFAFgA",_=>false);
            var unc=StartupManager.InspectWrapperScriptTarget("cmd.exe /c call \\\\server\\share\\run.bat",_=>false);
            var rel=StartupManager.InspectWrapperScriptTarget("powershell.exe -ExecutionPolicy Bypass -File scripts\\sync.ps1",_=>false,workingDirectory:@"C:\Tools\MyJob");
            check(enc.HasScriptArg&&enc.IsOpaqueEncoded&&!enc.ScriptMissing&&
                  unc.HasScriptArg&&unc.IsUncSkipped&&!unc.ScriptMissing&&
                  rel.HasScriptArg&&rel.ScriptMissing&&rel.ScriptPath.EndsWith(@"MyJob\scripts\sync.ps1",StringComparison.OrdinalIgnoreCase),
                "Sprint13: InspectWrapperScriptTarget flags opaque -EncodedCommand, skips UNC probes and resolves WorkingDirectory scripts");
        }

        // 5. PackageConfigAudit (Chocolatey API key redaction + Scoop buckets/cache)
        {
            string chocoXml="""
                <?xml version="1.0" encoding="utf-8"?>
                <chocolatey>
                  <sources>
                    <source id="chocolatey" value="https://community.chocolatey.org/api/v2/" disabled="false" />
                    <source id="private" value="https://alice:ghp_1234567890abcdef@feed.corp.test/nuget" disabled="true" />
                  </sources>
                  <apiKeys>
                    <apiKey source="https://push.test" key="CHOCO_API_KEY_CANARY_99" />
                  </apiKeys>
                </chocolatey>
                """;
            var choco=PackageConfigAudit.ParseChocolateyConfig(chocoXml,4096);
            string chocoJson=JsonSerializer.Serialize(choco);
            check(choco.Detected&&choco.Sources.Length==2&&choco.SecretsRedacted&&
                  !chocoJson.Contains("CHOCO_API_KEY_CANARY_99",StringComparison.Ordinal)&&
                  !chocoJson.Contains("ghp_1234567890abcdef",StringComparison.Ordinal),
                "Sprint13: PackageConfigAudit parses Chocolatey sources and redacts API keys & URL credentials");

            string scoopRoot=Directory.CreateDirectory(Path.Combine(work,"scoop")).FullName;
            Directory.CreateDirectory(Path.Combine(scoopRoot,"buckets","main"));
            Directory.CreateDirectory(Path.Combine(scoopRoot,"buckets","extras"));
            string scoopCache=Directory.CreateDirectory(Path.Combine(scoopRoot,"cache")).FullName;
            File.WriteAllBytes(Path.Combine(scoopCache,"pkg#1.0.zip"),new byte[2048]);
            var scoop=PackageConfigAudit.InspectScoop(scoopRoot);
            check(scoop.Detected&&scoop.Sources.SequenceEqual(["extras","main"])&&scoop.CacheBytes==2048,
                "Sprint13: PackageConfigAudit inspects Scoop buckets and cache size read-only");
        }

        // 6. Rpc.Parse trust.bundleDiff + 200-iteration seeded fuzzing
        {
            check(Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"trust.bundleDiff\",\"params\":{}}").Method=="trust.bundleDiff",
                "Sprint13: Rpc.Parse accepts trust.bundleDiff");
            var rng=new Random(20261313);
            const string alpha="abc123<>\"'=/:\\?@% -_\r\n\t#";
            string Rand(int max){int n=rng.Next(0,max+1);var c=new char[n];for(int i=0;i<n;i++)c[i]=alpha[rng.Next(alpha.Length)];return new string(c);}
            for(int i=0;i<200;i++){
                string s=Rand(180);
                _ = PackageConfigAudit.ParseChocolateyConfig(s);
                _ = NetworkDiagnostics.ParseHosts(s,s.Length);
                _ = StartupManager.InspectWrapperScriptTarget(s,_=>false,workingDirectory:@"C:\Tools");
            }
            check(true,"Sprint13: 200-iteration seeded fuzzing across Sprint 13 parsers completed cleanly");
        }
    }
}
