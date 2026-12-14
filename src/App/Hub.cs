using System.Collections.Generic;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    readonly Dictionary<Guid,object> hubItems=new();
    readonly TweakHistoryStore tweaks=new(Workflow.Local);
    (Guid Id,long Until,string Action,object[] Rows) hubPlan;
    bool includeUnknown,post;
    Guid AddRow(object row){
        var id=Guid.NewGuid();
        hubItems.Add(id,row);
        return id;
    }
    object Leftovers(CancellationToken token,InstalledAppEntry app=null){
        var rules=new Exclusions(Workflow.Local,home);
        post=app!=null;
        var entries=post?LeftoverScanner.ScanForRemovedApp(app,rules.Matches,token).Candidates:
            LeftoverScanner.Scan(rules.Matches,token);
        return entries.Select(x=>new {id=AddRow(x),name=x.Path,bytes=x.SizeBytes,files=x.FileCount,
            days=Math.Max(0,(int)(DateTime.UtcNow-x.LastWriteUtc).TotalDays)}).ToArray();
    }
    async Task<object> ListHub(string tab,CancellationToken token){
        hubItems.Clear();
        switch(tab){
            case "undo":return Timeline();
            case "apps":return InstalledAppsManager.LoadAll(token).Select(x=>new {id=AddRow(x),name=x.DisplayName,
                info=x.Publisher+" · "+x.DisplayVersion+" · "+x.Scope,date=x.InstallDateFormatted,sort=x.InstallDate,
                bytes=x.EstimatedSizeBytes,blocked=string.IsNullOrWhiteSpace(x.UninstallString)}).ToArray();
            case "left":return Leftovers(token);
            case "startup":return new StartupManager().LoadAll().Select(x=>new {id=AddRow(x),name=x.Name,
                info=x.Source.ToString()+" · "+x.Command,on=x.Enabled,broken=!x.FileExists,admin=x.RequiresAdmin,critical=x.IsCritical}).ToArray();
            case "tweaks":return TweakHistoryStore.Catalog.Select(x=>{
                var s=tweaks.Status(x);
                return new {id=AddRow(x),name=x.Id,info=@"HKCU\"+x.Key+@"\"+x.Name+" → "+JsonSerializer.Serialize(x.Target),
                    privacy=x.Privacy,on=s.Applied,saved=s.Saved,conflict=s.Conflict};
            }).ToArray();
            case "appx":return (await StoreApp.Query(token)).Select(x=>new {id=AddRow(x),name=x.Name,info=x.Family,risk=x.Risk}).ToArray();
            case "storage":{
                var s=SystemStorageAnalyzer.Analyze(token,false);
                return new {files=new Dictionary<string,long>{{"hiberfil.sys",s.HiberfilBytes},{"pagefile.sys",s.PagefileBytes},
                    {"swapfile.sys",s.SwapfileBytes},{"Windows.old",s.WindowsOldBytes},{"WER",s.WerBytes}},wer=s.WerFiles,
                    incomplete=s.WindowsOldTruncated||s.WindowsOldAccessDenied,
                    rows=s.RecycleByDrive.Select(x=>new {id=AddRow(x),name=x.RootPath,files=x.ItemCount,bytes=x.Bytes,error=x.Error}).ToArray(),
                    worker=AddRow("worker")};
            }
            case "pins":{
                var pins=await WinGet.ListPinnedAsync(token);
                if(!pins.Supported)throw new IOException();
                return pins.Pins.Select(x=>new {id=AddRow(x),name=x.Name,info=x.Id+" · "+x.Version}).ToArray();
            }
            case "history":return WinGet.ReadHistory().OrderByDescending(x=>x.Utc).Select(x=>new {id=AddRow(x),name=x.Name,
                info=x.Id+" · "+x.FromVersion+" → "+x.ToVersion,date=x.Utc,on=x.Success,key=x.Id}).ToArray();
            case "winget":{
                var scan=await WinGet.Check(token,includeUnknown);
                return new {worker=AddRow("export"),rows=scan.Packages.Select(x=>new {id=AddRow(x),name=x.Name,
                    info=x.Id+" · "+x.Installed+" → "+x.Available,key=x.Id,on=x.Pinned}).ToArray()};
            }
            default:throw new FormatException();
        }
    }
    async Task<object> Hub(Request req,CancellationToken token){
        var p=req.Data;
        var plan=hubPlan;
        hubPlan=default;
        if(req.Method=="hub.list"){
            includeUnknown=p.GetProperty("unknown").GetBoolean();
            return await Task.Run(()=>ListHub(p.GetProperty("tab").GetString(),token));
        }
        if(req.Method=="hub.prepare"){
            var items=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().Select(id=>hubItems[id]).ToArray();
            hubPlan=(Guid.NewGuid(),Environment.TickCount64+60000,p.GetProperty("action").GetString(),items);
            return new {planId=hubPlan.Id};
        }
        if(p.GetProperty("planId").GetGuid()!=plan.Id||Environment.TickCount64>plan.Until)throw new InvalidOperationException();
        var rows=plan.Rows;
        var action=plan.Action;
        if(action=="rollback")return await Rollback((UndoRow)rows.Single(),token);
        if(action=="show"){
            var d=await WinGet.ShowPackageAsync(((Package)rows.Single()).Id,token);
            if(!d.Success)throw new IOException();
            return new {details=string.Join("\n",d.Publisher,d.Version,d.License,d.Homepage,d.Description)};
        }
        if(action=="export"&&rows.Single() is "export"){
            using var dialog=new SaveFileDialog{Filter="JSON|*.json",FileName="packages.json"};
            if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
            if(await WinGet.ExportPackagesAsync(dialog.FileName,token)!=null)throw new IOException();
            return true;
        }
        string title=action switch {
            "uninstall"=>Ru?"Запустить деинсталлятор?":"Run uninstaller?",
            "move"=>Ru?"Переместить в карантин?":"Move to quarantine?",
            "toggle"=>Ru?"Изменить автозагрузку?":"Change startup state?",
            "apply"=>Ru?"Применить изменения HKCU?":"Apply HKCU changes?",
            "undo"=>Ru?"Восстановить значения HKCU?":"Restore HKCU values?",
            "remove"=>Ru?"Удалить для текущего пользователя? Вернуть можно через Store или WinGet.":"Remove for this user? Reinstall via Store or WinGet.",
            "empty"=>Ru?"Очистить корзину безвозвратно?":"Permanently empty recycle bin?",
            "cleanup"=>Ru?"Запустить очистку WinSxS через DISM?":"Run DISM component cleanup?",
            "analyze"=>"DISM /AnalyzeComponentStore?",
            "vss"=>"VSS • vssadmin list shadowstorage?",
            "pin" or "unpin" or "update"=>"WinGet "+action+"?",
            _=>throw new FormatException()
        };
        var names=rows.Select(x=>x switch {InstalledAppEntry a=>a.DisplayName,ScanEntry e=>e.Path,StartupItem s=>s.Name,
            Tweak t=>t.Key+@"\"+t.Name,StoreApp a=>a.Name,DriveRecycleInfo d=>d.RootPath,Package u=>u.Id,PinnedPackage b=>b.Id,_=>""});
        if(action is not ("analyze" or "vss") && !Ask(title+" ("+rows.Length+")\n"+(prefs.Privacy?"":string.Join("\n",names.Take(12)))))throw new OperationCanceledException();
        if(action=="toggle")return await Toggle((StartupItem)rows.Single(),null);
        if(StorageWorker.Allowed(action)&&rows.Single() is "worker")return await StorageWorker.Start(action);
        return await Task.Run<object>(async ()=>{
            switch(action){
                case "uninstall":{
                    var app=(InstalledAppEntry)rows.Single();
                    var live=InstalledAppsManager.LoadAll(token).Single(x=>x.RegistryKeyName==app.RegistryKeyName&&x.Scope==app.Scope&&
                        x.UninstallString==app.UninstallString&&x.DisplayName==app.DisplayName&&!string.IsNullOrWhiteSpace(x.UninstallString));
                    var result=await InstalledAppsManager.LaunchUninstall(live,token);
                    if(!result.Completed||result.ExitCode is not (0 or 3010))throw new IOException();
                    hubItems.Clear();
                    return new {rows=Leftovers(token,app)};
                }
                case "move":{
                    var rules=new Exclusions(Workflow.Local,home);
                    var batch=rows.Cast<ScanEntry>().ToArray();
                    var res=LeftoverScanner.Quarantine(batch,rules.Matches,token,rules,allowRecent:post);
                    auditLog.Append("leftovers",res.Moved.Count,batch.Where(b=>res.Moved.Contains(b.Path,StringComparer.OrdinalIgnoreCase)).Sum(b=>b.Length),"ok",true,"leftovers");
                    return new {done=res.Moved.Count};
                }
                case "apply":case "undo":
                    DuplicateQuarantineService.Locked(()=>{
                        var batch=rows.Cast<Tweak>().ToArray();
                        if(batch.Any(x=>tweaks.Status(x).Conflict))throw new InvalidOperationException();
                        foreach(var t in batch)tweaks.Change(t.Id,action=="undo");
                    });
                    auditLog.Append("tweak",rows.Length,0,"ok",true,action);
                    break;
                case "remove":foreach(var app in rows.Cast<StoreApp>())await StoreApp.Query(token,app);break;
                case "empty":
                    if(RecycleBin.EmptyDrive(((DriveRecycleInfo)rows.Single()).RootPath,token).ClearedVolumes==0)throw new IOException();
                    break;
                case "pin":if(await WinGet.PinPackageAsync(((Package)rows.Single()).Id,token)!=null)throw new IOException();break;
                case "unpin":if(await WinGet.UnpinPackageAsync(((PinnedPackage)rows.Single()).Id,token)!=null)throw new IOException();break;
                case "update":{
                    int completed=0;
                    var bar=activity;
                    var updates=await WinGet.Update(rows.Cast<Package>(),token,new Progress<string>(_=>bar?.Report($"{completed++}/{rows.Length}")),includeUnknown:includeUnknown);
                    var session=Guid.NewGuid().ToString();
                    var entries=updates.Select(u=>new WinGetHistoryEntry{Utc=DateTime.UtcNow.ToString("O"),SessionId=session,
                        Id=u.Package.Id,Name=u.Package.Name,FromVersion=u.Package.Installed,ToVersion=u.Package.Available,
                        Source=u.Package.Source,Success=u.State is PackageUpdateState.Updated or PackageUpdateState.Current,Message=u.State.ToString()}).ToArray();
                    WinGet.AppendHistory(entries);
                    return new {done=entries.Count(x=>x.Success)};
                }
                default:throw new FormatException();
            }
            return true;
        });
    }
}
