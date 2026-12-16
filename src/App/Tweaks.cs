using System.Threading;

namespace CleanupStudio;
internal sealed partial class Shell {
    TweakHistoryStore.Plan tweakPlan;
    internal static string TweakInfo(Definition d,TweakHistoryStore.Inspection s,bool privacy){
        if(privacy)return null;
        var diagnostic=d.Scope==TweakScope.ReadOnlyDiagnostic;
        return diagnostic?$"HKCU = {s.UserPolicy} / HKLM = {s.MachinePolicy}":
            string.Join(", ",d.Targets.Select(t=>@"HKCU\"+t.SubKey+@"\"+t.ValueName+" → "+
                (t.ClearMask!=0?"& ~0x0004":t.ValueKind==Microsoft.Win32.RegistryValueKind.String?"\"0\"":BitConverter.ToInt32(t.TargetBytes.AsSpan()).ToString())));
    }
    object TweakRows(bool hub){
        var os=WindowsBuild.Current();
        return tweaks.Inspect(os).Select(s=>{
            var d=TweakCatalog.All.Single(x=>x.Id==s.Id);
            return new {id=hub?AddRow(d).ToString():s.Id,label=s.Id,name=s.Id,info=TweakInfo(d,s,prefs.Privacy),
                category=d.Category.ToString(),scope=d.Scope.ToString(),revision=d.Revision,refresh=d.HintKey,
                compatible=d.Compatible(os.Build),osBuild=os.Build,ubr=os.Ubr,privacy=d.Category==TweakCategory.Privacy,
                on=s.On,saved=s.Saved,conflict=s.Conflict,blocked=s.Reason!=null||s.Saved,reason=s.Reason,
                drift=s.Drift,buildChanged=s.BuildChanged,before=s.MatchesBefore,after=s.MatchesAfter,desired=s.MatchesDesired,stage=s.Stage};
        }).ToArray();
    }
    object PrepareTweaks(string[] ids,bool undo){
        tweakPlan=null;
        var plan=tweaks.Prepare(ids,undo,prefs.Privacy,WindowsBuild.Current());
        tweakPlan=plan;
        return new {planId=plan.Id,ids,osBuild=plan.OsBuild.Build,ubr=plan.OsBuild.Ubr,privacyMode=plan.Privacy,ttl=60};
    }
    async Task<object> ExecuteTweaks(Guid id,CancellationToken token){
        var plan=tweakPlan;
        tweakPlan=null;
        if(plan?.Id!=id)throw new InvalidOperationException();
        plan.Verify(WindowsBuild.Current(),prefs.Privacy);
        var title=L.T(plan.Undo?"Restore HKCU values?":"Apply HKCU changes?");
        if(!Ask(title+" ("+plan.Items.Length+")\n"+string.Join("\n",plan.Items.Select(x=>L.T(x.Id switch {"hidden"=>"Show hidden files","extensions"=>"Show file extensions",_=>x.Id})))))
            throw new OperationCanceledException();
        TweakHistoryStore.Result[] rows=null;
        await Task.Run(()=>DuplicateQuarantineService.Locked(()=>
            rows=tweaks.Execute(plan,prefs.Privacy,WindowsBuild.Current(),token)),token);
        int done=rows.Count(x=>x.Status is "ok" or "unchanged" or "retained");
        auditLog.Append("tweak",done,0,done==rows.Length?"ok":"failed",true,plan.Undo?"undo":"apply");
        return new {done,results=rows.Select(x=>new {id=x.Id,status=x.Status})};
    }
    async Task<object> TweakRpc(Request req,CancellationToken token){
        var p=req.Data;
        string[] Ids()=>p.GetProperty("ids").EnumerateArray().Select(i=>i.GetString()).ToArray();
        return req.Method switch {
            "tweaks.list" or "tweaks.recheck"=>await Task.Run(()=>TweakRows(false),token),
            "tweaks.prepare"=>PrepareTweaks(Ids(),p.GetProperty("action").GetString() switch {"undo"=>true,"apply"=>false,_=>throw new FormatException()}),
            "tweaks.execute"=>await ExecuteTweaks(p.GetProperty("planId").GetGuid(),token),
            "tweaks.export"=>new {profile=TweakCatalog.Export(Ids())},
            "tweaks.import"=>new {ids=TweakCatalog.Import(p.GetProperty("profile").GetString())},
            _=>throw new FormatException()
        };
    }
}
