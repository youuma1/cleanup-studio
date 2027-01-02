using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintFifteenTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var root=Directory.CreateTempSubdirectory("CleanupS15-fixtures-");
        try{
            Config(root.FullName,check);
            SelfCheck(root.FullName,check);
            Drift(check,reject);
        }finally{root.Delete(true);}
    }

    static void Config(string root,Action<bool,string> check){
        var first=PackageConfigAudit.InspectWinGet(root);
        check(first.InstallMode=="unavailable"&&!first.Detected&&!first.SourcesAvailable,"WinGet audit reports no readable configuration");
        var standalone=Directory.CreateDirectory(Path.Combine(root,@"Microsoft\WinGet\Settings\defaultState")).FullName;
        var packaged=Directory.CreateDirectory(Path.Combine(root,@"Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState")).FullName;
        File.WriteAllText(Path.Combine(standalone,"settings.json"),"""{"source":{"autoUpdateIntervalInMinutes":48}}""");
        File.WriteAllText(Path.Combine(standalone,"user_sources"),"Sources:\n- Name: winget\n  IsTombstone: true");
        var unpackaged=PackageConfigAudit.InspectWinGet(root);
        RpcContractTests.Verify("Hub","ManagerConfig",unpackaged,true);
        check(unpackaged.InstallMode=="unpackaged"&&unpackaged.Settings.Single().EndsWith("48"),"WinGet audit reads unpackaged state settings");
        check(unpackaged.Sources.SequenceEqual(["winget (−)"])&&unpackaged.SourcesAvailable,"WinGet audit reports local source tombstones");
        var msixFile=Path.Combine(packaged,"settings.json");
        File.WriteAllText(msixFile,"""
            {
                // Fixture comment.
                "source":{"autoUpdateIntervalInMinutes":91,},
                "network":{"proxy":"https://S15-private.invalid/?token=S15-token"},
            }
            """);
        var msix=PackageConfigAudit.InspectWinGet(root,key=>key=="EnableDefaultSource"?0:null);
        check(msix.InstallMode=="packaged"&&msix.Settings.Any(s=>s.EndsWith("91")),"WinGet audit prefers packaged JSONC over standalone config");
        check(msix.Sources.Length==0&&!msix.SourcesAvailable,"WinGet audit does not mix unpackaged sources into MSIX");
        check(msix.Settings.Contains("policy.EnableDefaultSource = 0"),"WinGet audit folds allowlisted policy values");
        var json=JsonSerializer.Serialize(msix);
        check(!json.Contains(root)&&!json.Contains("S15-private")&&!json.Contains("S15-token"),"MSIX audit canary stays out of wire response");
        File.WriteAllText(msixFile,"{\"broken\":");
        msix=PackageConfigAudit.InspectWinGet(root);
        check(msix.InstallMode=="packaged"&&!msix.Detected,"Malformed MSIX settings are attributed to their actual location");
        File.Delete(msixFile);
        check(PackageConfigAudit.InspectWinGet(root).InstallMode=="unpackaged","Missing MSIX settings permit the standalone fallback");
    }

    static void SelfCheck(string fixtures,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(fixtures,"self")).FullName;
        var now=new DateTime(2026,12,31,9,0,0,DateTimeKind.Utc);
        SelfDiagnostics.Row Find(string key)=>SelfDiagnostics.Inspect(root,now,default).Single(row=>row.Key==key);
        void Write(string file,string text)=>File.WriteAllText(Path.Combine(root,file),text);
        check(Find("settings").State=="missing","Self diagnostics distinguishes absent config");
        Write("settings.json","{\"note\":\"S15-self-token\"}");
        var settings=Find("settings");
        RpcContractTests.Verify("Trust","SelfRow",settings);
        check(settings.State=="valid"&&settings.Count==1&&settings.Bytes>0,"Self diagnostics counts settings without exposing properties");
        check(!JsonSerializer.Serialize(settings).Contains("S15-self-token"),"Self diagnostics excludes JSON values entirely");
        var profile=Directory.CreateDirectory(Path.Combine(root,"separate-profile")).FullName;
        var preferences=Path.Combine(profile,"preferences.json");
        File.WriteAllText(preferences,"{}");
        File.WriteAllText(Path.Combine(profile,"health-snapshots.json"),"[{\"schemaVersion\":"+HealthSnapshotDiff.CurrentSchemaVersion+"}]");
        var separate=SelfDiagnostics.Inspect(root,now,default,preferences,profile);
        check(separate.Single(r=>r.Key=="settings").Count==0&&separate.Single(r=>r.Key=="health") is {State:"valid",Count:1},
            "Self diagnostics checks the active profile separately from shared stores");
        foreach(var (input,key) in new[]{
            ("","empty"),("null","null"),("[]","wrong root"),("{\"a\":","truncated"),("{\"a\":1,\"a\":2}","duplicate keys"),
            ("{}{}","trailing root"),("{\"a\":\"", "unterminated string"),(new string('[',40)+new string(']',40),"depth")
        }){
            Write("settings.json",input);
            check(Find("settings").State=="corrupt","Self diagnostics rejects "+key);
        }
        Write("settings.json","{}");
        var disk=Directory.CreateDirectory(Path.Combine(root,"disk-snapshots")).FullName;
        string snapshot=JsonSerializer.Serialize(new DiskAnalyzer.DiskSnapshot{Version=1,RootPath=root,TotalBytes=0,Folders=[]});
        File.WriteAllText(Path.Combine(disk,"snap-01.json"),snapshot);
        File.WriteAllText(Path.Combine(disk,"hist-01.json"),"["+snapshot+"]");
        check(Find("disk") is {State:"valid",Count:2},"Self diagnostics recognizes latest snapshots and history files");
        File.WriteAllText(Path.Combine(disk,"hist-01.json"),"{}");
        check(Find("disk").State=="corrupt","Self diagnostics detects wrong disk history shape");
        var vault=Directory.CreateDirectory(Path.Combine(root,"Quarantine")).FullName;
        File.WriteAllText(Path.Combine(vault,"manifest.json"),"""{"Version":1,"Entries":[{"SizeBytes":127,"OriginalPath":"S15-vault-canary"}]}""");
        var vaultRow=Find("vault");
        check(vaultRow.Count==1&&vaultRow.Bytes>127&&!JsonSerializer.Serialize(vaultRow).Contains("S15-vault-canary"),"Self diagnostics aggregates manifest metadata only");
        Write("cleanup-filters.json","{}");
        Write("startup-snapshots.json","{}");
        Write("registry-undo.json","{}");
        Write("ai-relocations.json","{}");
        Write("restore-01.reg","keep");
        Write("dup-hash-cache.json","{\"Entries\":{}}");
        Write("update-center-cache.json","{\"Sources\":[]}");
        var update=Path.Combine(root,"update-center-cache.json");
        var dup=Path.Combine(root,"dup-hash-cache.json");
        File.SetLastWriteTimeUtc(update,now.AddDays(-2));
        File.SetLastWriteTimeUtc(dup,now.AddHours(-2));
        check(Find("updates").Resettable&&!Find("duplicates").Resettable,"Self diagnostics offers stale rather than fresh caches");
        var plan=SelfDiagnostics.PreviewReset(root,now);
        check(plan.Length==1&&FileGuard.StripExtendedPrefix(plan[0].Path)==update,"Cache reset preview captures only stale allowlisted cache");
        File.Delete(update);
        File.WriteAllText(update,"{\"Sources\":[{}]}");
        check(SelfDiagnostics.Reset(root,plan,default)==0&&File.Exists(update),"Cache replacement after confirmation preview is refused");
        Write("update-center-cache.json","{");
        plan=SelfDiagnostics.PreviewReset(root,now);
        check(plan.Length==1&&Find("updates").State=="corrupt","Corrupt expendable cache is eligible for explicit reset");
        using(var locked=File.Open(update,FileMode.Open,FileAccess.Read,FileShare.Read))
            check(SelfDiagnostics.Reset(root,plan,default)==0,"Cache reset refuses a locked file");
        check(SelfDiagnostics.Reset(root,[FileGuard.Capture(Path.Combine(root,"settings.json"))],default)==0,"Cache reset refuses forged settings selection");
        check(SelfDiagnostics.Reset(root,plan,default)==1&&!File.Exists(update),"Cache reset removes the checked cache by handle");
        foreach(var keep in new[]{"dup-hash-cache.json","settings.json","startup-snapshots.json","cleanup-filters.json","registry-undo.json","ai-relocations.json","restore-01.reg",@"Quarantine\manifest.json",@"disk-snapshots\snap-01.json"})
            check(File.Exists(Path.Combine(root,keep)),"Cache reset preserves "+keep);
        var random=new Random(15024);
        for(int i=0;i<32;i++){
            string input="[\""+new string((char)random.Next(32,127),i);
            Write("settings.json",input);
            if(Find("settings").State!="corrupt")throw new InvalidDataException("Malformed JSON fuzz case accepted.");
        }
        check(true,"Self diagnostics survives 32 seeded malformed JSON cases");
    }

    static void Drift(Action<bool,string> check,Action<Action,string> reject){
        var original=new Shell.BootEntry("1","S15-startup-canary","HkcuRun","A",true);
        var absent=Shell.BootDriftBadge(null,[]);
        RpcContractTests.Verify("StartupDrift","StartupDriftBadge",absent);
        check(JsonSerializer.SerializeToElement(absent).GetProperty("status").GetString()=="missing","Startup drift handles unpinned baseline");
        var same=JsonSerializer.SerializeToElement(Shell.BootDriftBadge([original],[original]));
        check(same.GetProperty("added").GetInt32()==0&&same.GetProperty("changed").GetInt32()==0,"Startup drift recognizes identical inventory");
        var changed=JsonSerializer.SerializeToElement(Shell.BootDriftBadge([original,original with {Key="2"}],
            [original with {Digest="B"},original with {Key="3"}]));
        check(changed.GetProperty("added").GetInt32()==1&&changed.GetProperty("removed").GetInt32()==1&&
            changed.GetProperty("changed").GetInt32()==1,"Startup drift counts additions, removals and digest changes");
        check(!changed.GetRawText().Contains("S15-startup-canary"),"Dashboard drift excludes startup names and commands");
        foreach(string method in new[]{"boot.drift","boot.driftDiff","trust.selfCheck","trust.resetCaches"}){
            string request="{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\""+method+"\",\"params\":{}}";
            check(Rpc.Parse(Rpc.Page,request).Method==method,"RPC accepts "+method);
            reject(()=>Rpc.Parse(Rpc.Page,request.Replace("{}","{\"path\":\"C:\\\\unsafe\"}")),"RPC rejects paths for "+method);
        }
    }
}
