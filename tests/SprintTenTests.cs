using CleanupStudio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class SprintTenTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"sprint10")).FullName;

        // 1. PATH conflict inspector (duplicates, missing, WindowsApps python trap, privacy redaction)
        {
            var existingDirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
                @"C:\Windows\System32",
                @"C:\Users\CanaryUser99\AppData\Local\Microsoft\WindowsApps",
                @"C:\Python312",
                @"C:\Tools\Node"
            };
            bool HasBin(string dir,string bin)=>
                (dir.Equals(@"C:\Users\CanaryUser99\AppData\Local\Microsoft\WindowsApps",StringComparison.OrdinalIgnoreCase)&&bin.Equals("python.exe",StringComparison.OrdinalIgnoreCase))||
                (dir.Equals(@"C:\Python312",StringComparison.OrdinalIgnoreCase)&&bin.Equals("python.exe",StringComparison.OrdinalIgnoreCase));
            string sys=@"C:\Windows\System32;C:\MissingDir;C:\Windows\System32\";
            string usr=@"C:\Users\CanaryUser99\AppData\Local\Microsoft\WindowsApps;C:\Python312;C:\Tools\Node";
            var report=PathAndVenvInspector.AnalyzePath(usr,sys,privacy:false,d=>existingDirs.Contains(d),HasBin);
            RpcContractTests.Verify("Hub","PathAuditReport",report);
            check(report.TotalEntries==6&&report.DuplicateCount==1&&report.MissingCount==1&&report.ShadowedCount==1,
                "Sprint10: PATH audit counts duplicates, missing dirs and shadowed binaries");
            check(report.Shadows[0].Binary=="python.exe"&&report.Shadows[0].WindowsAppsTrap&&report.Shadows[0].Shadowed.Length==1,
                "Sprint10: PATH audit flags WindowsApps python.exe shadowing trap");

            var priv=PathAndVenvInspector.AnalyzePath(usr,sys,privacy:true,d=>existingDirs.Contains(d),HasBin);
            string privJson=JsonSerializer.Serialize(priv);
            check(!privJson.Contains("CanaryUser99",StringComparison.OrdinalIgnoreCase),
                "Sprint10: PATH audit privacy mode masks user profile paths");
        }

        // 2. Python .venv & conda scanner in %TEMP%
        {
            string projRoot=Directory.CreateDirectory(Path.Combine(work,"projects")).FullName;
            string appProj=Directory.CreateDirectory(Path.Combine(projRoot,"myapp")).FullName;
            File.WriteAllText(Path.Combine(appProj,"pyproject.toml"),"[project]\nname='myapp'\n");
            string venvDir=Directory.CreateDirectory(Path.Combine(appProj,".venv")).FullName;
            File.WriteAllText(Path.Combine(venvDir,"pyvenv.cfg"),"home = C:\\Python312\nversion = 3.12.7\n");
            File.WriteAllBytes(Path.Combine(venvDir,"lib.bin"),new byte[2048]);

            string orphanProj=Directory.CreateDirectory(Path.Combine(projRoot,"oldscratch")).FullName;
            string condaDir=Directory.CreateDirectory(Path.Combine(orphanProj,"env")).FullName;
            Directory.CreateDirectory(Path.Combine(condaDir,"conda-meta"));
            File.WriteAllBytes(Path.Combine(condaDir,"conda-meta","history"),new byte[512]);

            var scan=PathAndVenvInspector.ScanPythonEnvs([projRoot],default,privacy:false);
            check(scan.Items.Length==2&&scan.TotalBytes>=2560,
                "Sprint10: Python env scanner discovers .venv and conda-meta in project folders");
            var v=scan.Items.First(x=>x.Kind=="venv");
            var c=scan.Items.First(x=>x.Kind=="conda");
            check(v.PythonVersion=="3.12.7"&&v.LinkedProject&&!c.LinkedProject,
                "Sprint10: Python env scanner parses pyvenv.cfg version and linkedProject status");
        }

        // 3. Health Snapshot Diff (save/load roundtrip + diff deltas)
        {
            string snapDir=Directory.CreateDirectory(Path.Combine(work,"health-snaps")).FullName;
            var snapA=new HealthSnapshotDiff.HealthSnapshot(
                1,"snap-a","2026-12-20T00:00:00Z","Before update",100_000_000_000L,500_000_000_000L,
                false,"Healthy","Enabled","Balanced","Enabled","Enabled",true,8,4_000_000_000L,2_000_000_000L,
                12,new Dictionary<string,string>{["DISPLAY|NVIDIA"]="2026-10-01"},1,0,1,50,12,500_000_000L,
                new Dictionary<string,string>{["python"]="3.12.5"});
            var snapB=new HealthSnapshotDiff.HealthSnapshot(
                1,"snap-b","2026-12-27T00:00:00Z","After update",95_000_000_000L,500_000_000_000L,
                true,"Healthy","Enabled","High performance","Enabled","Enabled",true,9,4_000_000_000L,2_000_000_000L,
                12,new Dictionary<string,string>{["DISPLAY|NVIDIA"]="2026-12-15"},2,0,2,52,13,700_000_000L,
                new Dictionary<string,string>{["python"]="3.12.7"});
            HealthSnapshotDiff.Save(snapDir,snapA);
            var saved=HealthSnapshotDiff.Save(snapDir,snapB);
            check(saved.Length==2&&saved[0].Id=="snap-b"&&saved[1].Id=="snap-a",
                "Sprint10: Health snapshots save/load roundtrip preserves newest-first order");
            var diff=HealthSnapshotDiff.Compare(snapA,snapB);
            check(diff.FreeBytesDelta==-5_000_000_000L&&diff.InstalledAppsDelta==2&&diff.StartupItemsDelta==1,
                "Sprint10: Health diff computes free-space, apps and startup deltas");
            check(diff.FlagChanges.Any(f=>f.Field=="pendingReboot"&&f.Before=="false"&&f.After=="true")&&
                  diff.DriverChanges.Any(d=>d.Key=="DISPLAY|NVIDIA"&&d.Change=="updated")&&
                  diff.RuntimeChanges.Any(r=>r.Name=="python"&&r.After=="3.12.7"),
                "Sprint10: Health diff detects flag transitions, driver date updates and runtime changes");
        }

        // 4. Battery & Power (SystemHealth)
        {
            var bat=SystemHealth.ParseBatterySummary("Available|50000|42500|140",6_000_000_000L,4_000_000_000L,true);
            check(bat.BatteryStatus=="Available"&&bat.WearPercent==15&&bat.CycleCount==140&&bat.FastStartup==true&&bat.HiberfilBytes==6_000_000_000L,
                "Sprint10: Battery & power parser calculates wear % and reports hiberfil/pagefile/fastStartup");
            var noBat=SystemHealth.ReadPowerBattery((k,n)=>n=="HiberbootEnabled"?0:null,p=>p.EndsWith("pagefile.sys",StringComparison.OrdinalIgnoreCase)?2_000_000_000L:null,"No battery");
            check(noBat.BatteryStatus=="No battery"&&noBat.WearPercent==null&&noBat.FastStartup==false&&noBat.PagefileBytes==2_000_000_000L,
                "Sprint10: Battery & power reports honest No battery without fake zeros");
        }

        // 5. LeftoverScanner dead HKCU associations / Open with / custom URL protocols
        {
            var entries=new (string,string,string,string)[]{
                ("url-protocol","myapp-proto",@"Software\Classes\myapp-proto","\"C:\\Tools\\OldTool\\oldtool.exe\" \"%1\""),
                ("file-extension",".oldext",@"Software\Classes\.oldext","C:\\Tools\\GoneEditor\\editor.exe %1"),
                ("open-with","AppX12345",@"Software\Classes\AppX12345","\"C:\\Tools\\Store\\app.exe\" \"%1\""),
                ("open-with","SysCmd",@"Software\Classes\SysCmd","\"C:\\Windows\\System32\\cmd.exe\" /c \"%1\""),
                ("url-protocol","ms-settings",@"Software\Classes\ms-settings","\"C:\\Tools\\Gone\\x.exe\" \"%1\""),
                ("open-with","LiveTool",@"Software\Classes\LiveTool","\"C:\\Tools\\Live\\live.exe\" \"%1\"")
            };
            var dead=LeftoverScanner.ScanDeadAssociations(
                entries,
                p=>p.Equals(@"C:\Tools\Live\live.exe",StringComparison.OrdinalIgnoreCase),
                _=>true);
            check(dead.Length==2&&dead.Any(d=>d.Kind=="url-protocol"&&d.Name=="myapp-proto")&&dead.Any(d=>d.Kind=="file-extension"&&d.Name==".oldext"),
                "Sprint10: Dead HKCU associations filter out AppX, ms-*, cmd.exe and live targets");
        }

        // 6. SettingsBackup export, privacy mode, secret rejection, schema validation & diff
        {
            var cur=new SettingsBackup.Payload(1,"",""=="", "Dark","en",false,false,"Basic",[[],[],[],[]],30,15,false,false,
                [new SettingsBackup.PortableRule("Logs","*.log",@"C:\Users\CanaryUser99\Logs",7,2,true)],
                [@"C:\Users\CanaryUser99\Work"],["pkg.a"],new Dictionary<string,string>{["pkg.b"]="1.0"},["owner/repo"]);
            string privJson=SettingsBackup.Serialize(cur,privacy:true);
            check(!privJson.Contains("CanaryUser99",StringComparison.OrdinalIgnoreCase),
                "Sprint10: SettingsBackup privacy export strips local rule folders and disk bookmarks");
            var parsed=SettingsBackup.ParseAndValidate(privJson);
            check(parsed.SchemaVersion==1&&parsed.CustomRules.Length==1&&parsed.CustomRules[0].Folder==""&&parsed.DiskBookmarks.Length==0,
                "Sprint10: SettingsBackup roundtrip validates schemaVersion and portable rules");

            var incoming=parsed with {Theme="Light",Compact=true,QuarantineTtlDays=14};
            var diff=SettingsBackup.BuildDiff(parsed,incoming);
            check(diff.Length==3&&diff.Any(d=>d.Field=="theme"&&d.Before=="Dark"&&d.After=="Light"),
                "Sprint10: SettingsBackup BuildDiff reports exact before->after field changes");

            reject(()=>SettingsBackup.ParseAndValidate(privJson.Replace("\"owner/repo\"","\"ghp_1234567890abcdef\"")),
                "Sprint10: SettingsBackup rejects secret-shaped values on import");
            reject(()=>SettingsBackup.ParseAndValidate(privJson.Replace("\"schemaVersion\": 1","\"schemaVersion\": 99")),
                "Sprint10: SettingsBackup rejects unknown schemaVersion");
        }

        // 7. Ollama Modelfile params & system prompt privacy
        {
            string ollamaRoot=Directory.CreateDirectory(Path.Combine(work,"ollama")).FullName;
            string blobsDir=Directory.CreateDirectory(Path.Combine(ollamaRoot,"blobs")).FullName;
            string paramsText="{\"num_ctx\":8192,\"temperature\":0.7,\"stop\":[\"<|eot_id|>\"]}";
            string sysText="TOP_SECRET_SYSTEM_PROMPT_CANARY_NEVER_EXPORT";
            string pHex=new string('a',64),sHex=new string('b',64);
            File.WriteAllText(Path.Combine(blobsDir,"sha256-"+pHex),paramsText);
            File.WriteAllText(Path.Combine(blobsDir,"sha256-"+sHex),sysText);
            string manifest=Path.Combine(ollamaRoot,"manifest.json");
            File.WriteAllText(manifest,"{\"layers\":[{\"mediaType\":\"application/vnd.ollama.image.params\",\"digest\":\"sha256:"+pHex+"\"},{\"mediaType\":\"application/vnd.ollama.image.system\",\"digest\":\"sha256:"+sHex+"\",\"size\":"+sysText.Length+"}]}");
            var info=OllamaModelfile.ReadFromManifest(manifest,blobsDir,ggufContextLength:32768);
            string infoJson=JsonSerializer.Serialize(info);
            check(info!=null&&info.NumCtx==8192&&info.Temperature==0.7&&info.HasSystemPrompt&&info.SystemPromptLength==sysText.Length&&info.ContextComparison=="smaller",
                "Sprint10: Ollama Modelfile reads num_ctx, temperature, stop, system length and GGUF comparison");
            check(!infoJson.Contains("TOP_SECRET_SYSTEM_PROMPT",StringComparison.Ordinal),
                "Sprint10: Ollama Modelfile never exposes raw system prompt content");
        }

        // 8. ML/SDK DependencyRisk badge
        {
            var r1=DependencyRisk.Assess("pip","torch",["torch","numpy","requests"]);
            var r2=DependencyRisk.Assess("uv","opentelemetry-sdk",["opentelemetry-sdk","protobuf"]);
            var r3=DependencyRisk.Assess("pip","requests",["requests","urllib3"]);
            var r4=DependencyRisk.Assess("winget","torch",["torch","numpy"]);
            check(r1?.Level=="caution"&&r1.SuggestedCheck=="pip check"&&
                  r2?.Level=="caution"&&r2.SuggestedCheck=="uv pip check"&&
                  r3==null&&r4==null,
                "Sprint10: DependencyRisk flags sensitive ML/SDK packages with sibling deps and suggests pip/uv check");
        }

        // 9. Expanded RPC Contract & Canary Privacy Audit (Git URL tokens, query keys, SID, email, tokens)
        {
            var req1=Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"hub.pathAudit\",\"params\":{}}");
            var req2=Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"hub.healthSnapshots\",\"params\":{}}");
            var req3=Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"hub.healthSnapshotSave\",\"params\":{\"label\":\"weekly\"}}");
            var req4=Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"hub.healthSnapshotDiff\",\"params\":{\"a\":\"s1\",\"b\":\"s2\"}}");
            check(req1.Method=="hub.pathAudit"&&req2.Method=="hub.healthSnapshots"&&req3.Method=="hub.healthSnapshotSave"&&req4.Method=="hub.healthSnapshotDiff",
                "Sprint10: Rpc.Parse accepts new Sprint 10 read-only/snapshot methods");
            reject(()=>Rpc.Parse(Rpc.Page,"{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"hub.healthSnapshotDiff\",\"params\":{\"a\":\"\"}}"),
                "Sprint10: Rpc.Parse rejects malformed hub.healthSnapshotDiff");

            string[] canaries=[
                "CanaryUser99","CANARY-HOST-99","canary@example.test",
                "S-1-5-21-1111111111-2222222222-3333333333-1001",
                "ghp_1234567890abcdef","sk-1234567890abcdef","hf_1234567890abcdef",
                "SecretBearer99","TopSecretSig99","TokSecret99"
            ];
            string payload="git=https://alice:ghp_1234567890abcdef@github.com/org/repo.git url=https://cdn.test/f?sig=TopSecretSig99&token=TokSecret99 " +
                "user=CanaryUser99 host=CANARY-HOST-99 mail=canary@example.test sid=S-1-5-21-1111111111-2222222222-3333333333-1001 " +
                "sk=sk-1234567890abcdef hf=hf_1234567890abcdef auth=Bearer SecretBearer99";
            string scrubbed=SupportBundle.ScrubSecrets(payload,userName:"CanaryUser99",machineName:"CANARY-HOST-99");
            bool leaked=canaries.Any(c=>scrubbed.Contains(c,StringComparison.OrdinalIgnoreCase));
            check(!leaked,"Sprint10: Expanded Canary audit scrubs Git URL tokens, query secrets, SID, email and API keys");

            var dirtySnap=new HealthSnapshotDiff.HealthSnapshot(
                1,"id1","2026-12-31T00:00:00Z",payload,1,2,false,"Healthy","Enabled","Balanced","Enabled","Enabled",true,null,null,null,
                0,new Dictionary<string,string>{["DISPLAY|"+payload]="2026-12-01"},null,null,null,0,0,0,
                new Dictionary<string,string>{["git"]=payload});
            string snapJson=JsonSerializer.Serialize(HealthSnapshotDiff.Sanitize(dirtySnap));
            check(!snapJson.Contains("ghp_1234567890abcdef",StringComparison.Ordinal)&&
                  !snapJson.Contains("TopSecretSig99",StringComparison.Ordinal)&&
                  !snapJson.Contains("S-1-5-21-1111111111",StringComparison.Ordinal),
                "Sprint10: HealthSnapshotDiff.Sanitize scrubs embedded secret canaries");
        }

        // 10. Deterministic seeded fuzzing (200 iterations) across all 7 new Sprint 10 parsers
        {
            var rng=new Random(20261010);
            const string alphabet="abcXYZ0123456789;:|/\\\"'{}[]=?&%\r\n\t.-_";
            string RandStr(int maxLen){
                int n=rng.Next(0,maxLen+1);
                var chars=new char[n];
                for(int i=0;i<n;i++)chars[i]=alphabet[rng.Next(alphabet.Length)];
                return new string(chars);
            }
            for(int i=0;i<200;i++){
                string s=RandStr(180);
                _ = PathAndVenvInspector.AnalyzePath(s,RandStr(120),privacy:(i%2)==0,_=>false,(_,_)=>false);
                _ = PathAndVenvInspector.ParsePyVenvVersion(s);
                _ = SystemHealth.ParseBatterySummary(s);
                _ = LeftoverScanner.TryExtractCommandExecutable(s,out _);
                _ = OllamaModelfile.ParseParamsJson(s,rng.Next(-5,500),rng.Next(0,65536));
                _ = DependencyRisk.Assess(i%2==0?"pip":"uv",s,[s,"numpy"]);
                try{SettingsBackup.ParseAndValidate(s);}catch(InvalidDataException){}catch(JsonException){}
            }
            check(true,"Sprint10: 200-iteration seeded fuzzing across 7 new parsers completed cleanly");
        }
    }
}
