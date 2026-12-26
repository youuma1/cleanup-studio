using System.Collections.Generic;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    Dictionary<Guid,object> hubItems=new();
    readonly TweakHistoryStore tweaks=new(Workflow.Local);
    (Guid Id,long Until,string Action,object[] Rows) hubPlan;
    bool includeUnknown,post;
    static Guid AddRow(Dictionary<Guid,object> items,object row){
        var id=Guid.NewGuid();
        items.Add(id,row);
        return id;
    }
    internal static (long Bytes,string Status) SummarizeLeftoverQuarantine(ScanEntry[] batch,LeftoverRecycleResult result){
        var moved=result.Moved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        long bytes=batch.Where(b=>moved.Contains(b.Path)).Sum(b=>b.SizeBytes>0?b.SizeBytes:b.Length);
        string status=result.Cancelled?"cancelled":result.Moved.Count==batch.Length?"ok":result.Moved.Count>0?"partial":"failed";
        return (bytes,status);
    }
    static object Leftovers(Dictionary<Guid,object> items,CancellationToken token,InstalledAppEntry app=null){
        var rules=new Exclusions(Workflow.Local,home);
        var entries=app!=null?LeftoverScanner.ScanForRemovedApp(app,rules.Matches,token).Candidates:
            LeftoverScanner.Scan(rules.Matches,token);
        return entries.Select(x=>new {id=AddRow(items,x),name=x.Path,bytes=x.SizeBytes,files=x.FileCount,
            days=Math.Max(0,(int)(DateTime.UtcNow-x.LastWriteUtc).TotalDays)}).ToArray();
    }
    async Task<(Dictionary<Guid,object> Items,object Payload)> ListHub(string tab,bool showUnknown,CancellationToken token){
        var items=new Dictionary<Guid,object>();
        object payload=tab switch {
            "undo"=>Timeline(items),
            "apps"=>InstalledAppsManager.LoadAll(token).Select(x=>{
                bool canLaunch=InstalledAppsManager.CanLaunchUninstall(x,out var blockReason);
                return new {id=AddRow(items,x),name=x.DisplayName,
                    info=x.Publisher+" · "+x.DisplayVersion+" · "+x.Scope,date=x.InstallDateFormatted,sort=x.InstallDate,
                    bytes=x.EstimatedSizeBytes,blocked=!canLaunch,
                    reason=blockReason=="shell-wrapper"?"Blocked shell wrapper uninstall":null};
            }).ToArray(),
            "left"=>Leftovers(items,token),
            "startup"=>new StartupManager().LoadAll().Select(x=>new {id=AddRow(items,x),name=x.Name,
                info=string.IsNullOrWhiteSpace(x.Publisher)?x.Source.ToString()+" · "+x.Command:x.Source.ToString()+" · "+x.Publisher+" · "+x.Command,
                on=x.Enabled,broken=!x.FileExists,admin=x.RequiresAdmin,critical=x.IsCritical}).ToArray(),
            "appx"=>(await StoreApp.Query(token)).Select(x=>new {id=AddRow(items,x),name=x.Name,info=x.Family,risk=x.Risk}).ToArray(),
            "storage"=>new {rows=Array.Empty<object>(),storage=SystemStorageAnalyzer.Explain(token),readiness=Readiness.Check()},
            "pins"=>await ListPins(items,token),
            "history"=>WinGet.ReadHistory().OrderByDescending(x=>x.Utc).Select(x=>new {id=AddRow(items,x),name=x.Name,
                info=x.Id+" · "+x.FromVersion+" → "+x.ToVersion,date=x.Utc,on=x.Success,key=x.Id}).ToArray(),
            "winget"=>await ListWinGet(items,showUnknown,token),
            _=>throw new FormatException()
        };
        return (items,payload);
    }
    static async Task<object> ListPins(Dictionary<Guid,object> items,CancellationToken token){
        var pins=await WinGet.ListPinnedAsync(token);
        if(!pins.Supported)throw new IOException();
        return pins.Pins.Select(x=>new {id=AddRow(items,x),name=x.Name,info=x.Id+" · "+x.Version}).ToArray();
    }
    static async Task<object> ListWinGet(Dictionary<Guid,object> items,bool showUnknown,CancellationToken token){
        var scan=await WinGet.Check(token,showUnknown);
        return new {worker=AddRow(items,"export"),rows=scan.Packages.Select(x=>new {id=AddRow(items,x),name=x.Id,
            info=x.Installed+" → "+x.Available,key=x.Id,on=x.Pinned}).ToArray()};
    }
    async Task<object> Hub(Request req,CancellationToken token){
        var p=req.Data;
        var plan=hubPlan;
        hubPlan=default;
        if(req.Method=="hub.list"){
            hubItems=new();
            post=false;
            bool showUnknown=p.GetProperty("unknown").GetBoolean();
            includeUnknown=showUnknown;
            string tab=p.GetProperty("tab").GetString();
            var (snapshot,payload)=await Task.Run(()=>ListHub(tab,showUnknown,token),token);
            token.ThrowIfCancellationRequested();
            hubItems=snapshot;
            return payload;
        }
        if(req.Method=="hub.prepare"){
            var ids=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().ToArray();
            if(ids.Length==0||ids.Any(id=>!hubItems.ContainsKey(id)))throw new InvalidOperationException();
            var items=ids.Select(id=>hubItems[id]).ToArray();
            hubPlan=(Guid.NewGuid(),Environment.TickCount64+60000,p.GetProperty("action").GetString(),items);
            return new {planId=hubPlan.Id};
        }
        if(plan.Id==Guid.Empty||p.GetProperty("planId").GetGuid()!=plan.Id||Environment.TickCount64>plan.Until)throw new InvalidOperationException();
        var rows=plan.Rows;
        var action=plan.Action;
        if(action=="rollback"){
            hubItems=new();
            post=false;
            return await Rollback((UndoRow)rows.Single(),token);
        }
        if(action=="show"){
            var d=await WinGet.ShowPackageAsync(((Package)rows.Single()).Id,token);
            if(!d.Success)throw new IOException();
            return new {details=string.Join("\n",d.Publisher,d.Version,d.License,d.Homepage,d.Description)};
        }
        if(action=="export"&&rows.Single() is "export"){
            using var dialog=new SaveFileDialog{Filter="JSON|*.json",FileName="packages.json",DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
            if(await WinGet.ExportPackagesAsync(dialog.FileName,token)!=null)throw new IOException();
            return true;
        }
        if(action=="update"){
            if(!p.TryGetProperty("confirmed",out var ok)||!ok.GetBoolean())throw new OperationCanceledException();
            var packages=rows.Cast<Package>().ToArray();
            string preview=prefs.Privacy?"":string.Join("\n",packages.Take(12).Select(x=>x.Id));
            if(!Ask("WinGet · "+L.T("Update")+" × "+packages.Length+"?\n"+preview)||Environment.TickCount64>=plan.Until)
                throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
            hubItems=new();
            post=false;
            // Capture the UI synchronization context before starting the WinGet worker.
            var bar=activity;
            var updates=await WinGet.Update(packages,token,new Progress<(int step,int total,string name)>(p=>{
                if(!operations.Active(req.Id))return;
                try {
                    bar?.Report($"{p.step-1}/{p.total}");
                    Notify("package",new{p.step,p.total,name=prefs.Privacy?"••••":p.name},req.Id);
                } catch(Exception error){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
            }),includeUnknown:includeUnknown);
            var session=Guid.NewGuid().ToString();
            var entries=updates.Select(u=>new WinGetHistoryEntry{Utc=DateTime.UtcNow.ToString("O"),SessionId=session,
                Id=u.Package.Id,Name=u.Package.Name,FromVersion=u.Package.Installed,ToVersion=u.Package.Available,
                Source=u.Package.Source,Success=u.State is PackageUpdateState.Updated or PackageUpdateState.Current ||
                    (u.State==PackageUpdateState.RebootRequired && u.ErrorCode is WinGet.RebootRequiredToFinish or WinGet.ErrorSuccessRebootRequired),
                Message=u.State.ToString()}).ToArray();
            bool historySaved=true;
            try { await Task.Run(()=>WinGet.AppendHistory(entries),CancellationToken.None); }
            catch(Exception error) {
                historySaved=false;
                System.Diagnostics.Debug.WriteLine(error.GetType().Name);
            }
            return new {historySaved,done=entries.Count(x=>x.Success),results=rows.Cast<Package>().Select((pkg,i)=>new {
                name=prefs.Privacy?"••••":pkg.Name,state=updates.ElementAtOrDefault(i)?.State.ToString()??"Skipped",
                code=updates.ElementAtOrDefault(i)?.ErrorCode}).ToArray()};
        }
        string title=action switch {
            "uninstall"=>L.T("Run uninstaller?"),
            "move"=>L.T("Move to quarantine?"),
            "toggle"=>L.T("Change startup state?"),
            "pin" or "unpin"=>"WinGet "+L.T(action switch{"pin"=>"Pin","unpin"=>"Unpin",_=>"Update"})+"?",
            "remove"=>L.T("Remove for this user? Reinstall via Store or WinGet."),
            _=>throw new FormatException()
        };
        var names=rows.Select(x=>x switch {InstalledAppEntry a=>a.DisplayName,ScanEntry e=>e.Path,StartupItem s=>s.Name,
            StoreApp a=>a.Name,DriveRecycleInfo d=>d.RootPath,Package u=>u.Id,PinnedPackage b=>b.Id,_=>""});
        if(!Ask(title+" ("+rows.Length+")\n"+(prefs.Privacy?"":string.Join("\n",names.Take(12)))))throw new OperationCanceledException();
        if(Environment.TickCount64>=plan.Until)throw new OperationCanceledException();
        bool allowRecent=post;
        hubItems=new();
        post=false;
        if(action=="toggle")return await Toggle((StartupItem)rows.Single(),null);
        if(action=="uninstall"){
            var app=(InstalledAppEntry)rows.Single();
            var (snapshot,leftovers,scanFailed)=await Task.Run(async ()=>{
                var live=InstalledAppsManager.LoadAll(token).Single(x=>x.RegistryKeyName==app.RegistryKeyName&&x.Scope==app.Scope&&
                    x.UninstallString==app.UninstallString&&x.DisplayName==app.DisplayName&&!string.IsNullOrWhiteSpace(x.UninstallString));
                var result=await InstalledAppsManager.LaunchUninstall(live,token);
                if(!result.Completed||result.ExitCode is not (0 or 3010))throw new IOException();
                auditLog.Append("uninstall",1,Math.Max(0,live.EstimatedSizeBytes),"ok",false,live.DisplayName);
                var next=new Dictionary<Guid,object>();
                try{
                    return (next,Leftovers(next,token,app),false);
                }catch(Exception error) when(error is OperationCanceledException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                    return (new Dictionary<Guid,object>(),(object)Array.Empty<object>(),true);
                }
            },token);
            hubItems=snapshot;
            post=!scanFailed;
            return new {rows=leftovers,scanFailed};
        }

        return await Task.Run<object>(async ()=>{
            switch(action){
                case "move":{
                    var rules=new Exclusions(Workflow.Local,home);
                    if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                    var batch=rows.Cast<ScanEntry>().ToArray();
                    var res=LeftoverScanner.Quarantine(batch,rules.Matches,token,rules,allowRecent:allowRecent);
                    var summary=SummarizeLeftoverQuarantine(batch,res);
                    auditLog.Append("leftovers",res.Moved.Count,summary.Bytes,summary.Status,true,"leftovers");
                    return new {done=res.Moved.Count};
                }
                case "remove":foreach(var app in rows.Cast<StoreApp>())await StoreApp.Query(token,app);break;
                case "pin":if(await WinGet.PinPackageAsync(((Package)rows.Single()).Id,token)!=null)throw new IOException();break;
                case "unpin":if(await WinGet.UnpinPackageAsync(((PinnedPackage)rows.Single()).Id,token)!=null)throw new IOException();break;
                default:throw new FormatException();
            }
            return true;
        });
    }
}
