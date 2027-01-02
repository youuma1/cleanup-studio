using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class SprintSeventeenTests {
    internal static void Run(Action<bool,string> check,Action<Action,string> reject){
        var root=Directory.CreateTempSubdirectory("CleanupS17-");
        try{
            var remnant=new Shell.Remnant(LeftoverScanner.ShellNewPrefix+".fixture"+LeftoverScanner.ShellNewSuffix,"","NullFile","shellnew");
            string backup=Path.Combine(root.FullName,"shell-new.reg");
            bool exists=true;
            string hash=null;
            Shell.BackupValue(remnant,backup,()=>exists,()=>exists=false,sha=>hash=sha);
            check(!exists&&hash!=null,"ShellNew saves a verified undo entry before disabling");
            byte[] data=File.ReadAllBytes(backup);
            check(data[0]==0xff&&data[1]==0xfe,"ShellNew backup includes a UTF-16 BOM");
            check(Shell.ParseBackup(data,hash)==remnant,"ShellNew restore parses only the original NullFile");
            data[^2]^=1;
            reject(()=>Shell.ParseBackup(data,hash),"ShellNew restore rejects mismatched SHA-256");
            int reads=0;
            bool removed=false;
            reject(()=>Shell.BackupValue(remnant,Path.Combine(root.FullName,"stale.reg"),()=>++reads<3,()=>removed=true),"ShellNew changes after logging stop removal");
            check(!removed,"Stale ShellNew keeps the existing value");
            foreach(var ext in new[]{".txt",".lnk",".url",".library-ms",".contact",".zip",".rtf",".bmp",".exe",".com",".reg",".cab",".cmd",".ps1"})
                check(!LeftoverScanner.ShellNewValueAllowed(ext,false,1,0,true),$"ShellNew preserves Windows type {ext}");
            check(!LeftoverScanner.ShellNewValueAllowed(".fixture",true,1,0,true),"ShellNew preserves machine registrations");
            check(!LeftoverScanner.ShellNewValueAllowed(".fixture",false,2,0,true),"ShellNew preserves keys with additional values");
            check(!LeftoverScanner.ShellNewValueAllowed(".fixture",false,1,1,true),"ShellNew preserves keys with subkeys");
            check(!LeftoverScanner.ShellNewValueAllowed(".fixture",false,1,0,false),"ShellNew refuses nonempty or non-string NullFile values");
            RpcContractTests.Verify("Hub","ShellNewRow",new ShellNewRow(".fixture","NullFile",true));
            RpcContractTests.Verify("Hub","SendToRow",new LeftoverScanner.SendToRow("Fixture.lnk","Unsigned",null));
            check(Rpc.Parse(Rpc.Page,Request("hub.shellNew.disable",new{extension=".fixture"})).Method=="hub.shellNew.disable","ShellNew disable contract accepts a reviewed extension");
            reject(()=>Rpc.Parse(Rpc.Page,Request("hub.shellNew.disable",new{extension=".txt"})),"ShellNew disable contract refuses protected extensions");
            reject(()=>Rpc.Parse(Rpc.Page,Request("hub.shellNew.disable",new{extension=".demo",path=root.FullName})),"ShellNew RPC refuses caller-supplied paths");
            var cached=new ShellTargetSignatures.SessionCache();
            int probes=0;
            var now=new DateTime(2027,1,1,0,0,0,DateTimeKind.Utc);
            ShellTargetSignatures.Result Probe(){probes++;return new("Unsigned",null);}
            string testPath=Path.Combine(root.FullName,"synthetic.exe");
            cached.Get(testPath,10,now,Probe);
            check(cached.Get(testPath.ToUpperInvariant(),10,now,Probe).Status=="Unsigned"&&probes==1,"Offline signature cache keys compare paths case-insensitively");
            cached.Get(testPath,11,now,Probe);
            check(probes==2,"Offline signature cache invalidates a changed size");
            cached.Get(testPath,11,now.AddSeconds(1),Probe);
            check(probes==3,"Offline signature cache invalidates a changed timestamp");
            check(ShellTargetSignatures.Inspect(testPath,default).Status=="Missing","Missing target has an explicit signature status");
            File.WriteAllBytes(testPath,[1,2,3]);
            check(ShellTargetSignatures.Inspect(testPath,default).Status is "Unknown" or "Unsigned","Synthetic file cannot report a trusted signature");
            bool cancelled=false;
            try{ShellTargetSignatures.Inspect(testPath,new CancellationToken(true));}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled,"Offline signature inspection observes cancellation");
            foreach(bool md in new[]{false,true}){
                var baseline=new Shell.BootEntry("1","=C:\\Users\\private\u202e","Startup","digest",true);
                var diff=Shell.BootDiff([baseline],[baseline with {Enabled=false}]);
                string content=Shell.ExportBootDiff(diff,md);
                check(content.Contains("Changed")&&!content.Contains("private")&&!content.Contains("digest")&&!content.Contains('\u202e'),"Current startup diff masks paths and bidi in "+(md?"Markdown":"JSON"));
                check(Rpc.Parse(Rpc.Page,Request("boot.exportCurrent",new{markdown=md})).Method=="boot.exportCurrent","Current startup export contract accepts "+(md?"Markdown":"JSON"));
            }
            reject(()=>Rpc.Parse(Rpc.Page,Request("boot.exportCurrent",new{markdown=false,path=root.FullName})),"Current startup export rejects user-supplied output paths");
            check(UpdateIgnoreStore.ValidReason("Совместимость torch 2.x"),"Update policy accepts a short localized reason");
            check(!UpdateIgnoreStore.ValidReason("https://example.test/?token=demo"),"Update policy rejects URLs and secrets");
            check(!UpdateIgnoreStore.ValidReason("line\u202e2")&&!UpdateIgnoreStore.ValidReason("line\r\n2"),"Update policy rejects bidi and control characters");
            var today=new DateOnly(2027,1,1);
            check(UpdateIgnoreStore.ReviewDue(today,today)&&UpdateIgnoreStore.ReviewDue(today.AddDays(-1),today),"Update policy marks the due day and past reminders");
            check(!UpdateIgnoreStore.ReviewDue(null,today)&&!UpdateIgnoreStore.ReviewDue(today.AddDays(1),today),"Update policy leaves future and indefinite reminders alone");
            var policy=new SettingsBackup.UpdatePolicy("WinGet","Git.Git","2.50","Compatibility",today);
            var settings=new SettingsBackup.Payload(1,"",false,"Dark","en",false,false,"Basic",[[],[],[],[]],30,15,false,false,[],[],[],new(),[],[policy]);
            check(SettingsBackup.ParseAndValidate(SettingsBackup.Serialize(settings,false)).UpdatePolicies.Single()==policy,"Settings backup exports policy version, reason and date");
            check(SettingsBackup.ParseAndValidate(SettingsBackup.Serialize(settings,true)).UpdatePolicies.Single().Reason==null,"Private settings backup drops free-text reasons");
            reject(()=>SettingsBackup.ParseAndValidate(JsonSerializer.Serialize(settings with {UpdatePolicies=[policy with {Reason="https://example.test/?token=secret"}]})),"Settings backup rejects unsafe imported reasons");
            check(Rpc.Parse(Rpc.Page,Request("trust.auditScript",new{})).Method=="trust.auditScript","Audit script export contract requires no parameters");
            var script=MaintenanceAudit.Script;
            check(script.Contains("--self-check','--json','--privacy")&&script.Contains("--updates-json','--privacy")&&script.Contains("--path-audit-json','--privacy"),"Maintenance script runs only private diagnostic operations");
            check(!new[]{"Add-Type","-EncodedCommand","Register-ScheduledTask",".ArgumentList","Invoke-Expression"}.Any(script.Contains),"Audit script contains no process or scheduler shortcuts");
            string astPath=Path.Combine(root.FullName,"Сценарий (аудит) v2.4.ps1");
            File.WriteAllText(astPath,script);
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
                UseShellExecute=false,CreateNoWindow=true,
                ArgumentList={"-NoProfile","-NonInteractive","-Command","$e=$null;$t=$null;[void][System.Management.Automation.Language.Parser]::ParseFile($env:CLEANUP_AST_FIXTURE,[ref]$t,[ref]$e);if($e){exit 2}"}
            };
            start.Environment["CLEANUP_AST_FIXTURE"]=astPath;
            using(var parser=Process.Start(start))check(parser.WaitForExit(15000)&&parser.ExitCode==0,"Windows PowerShell parses the audit script from a Cyrillic path with spaces and parentheses");
            var random=new Random(1701);
            bool allRejected=true;
            for(int i=0;i<256;i++){
                var hostile=".a"+(char)random.Next(32)+random.Next(10000);
                allRejected&=!LeftoverScanner.ShellNewValueAllowed(hostile,false,1,0,true)&&!UpdateIgnoreStore.ValidReason(hostile);
            }
            check(allRejected,"Seeded ShellNew and policy validators reject 256 input control mutations");
        }finally{root.Delete(true);}
    }

    static string Request(string method,object data)=>JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method,@params=data});
}
