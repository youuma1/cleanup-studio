using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintFourteenTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        const string privateSource="BRONZE_PRIVATE_FEED_14";
        const string token="BRONZE_TOKEN_14";
        var winget=PackageConfigAudit.ParseWinGet(
            """{"source":{"autoUpdateIntervalInMinutes":30},"network":{"proxy":"https://private.invalid/?sig=BRONZE_TOKEN_14"},"experimentalFeatures":{"private":true}}""",
            """
            Sources:
              - Name: winget
                Arg: https://cdn.winget.microsoft.com/cache
                IsTombstone: false
              - Name: BRONZE_PRIVATE_FEED_14
                Arg: https://hidden.invalid/?token=BRONZE_TOKEN_14
                IsTombstone: true
            """);
        var scoopRoot=Directory.CreateDirectory(Path.Combine(sandbox,"s14-scoop")).FullName;
        Directory.CreateDirectory(Path.Combine(scoopRoot,"buckets","extras"));
        var configs=new[]{
            winget,
            PackageConfigAudit.ParseChocolateyConfig("""<chocolatey><source id="BRONZE_PRIVATE_FEED_14" value="https://hidden.invalid/?token=BRONZE_TOKEN_14"/></chocolatey>"""),
            PackageConfigAudit.InspectScoop(scoopRoot)
        };
        foreach(var config in configs)RpcContractTests.Verify("Hub","ManagerConfig",config,allowEmptyArrays:true);
        string json=JsonSerializer.Serialize(configs);
        check(winget.Sources.SequenceEqual(["winget (+)","#2 (−)"])&&winget.Settings.Length==3&&
            !json.Contains(token)&&!json.Contains(privateSource)&&!json.Contains("hidden.invalid"),
            "Sprint14: config RPC returns bounded flags and never emits custom WinGet/Chocolatey names or endpoints");
        check(!PackageConfigAudit.ParseWinGet(new string('[',40),"").Detected&&
            !PackageConfigAudit.ParseChocolateyConfig("""<!DOCTYPE c [<!ENTITY x SYSTEM "file:///C:/private">]><c><source id="&x;"/></c>""").Detected,
            "Sprint14: config parsers reject excessive JSON nesting and XML external entities");

        var group=Guid.NewGuid();
        var id=Guid.NewGuid();
        var moved=Shell.VenvMoveRow(id,new(false,"partial-failure",10,2,group.ToString("N")));
        RpcContractTests.Verify("Space","VenvMove",moved);
        var restore=Rpc.Parse(Rpc.Page,Request("dev.venvRestore",new{id=JsonSerializer.SerializeToElement(moved).GetProperty("groupId").GetString()}));
        check(restore.Data.GetProperty("id").GetGuid()==group,"Sprint14: partial recovery group survives serialization into restore RPC");
        string env=Directory.CreateDirectory(Path.Combine(sandbox,"s14-project",".venv")).FullName;
        File.WriteAllText(Path.Combine(env,"pyvenv.cfg"),"version = 3.12.8");
        File.WriteAllBytes(Path.Combine(env,"a.bin"),[1,2,3]);
        File.WriteAllBytes(Path.Combine(env,"z.bin"),[4,5,6]);
        var scanned=PathAndVenvInspector.ScanPythonEnvs([Path.GetDirectoryName(env)],default).Items.Single();
        var store=new QuarantineStore(Path.Combine(sandbox,"s14-vault"));
        var last=FastScanner.Walk(env,new(),default,false,false,default).Last();
        PathAndVenvInspector.VenvQuarantineOutcome partial;
        using(var locked=File.Open(last.Path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            partial=PathAndVenvInspector.QuarantineUnlinkedEnv(env,store,isPythonRunningUnder:_=>false,expected:scanned);
        }
        var members=store.ListEntries().Where(e=>e.GroupId==partial.GroupId).ToArray();
        check(!partial.Moved&&partial.Reason=="partial-failure"&&members.Length==2&&File.Exists(last.Path),
            "Sprint14: locked last file reports the actual partially quarantined venv group");
        store.RestoreEntry(members[0].Id,default,members);
        check(store.ListEntries().Length==0&&Directory.GetFiles(env).Length==3,
            "Sprint14: one confirmed restore recovers all members of a partial venv move");

        reject(()=>Rpc.Parse(Rpc.Page,Request("dev.venvMove",new{ids=new[]{id,id}})),"Sprint14: refuse repeated venv selection IDs");
        reject(()=>Rpc.Parse(Rpc.Page,Request("hub.deadAssociations.remove",new{ids=new[]{Guid.Empty}})),"Sprint14: refuse empty association selection ID");

        const string key=@"Software\Classes\FixtureTool";
        const string command="\"C:\\Tools\\TestApp\\test.exe\" \"%1\"";
        var entry=new DeadAssociationEntry("open-with","FixtureTool",key,@"C:\Tools\TestApp\test.exe",command);
        var dir=Path.Combine(sandbox,"s14-association");
        var state=command;
        bool recorded=false;
        var result=LeftoverScanner.RemoveDeadAssociationWithBackup(entry,dir,_=>(true,state,false),
            _=>{if(!recorded)throw new IOException();state=null;},(path,sha)=>{
                var backup=Shell.ParseBackup(File.ReadAllBytes(path),sha);
                check(backup.Key==key+@"\shell\open\command"&&backup.Location==command&&backup.ValueName=="",
                    "Sprint14: Undo Center parses the verified command-only registry backup");
                recorded=true;
            },_=>true);
        check(result.Removed&&state==null&&recorded,"Sprint14: successful registry removal follows durable undo recording");
        state=command;
        result=LeftoverScanner.RemoveDeadAssociationWithBackup(entry,dir,_=>(true,state,false),
            _=>throw new IOException("Unexpected deletion"),(_,_)=>state=command+" --changed",_=>true);
        check(!result.Removed&&result.Reason=="stale-changed","Sprint14: same executable with modified arguments invalidates the association plan");
        check(!LeftoverScanner.IsAssociationCommandKey(@"Software\Classes\AppXFixture")&&
            !LeftoverScanner.IsAssociationCommandKey(@"Software\Classes\MSI\Nested")&&
            !LeftoverScanner.IsSafeAssociationCommand(command+"\r\n[HKEY_CURRENT_USER\\Injected]",out _),
            "Sprint14: registry action rejects AppX, nested keys and multiline commands");
    }

    static string Request(string method,object data)=>JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method,@params=data});
}
