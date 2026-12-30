using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace CleanupStudio;
internal static class TweakTests {
    internal static void Run(string local,string hk,Action<bool,string> check,Action<Action,string> reject){
        const string mouse="input.noMouseAccel",sticky="input.noStickyKeysPrompt",search="explorer.searchHistory";
        string prefix=hk+@"\v2\";
        using var root=Registry.CurrentUser.CreateSubKey(prefix.TrimEnd('\\'));
        var store=new TweakHistoryStore(local,prefix);
        var io=new RawRegistry(prefix);
        var os=new WindowsBuild(26100,3);
        RegistryTarget Target(string id)=>TweakCatalog.Active(id).Targets[0];
        TweakHistoryStore.Plan Plan(params string[] ids)=>store.Prepare(ids,false,false,os);
        TweakHistoryStore.Result[] RunPlan(bool undo,params string[] ids)=>
            store.Execute(store.Prepare(ids,undo,false,os),false,os,default);
        void Apply(params string[] ids)=>check(RunPlan(false,ids).All(x=>x.Status=="ok"),"apply "+string.Join(",",ids));
        void Undo(params string[] ids)=>check(RunPlan(true,ids).All(x=>x.Status=="ok"),"undo "+string.Join(",",ids));
        var policy=Target(search);
        check(!io.Read(policy).KeyExists,"absent policy key");
        Apply(search,"start.sites");
        check(store.Operations()[search].CreatedSubkeys.Contains(policy.SubKey),"journal created ancestors");
        Undo(search,"start.sites");
        check(!io.Read(policy).KeyExists,"empty shared policy removed");
        Apply(search);
        using(var key=root.OpenSubKey(policy.SubKey,true))key.SetValue("foreign",7);
        check(RunPlan(true,search).Single().Status=="retained"&&io.Read(policy)==new Snapshot(true)&&
            (int)root.GetValue("foreign",0)==0,"missing value in retained key");
        using(var key=root.OpenSubKey(policy.SubKey))check((int)key.GetValue("foreign")==7,"foreign value preserved");
        var hidden=Target("hidden");
        using var explorer=root.CreateSubKey(hidden.SubKey);
        explorer.SetValue(hidden.ValueName,0);
        var zero=io.Read(hidden);
        check(zero==new Snapshot(true,4,"AAAAAA=="),"DWORD zero");
        var m=TweakCatalog.Active(mouse).Targets;
        using var input=root.CreateSubKey(m[0].SubKey);
        input.SetValue(m[0].ValueName,"");
        io.Replace(m[1],new(true),new(true,1,"NgA=")); // REG_SZ without terminator
        var old=m.Select(t=>io.Read(t)).ToArray();
        check(old[0]==new Snapshot(true,1,"AAA=")&&old[2]==new Snapshot(true),"empty REG_SZ and absent value differ");
        using var flags=root.CreateSubKey(Target(sticky).SubKey);
        flags.SetValue("Flags","00510");
        Apply("hidden",mouse,sticky);
        check(m.All(t=>(string)input.GetValue(t.ValueName)=="0")&&(string)flags.GetValue("Flags")=="506","mouse group and SKF_HOTKEYACTIVE");
        check(store.Inspect(os).Single(x=>x.Id==mouse) is {MatchesDesired:true,MatchesAfter:true,Drift:false},"readback and desired");
        explorer.SetValue(hidden.ValueName,0);
        check(store.Inspect(os with {Ubr=4}).Single(x=>x.Id=="hidden") is
            {Drift:true,MatchesBefore:true,BuildChanged:true,Conflict:false},"drift before and UBR");
        check(store.Inspect(new(26200,3)).Single(x=>x.Id==mouse).BuildChanged,"build changed");
        var initial=store.Operations()["hidden"].OperationId;
        check(store.Inspector(true)(TweakCatalog.Active("hidden"),[zero],false)==null,"mask inspector");
        var retry=store.Execute(Plan("hidden","extensions"),false,os,default,(id,i)=>{if(id=="extensions")throw new IOException();});
        check(retry[0].Status=="compensated"&&io.Read(hidden)==zero&&store.Operations()["hidden"].OperationId==initial,"preserve history on failed drift repair");
        check(RunPlan(false,"hidden").Single().Status=="ok"&&store.Operations()["hidden"].OperationId==initial,"recover drift");
        explorer.SetValue(hidden.ValueName,9);
        reject(()=>Plan("hidden"),"cannot overwrite conflict");
        var undo=RunPlan(true,"hidden",mouse,sticky);
        check(undo.Select(x=>x.Status).SequenceEqual(["conflict","ok","ok"])&&(int)explorer.GetValue(hidden.ValueName)==9,"isolated bulk conflict");
        check(m.Select(t=>io.Read(t)).SequenceEqual(old)&&(string)flags.GetValue("Flags")=="00510","exact raw group restore");
        explorer.SetValue(hidden.ValueName,1);
        Undo("hidden");
        check(io.Read(hidden)==zero,"exact DWORD restore");
        var failed=store.Execute(Plan("hidden",mouse),false,os,default,(id,i)=>{if(i==1)throw new IOException();});
        check(failed.Select(x=>x.Status).SequenceEqual(["compensated","failed"])&&io.Read(hidden)==zero&&
            m.Select(t=>io.Read(t)).SequenceEqual(old)&&store.Operations().Count==0,"reverse compensation inside group");
        using var stop=new CancellationTokenSource();
        var stopped=store.Execute(Plan(mouse),false,os,stop.Token,(id,i)=>{if(i==2)stop.Cancel();});
        check(stopped.Single().Status=="cancelled"&&m.Select(t=>io.Read(t)).SequenceEqual(old),"cancel restores group");
        var partial=store.Execute(Plan(mouse),false,os,default,(id,i)=>{
            if(i==2)throw new IOException();
        });
        check(partial.Single().Status=="failed"&&m.Select(t=>io.Read(t)).SequenceEqual(old)&&
            store.Operations().Count==0,"two writes rolled back byte for byte");
        var swapped=Plan("hidden");
        explorer.SetValue(hidden.ValueName,new byte[]{0,0,0,0},RegistryValueKind.Binary);
        check(store.Execute(swapped,false,os,default).Single().Status=="conflict"&&
            explorer.GetValueKind(hidden.ValueName)==RegistryValueKind.Binary&&
            ((byte[])explorer.GetValue(hidden.ValueName)).SequenceEqual(new byte[4]),"same bytes different type after prepare");
        reject(()=>Plan("hidden"),"REG_BINARY refused");
        explorer.SetValue(hidden.ValueName,"wrong");
        reject(()=>Plan("hidden"),"unexpected type");
        explorer.SetValue(hidden.ValueName,0);
        var changed=store.Execute(Plan("hidden",mouse),false,os,default,(id,i)=>{
            if(i==1){explorer.SetValue(hidden.ValueName,9);throw new IOException();}
        });
        check(changed[0].Status=="conflict"&&(int)explorer.GetValue(hidden.ValueName)==9&&
            m.Select(t=>io.Read(t)).SequenceEqual(old),"compensation preserves foreign write");
        explorer.SetValue(hidden.ValueName,1);
        Undo("hidden");
        var stale=Plan("hidden");
        reject(()=>stale.Verify(os,true),"plan privacy");
        reject(()=>stale.Verify(new(26200,3),false),"plan build");
        reject(()=>(stale with {Until=0}).Verify(os,false),"plan expiry");
        explorer.SetValue(hidden.ValueName,3);
        check(store.Execute(stale,false,os,default).Single().Status=="conflict"&&(int)explorer.GetValue(hidden.ValueName)==3,"stale before");
        var journal=Path.Combine(AppSettings.AppDataDirectory(local),"tweaks-v2.json");
        var original=File.ReadAllText(journal);
        var prepared=Plan("hidden");
        using(var lease=File.Open(journal,FileMode.Open,FileAccess.Read,FileShare.None)){
            bool locked=false;
            try{store.Execute(prepared,false,os,default);}
            catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==32){locked=true;}
            check(locked&&(int)explorer.GetValue(hidden.ValueName)==3,"locked journal blocks writes");
        }
        foreach(var bad in new[]{"{","[]","null","{\"hidden\":null}","{\"hidden\":42}"}){
            File.WriteAllText(journal,bad);
            reject(()=>store.Execute(prepared,false,os,default),"invalid journal blocks execution");
            check(File.ReadAllText(journal)==bad&&(int)explorer.GetValue(hidden.ValueName)==3,"journal and target unchanged");
        }
        File.WriteAllText(journal,original);
        new LegacyFixture(local,prefix).Seed("web");
        reject(()=>Plan(search),"legacy web blocks alias");
        Undo("web");
        check(io.Read(policy).NativeType==null,"legacy web restored");
        var ai=TweakCatalog.All.Single(x=>x.Id=="ai.recall");
        var status=store.Inspect(os).Single(x=>x.Id==ai.Id);
        check(status.UserPolicy=="missingKey"&&status.MachinePolicy=="missingKey"&&status.Reason!=null,"AI read only");
        check(store.Inspector(true)(ai,null,false)==null,"privacy masks diagnostics");
        string Diff(Snapshot value,bool undo)=>System.Text.Json.JsonSerializer.Serialize(
            store.Inspector(false)(TweakCatalog.Active(search),[value],undo));
        check(Diff(new Snapshot(true,1,"AAA="),false).Contains("Unavailable"),"foreign type isolated");
        Apply(search);
        check(Diff(io.Read(policy),true).Contains("\"next\":\"missingValue\""),"undo previews absent value");
        Undo(search);
        // Expanded Windows 11/10 HKCU tweaks round-trip (including Classic Menu empty default value & ancestor cleanup)
        check(TweakCatalog.All.Length==56&&TweakCatalog.All.Count(x=>x.Scope==TweakScope.Hkcu)==53,"53 HKCU tweaks and 3 AI diagnostics");
        string[] navigation=["explorer.ntfsColor","explorer.showAllFolders","input.focusScroll"];
        using(var desktop=root.CreateSubKey(Target("input.focusScroll").SubKey)){
            desktop.SetValue("MouseWheelRouting",2);
            var prior=navigation.Select(id=>io.Read(Target(id))).ToArray();
            Apply(navigation);
            check((int)explorer.GetValue("ShowEncryptCompressedColor")==1&&(int)explorer.GetValue("NavPaneShowAllFolders")==1,
                "Explorer controls are independent HKCU DWORDs");
            check((int)desktop.GetValue("MouseWheelRouting")==0,"wheel stays on focused window");
            Undo(navigation);
            check(prior.SequenceEqual(navigation.Select(id=>io.Read(Target(id)))),"restore missing and existing values exactly");
        }
        var classicTarget=Target("explorer.classicMenu");
        check(!io.Read(classicTarget).KeyExists,"classic menu key initially absent");
        Apply("explorer.classicMenu","explorer.noClipchampMenu","ux.snappyMenus","ux.fastShutdown","ux.disableTransparency",
            "gaming.disableGameDvr","gaming.disableFsoGlobal","privacy.noTips","privacy.noLockTips","privacy.noFinishSetupNag");
        check(io.Read(classicTarget)==new Snapshot(true,1,"AAA="),"classic menu creates empty default REG_SZ");
        var classicDiff=System.Text.Json.JsonSerializer.Serialize(
            store.Inspector(false)(TweakCatalog.Active("explorer.classicMenu"),[io.Read(classicTarget)],true));
        check(classicDiff.Contains("(Default)"),"classic menu diff labels empty default value");
        Undo("explorer.classicMenu","explorer.noClipchampMenu","ux.snappyMenus","ux.fastShutdown","ux.disableTransparency",
            "gaming.disableGameDvr","gaming.disableFsoGlobal","privacy.noTips","privacy.noLockTips","privacy.noFinishSetupNag");
        check(!io.Read(classicTarget).KeyExists&&!io.Read(Target("explorer.noClipchampMenu")).KeyExists,
            "classic menu and clipchamp undo remove created subtrees");
        using(var fkeys=root.CreateSubKey(Target("input.noFilterKeysPrompt").SubKey))
        using(var tkeys=root.CreateSubKey(Target("input.noToggleKeysPrompt").SubKey)){
            fkeys.SetValue("Flags","126");
            tkeys.SetValue("Flags","62");
            Apply("input.noFilterKeysPrompt","input.noToggleKeysPrompt");
            check((string)fkeys.GetValue("Flags")=="122"&&(string)tkeys.GetValue("Flags")=="58","filter and toggle keys clear bit 4");
            Undo("input.noFilterKeysPrompt","input.noToggleKeysPrompt");
            check((string)fkeys.GetValue("Flags")=="126"&&(string)tkeys.GetValue("Flags")=="62","filter and toggle keys restore original Flags");
        }
        reject(()=>Plan(ai.Id),"AI cannot apply");
        reject(()=>store.Prepare(["taskbar.endTask"],false,false,new(19045,0)),"build matrix");
        var profile=TweakCatalog.Export([mouse,sticky]);
        Request Parse(string method,object data)=>Rpc.Parse(Rpc.Page,System.Text.Json.JsonSerializer.Serialize(
            new {jsonrpc="2.0",id=1,method="tweaks."+method,@params=data}));
        reject(()=>Parse("execute",new {planId=Guid.NewGuid()}),"explicit confirmation required");
        check(Parse("refresh",new {}).Method=="tweaks.refresh","shell refresh contract");
        check(Parse("prepare",new {action="apply",ids=new[]{mouse}}).Method=="tweaks.prepare"&&
            Parse("import",new {profile}).Method=="tweaks.import"&&
            Parse("execute",new {planId=Guid.NewGuid(),confirmed=true}).Method=="tweaks.execute","RPC contracts");
        reject(()=>Parse("prepare",new {action="apply",ids=new[]{mouse,mouse}}),"duplicate RPC ids");
        reject(()=>Parse("prepare",new {action="apply",ids=new[]{@"Software\Other"}}),"arbitrary RPC path");
        check(TweakCatalog.Import(profile).SequenceEqual([mouse,sticky]),"profile round trip");
        foreach(var bad in new[]{"{","{}",profile+"{}",profile.Replace(mouse,sticky),profile.Replace(mouse,"web"),
            profile.Replace(mouse,ai.Id),profile.Replace("1","2"),profile.Replace("{","{\"path\":\"x\","),
            profile.Replace("{","{\"schema\":1,"),profile+new string(' ',32768),
            profile.Replace(mouse,string.Join("\",\"",Enumerable.Repeat(mouse,65)))})
            reject(()=>TweakCatalog.Import(bad),"invalid profile");

        // Regression checks: build matrix, real HKCU consumer/feedback keys, all 6 legacy overlaps, drift-repair conflict stage
        check(TweakCatalog.Active("explorer.classicMenu").Compatible(22000)&&
              !TweakCatalog.Active("explorer.classicMenu").Compatible(19045)&&
              TweakCatalog.Active("taskbar.clockSeconds").Compatible(22621)&&
              !TweakCatalog.Active("taskbar.clockSeconds").Compatible(22000)&&
              TweakCatalog.Active("taskbar.endTask").Compatible(22631)&&
              !TweakCatalog.Active("taskbar.endTask").Compatible(22621)&&
              TweakCatalog.Active("extensions").Compatible(19044),
            "TweakCatalog build matrix supports Win11 21H2/22H2/23H2 and Win10 LTSC accurately");
        var consumerTargets=TweakCatalog.Active("privacy.noConsumerFeatures").Targets;
        var feedbackTargets=TweakCatalog.Active("privacy.noFeedbackPrompts").Targets;
        check(consumerTargets.Length==3&&consumerTargets.All(t=>t.SubKey.EndsWith("ContentDeliveryManager",StringComparison.Ordinal))&&
              feedbackTargets.Length==1&&feedbackTargets[0].ValueName=="NumberOfSIUFInPeriod",
            "Consumer features and feedback tweaks target real working HKCU values without REG_QWORD conflict");
        foreach(var (legacy,modern) in new[]{("extensions","extensions"),("hidden","hidden"),("web","explorer.searchHistory"),
            ("classic","explorer.classicMenu"),("animations","ux.snappyMenus"),("settings","privacy.noTips"),
            ("lock","privacy.noLockTips"),("ads","privacy.advertisingId")}){
            new LegacyFixture(local,prefix).Seed(legacy);
            reject(()=>Plan(modern),"legacy "+legacy+" blocks overlapping "+modern);
            Undo(legacy);
        }
        explorer.SetValue(hidden.ValueName,0);
        Apply("hidden");
        explorer.SetValue(hidden.ValueName,0); // drift
        var driftConflict=store.Execute(Plan("hidden","extensions"),false,os,default,(id,i)=>{
            if(id=="extensions"){explorer.SetValue(hidden.ValueName,7);throw new IOException();}
        });
        check(driftConflict[0].Status=="conflict"&&store.Operations()["hidden"].Stage=="conflict",
            "Drift repair compensation conflict updates journal stage to conflict");
        explorer.SetValue(hidden.ValueName,1);
        Undo("hidden");
    }
}
