using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Threading;

namespace CleanupStudio;
internal sealed partial class Shell {
    TweakHistoryStore.Plan tweakPlan;
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr window,uint message,UIntPtr parameter,string area,uint flags,uint timeout,out UIntPtr result);
    object TweakRows(){
        var inspect=tweaks.Inspector(prefs.Privacy);
        var os=WindowsBuild.Current();
        return tweaks.Inspect(os).Select(s=>{
            var d=TweakCatalog.All.Single(x=>x.Id==s.Id);
            return new JObj{["id"]=s.Id,["diff"]=inspect(d,s.Values,false),["user"]=prefs.Privacy?null:s.UserPolicy,["machine"]=prefs.Privacy?null:s.MachinePolicy,
                ["category"]=d.Category.ToString(),["scope"]=d.Scope.ToString(),["revision"]=d.Revision,["refresh"]=d.HintKey,
                ["compatible"]=d.Compatible(os.Build),["osBuild"]=os.Build,["ubr"]=os.Ubr,["privacy"]=d.Category==TweakCategory.Privacy,
                ["on"]=s.On,["saved"]=s.Saved,["conflict"]=s.Conflict,["blocked"]=s.Reason!=null||s.Conflict||s.Saved&&(!s.Drift||s.Stage!="applied"),["reason"]=s.Reason,
                ["drift"]=s.Drift,["buildChanged"]=s.BuildChanged,["before"]=s.MatchesBefore,["after"]=s.MatchesAfter,["desired"]=s.MatchesDesired,["stage"]=s.Stage};
        }).ToArray();
    }
    object PrepareTweaks(string[] ids,bool undo){
        tweakPlan=null;
        var plan=tweaks.Prepare(ids,undo,prefs.Privacy,WindowsBuild.Current());
        var inspect=tweaks.Inspector(plan.Privacy);
        var rows=plan.Items.Select(x=>new JObj{["id"]=x.Id,["conflict"]=x.Conflict,["diff"]=inspect(TweakCatalog.Active(x.Id),x.Before,undo)}).ToArray();
        tweakPlan=plan;
        return new JObj{["planId"]=plan.Id,["rows"]=rows,["ids"]=ids,["osBuild"]=plan.OsBuild.Build,["ubr"]=plan.OsBuild.Ubr,["privacyMode"]=plan.Privacy,["ttl"]=60};
    }
    async Task<object> ExecuteTweaks(Guid id,CancellationToken token){
        var plan=tweakPlan;
        tweakPlan=null;
        if(plan?.Id!=id)throw new InvalidOperationException();
        token.ThrowIfCancellationRequested();
        plan.Verify(WindowsBuild.Current(),prefs.Privacy);
        TweakHistoryStore.Result[] rows=null;
        await Task.Run(()=>DuplicateQuarantineService.Locked(()=>
            rows=tweaks.Execute(plan,prefs.Privacy,WindowsBuild.Current(),token)),token);
        int done=rows.Count(x=>x.Status is "ok" or "unchanged" or "retained");
        auditLog.Append("tweak",done,0,done==rows.Length?"ok":"failed",true,plan.Undo?"undo":"apply");
        return TweakResultWire(done,rows);
    }
    internal static object TweakResultWire(int done,TweakHistoryStore.Result[] rows)=>new JObj{["done"]=done,["results"]=rows.Select(x=>new JObj{["id"]=x.Id,["status"]=x.Status})};
    async Task<object> TweakRpc(Request req,CancellationToken token){
        var p=req.Data;
        string[] Ids()=>p.GetProperty("ids").EnumerateArray().Select(i=>i.GetString()).ToArray();
        return req.Method switch {
            "tweaks.list" or "tweaks.recheck"=>await Task.Run(()=>TweakRows(),token),
            "tweaks.refresh"=>await Task.Run(()=>SendMessageTimeoutW(new IntPtr(0xffff),0x1a,UIntPtr.Zero,"ShellState",2,150,out _)!=IntPtr.Zero,token),
            "tweaks.prepare"=>PrepareTweaks(Ids(),p.GetProperty("action").GetString() switch {"undo"=>true,"apply"=>false,_=>throw new FormatException()}),
            "tweaks.execute"=>await ExecuteTweaks(p.GetProperty("planId").GetGuid(),token),
            "tweaks.export"=>new JObj{["profile"]=TweakCatalog.Export(Ids())},
            "tweaks.import"=>new JObj{["ids"]=TweakCatalog.Import(p.GetProperty("profile").GetString())},
            _=>throw new FormatException()
        };
    }
}
