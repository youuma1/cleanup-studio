using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Collections.Generic;
using System.Threading;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal record Previous(bool Enabled,DateTime Utc);
    internal record UndoRow(string Kind,string Key,string Name,DateTime Utc,StartupItem Startup=null,bool Conflict=false,Guid? OperationId=null,QuarantineEntry[] Members=null);
    readonly HistoryFile<Previous> startupLog=new(AppSettings.AppDataDirectory(Workflow.Local),"startup-history.json");
    internal static string Identity(StartupItem x)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new JObj{["Source"]=x.Source,["ApprovedValueName"]=x.ApprovedValueName,["Command"]=x.Command,["RequiresAdmin"]=x.RequiresAdmin})));
    internal static IEnumerable<UndoRow> StartupRows(IEnumerable<StartupItem> items,Dictionary<string,Previous> log){
        foreach(var x in items)
            if(!x.IsCritical && log.TryGetValue(Identity(x),out var prev)&&prev.Enabled!=x.Enabled)
                yield return new("startup",Identity(x),x.Name,prev.Utc,x);
    }
    internal static List<UndoRow> BuildTimeline(IEnumerable<StartupItem> startups,Dictionary<string,Previous> startupHistory,TweakHistoryStore tweakStore,QuarantineStore vaultStore){
        var rows=StartupRows(startups,startupHistory).ToList();
        var operations=tweakStore.Operations();
        if(operations.Count!=0){
            var states=tweakStore.Inspect(WindowsBuild.Current()).ToDictionary(x=>x.Id);
            foreach(var (id,op) in operations)
                rows.Add(new("tweak",id,id,op.Utc,null,!states.TryGetValue(id,out var state)||state.Conflict,op.OperationId));
        }
        var dates=tweakStore.Dates();
        foreach(var t in TweakHistoryStore.Catalog){
            if(!dates.TryGetValue(t.Id,out var utc))continue;
            bool conflict=false;
            try{conflict=tweakStore.Status(t).Conflict;}catch{conflict=true;}
            rows.Add(new("tweak",t.Id,t.Id,utc,null,conflict));
        }
        foreach(var group in vaultStore.ListEntries(out _).GroupBy(QuarantineStore.GroupKey)){
            var x=group.First();
            if(DateTime.TryParse(x.QuarantinedAtUtc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var utc))
                rows.Add(new("vault",x.Id,x.OriginalPath,utc,Members:group.ToArray()));
        }
        return rows.OrderByDescending(x=>x.Utc).ToList();
    }
    internal static string TimelineLink(UndoRow row)=>row.Kind=="history"?null:AuditLogStore.Link(row.Kind,
        row.Members is {Length:>0}?QuarantineStore.GroupKey(row.Members[0]).Key:row.Key);

    internal static object TimelineRow(Guid id,UndoRow row)=>new JObj {
        ["id"]=id,["kind"]=row.Kind,["name"]=row.Name,["utc"]=row.Utc,["enabled"]=row.Startup?.Enabled,
        ["conflict"]=row.Conflict,["undoKey"]=TimelineLink(row)
    };

    object Timeline(Dictionary<Guid,object> target){
        var rows=BuildTimeline(new StartupManager().LoadAll(),startupLog.Load(),tweaks,QuarantineStore.Default());
        if(!prefs.Privacy){
            foreach(var pair in regHistory.Load()){
                try{
                    var r=ReadReg(pair.Key,pair.Value);
                    rows.Add(new("reg",pair.Key,Path.GetFileName(r.Kind=="shellnew"?Path.GetDirectoryName(r.Key):r.Key),pair.Value.Utc));
                }catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){continue;}
            }
            foreach(var pair in aiRelocationLog.Load()){
                bool intact=FileGuard.TryReadJunctionTarget(pair.Value.SourcePath,out var resolved)&&
                    string.Equals(resolved.TrimEnd('\\'),pair.Value.TargetPath.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
                rows.Add(new("reloc",pair.Key,$"{pair.Value.Platform} · {pair.Value.Name}",pair.Value.Utc,Conflict:!intact));
            }
        }
        foreach(var entry in auditLog.Load(true)){
            if(DateTime.TryParse(entry.Utc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var utc))
                rows.Add(new("history",entry.Id,$"{entry.Kind} · {entry.Status} · {entry.Count}",utc));
        }
        return rows.OrderByDescending(x=>x.Utc).Select(x=>TimelineRow(AddRow(target,x),x)).ToArray();
    }
    internal static async Task<string> ToggleCore(StartupItem item,DateTime? undo,Func<StartupItem[]> loadAll,
        Func<StartupItem,Task> applyChange,HistoryFile<Previous> history){
        var key=Identity(item);
        var current=loadAll().FirstOrDefault(x=>!x.IsCritical&&Identity(x)==key&&item.Enabled==x.Enabled);
        if(current==null)return undo.HasValue?"missing":throw new InvalidOperationException();
        var log=history.Load();
        if(undo.HasValue&&(!log.TryGetValue(key,out var saved)||saved.Utc!=undo||saved.Enabled==current.Enabled))return "missing";
        bool before=current.Enabled;
        await applyChange(current);
        if(!loadAll().Any(x=>Identity(x)==key&&x.Enabled!=before))throw new IOException();
        log=history.Load();
        if(undo.HasValue)log.Remove(key);
        else log[key]=new(before,DateTime.UtcNow);
        history.Save(log);
        return "ok";
    }
    async Task<string> Toggle(StartupItem item,DateTime? undo,CancellationToken token=default){
        var manager=new StartupManager();
        return await ToggleCore(item,undo,manager.LoadAll,async current=>{
            if(current.Source==StartupSource.ScheduledTask){
                if(!current.IsUserTask||current.IsCritical)throw new InvalidOperationException();
                string prompt=current.Enabled?L.T("Disable user scheduled task (XML backup saved)?"):L.T("Enable user scheduled task?");
                if(!Ask($"{prompt}\n{current.Location}\n{current.Command}"))throw new OperationCanceledException();
                await Task.Run(()=>{
                    StartupManager.ToggleUserTaskCore(current,!current.Enabled,
                        AppSettings.AppDataDirectory(Workflow.Local),
                        StartupManager.ExportTaskXml,
                        StartupManager.ChangeTaskState,
                        null,(id,sha)=>{
                            var journal=new HistoryFile<RegBackup>(AppSettings.AppDataDirectory(Workflow.Local),"task-undo.json");
                            var entries=journal.Load();
                            entries.Add(id,new(DateTime.UtcNow,sha));
                            journal.Save(entries);
                        });
                },token);
            }else if(current.RequiresAdmin)await StartupApproval.Start(current,Ru,prefs.Privacy,token);
            else manager.SetEnabled(current,!current.Enabled);
        },startupLog);
    }
    internal static string RollbackNonStartup(UndoRow row,TweakHistoryStore tweakStore,QuarantineStore vaultStore,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(row.Kind=="tweak"){
            if(row.OperationId!=null){
                var log=tweakStore.Operations();
                if(log.GetValueOrDefault(row.Key)?.OperationId!=row.OperationId)return "missing";
                return tweakStore.Restore(log,row.Key,null,false).Status;
            }
            var dates=tweakStore.Dates();
            if(!dates.TryGetValue(row.Key,out var utc)||utc!=row.Utc)return "missing";
            var tweak=TweakHistoryStore.Catalog.FirstOrDefault(x=>x.Id==row.Key);
            if(tweak==null)return "missing";
            try{
                if(tweakStore.Status(tweak).Conflict)return "conflict";
                tweakStore.RestoreLegacy(row.Key);
                return "ok";
            }catch(InvalidOperationException){return "conflict";}
            catch(KeyNotFoundException){return "missing";}
        }
        if(row.Kind=="vault"){
            var entries=vaultStore.ListEntries();
            var entry=entries.FirstOrDefault(x=>
                x.Id==row.Key &&
                DateTime.TryParse(x.QuarantinedAtUtc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var utc) &&
                utc==row.Utc && x.OriginalPath==row.Name);
            if(entry==null)return "missing";
            var group=entries.Where(x=>QuarantineStore.GroupKey(x)==QuarantineStore.GroupKey(entry)).ToArray();
            if(row.Members!=null&&!QuarantineStore.MatchesSelection(group,row.Members))return "conflict";
            foreach(var member in group){
                if(!FileGuard.PathExists(Path.Combine(vaultStore.ItemsDirectory,member.Id)))return "missing";
                if(FileGuard.PathExists(FileGuard.NormalizePath(member.OriginalPath)))return "conflict";
            }
            vaultStore.RestoreEntry(row.Key,token,group);
            return "ok";
        }
        throw new InvalidOperationException();
    }
    async Task<object> Rollback(UndoRow row,CancellationToken token){
        if(row.Kind=="reg")return new JObj {["status"]=RestoreReg(row,token)};
        if(row.Kind=="reloc"){
            string statusReloc=await Task.Run(()=>RollbackRelocation(row.Key,aiRelocationLog,token),token);
            if(statusReloc=="ok")ClearAiScan();
            auditLog.Append("undo",1,0,statusReloc,statusReloc=="ok","reloc");
            return new JObj {["status"]=statusReloc};
        }
        if(row.Kind=="startup"){
            string s=await Toggle(row.Startup,row.Utc,token);
            auditLog.Append("undo",1,0,s,true,"startup");
            return new JObj {["status"]=s};
        }
        string status=await Task.Run(()=>{
            string outcome="ok";
            DuplicateQuarantineService.Locked(()=>{
                outcome=RollbackNonStartup(row,tweaks,QuarantineStore.Default(),token);
            });
            return outcome;
        },token);
        auditLog.Append("undo",1,0,status,true,row.Kind);
        return new JObj {["status"]=status};
    }
}
