using System.Threading;
using System.Diagnostics;
using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal sealed partial class Shell {
    GameLibrary library;
    Exclusions editor;
    Guid pendingBackupToken;
    SettingsBackup.Payload pendingBackupPayload;
    readonly HistoryFile<string> diskBookmarks=new(AppSettings.AppDataDirectory(Workflow.Local),"disk-bookmarks.json");

    SettingsBackup.Payload BuildSettingsBackupPayload(){
        var rules=filters.Load().Values.Select(r=>new SettingsBackup.PortableRule(r.Name,r.Mask,r.Path,r.Days,r.Depth,r.Enabled)).ToArray();
        var marks=diskBookmarks.Load().Values.ToArray();
        var policies=updateIgnores.Load();
        var pins=policies.Where(r=>string.IsNullOrEmpty(r.Version)).Select(r=>r.Id).ToArray();
        var skipped=policies.Where(r=>!string.IsNullOrEmpty(r.Version)).GroupBy(r=>r.Id,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Version,StringComparer.OrdinalIgnoreCase);
        var gh=UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local).Select(r=>r.Repo).ToArray();
        return new SettingsBackup.Payload(
            SettingsBackup.CurrentSchemaVersion,"",false,
            prefs.ThemeMode??"System",prefs.Language??"auto",false,prefs.Privacy,
            prefs.CleanupProfile??"Basic",prefs.Selections??[[],[],[],[]],
            prefs.QuarantineTtlDays,prefs.LowDiskThresholdPercent,prefs.MinimizeToTray,prefs.CheckUpdatesOnStartup,
            rules,marks,pins,skipped,gh,policies.Select(r=>new SettingsBackup.UpdatePolicy(r.Manager,r.Id,r.Version,r.Reason,r.ReviewOn)).ToArray(),
            StoredReferences.ExportRoots(AppSettings.AppDataDirectory(Workflow.Local)));
    }

    sealed record BookmarkRow(string id,string name,string path,bool stale);
    internal static object FormatBookmarks(System.Collections.Generic.Dictionary<string,string> map,bool privacy){
        if(privacy)return Array.Empty<object>();
        return map.Select(kv=>new BookmarkRow(kv.Key,
            Path.GetFileName(kv.Value.TrimEnd('\\')) is {Length:>0} n?n:kv.Value,kv.Value,!SelfDiagnostics.BookmarkAvailable(kv.Value))).OrderBy(x=>x.name,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    string ResolveBookmark(string id){
        if(prefs.Privacy||!Guid.TryParseExact(id,"N",out _))throw new InvalidOperationException();
        var map=diskBookmarks.Load();
        if(!map.TryGetValue(id,out var path))throw new InvalidOperationException();
        ValidateFolder(path);
        return path;
    }

    object DiskBookmarks(Request req){
        if(prefs.Privacy)return Array.Empty<object>();
        var map=diskBookmarks.Load();
        if(req.Method=="disk.bookmarks.add"){
            if(map.Count>=16)throw new InvalidOperationException();
            string chosen=null;
            if(req.Data.TryGetProperty("current",out var cur)&&cur.GetBoolean()&&space.Disk!=null)
                chosen=space.Disk.RootPath;
            else chosen=PickRoot()??throw new OperationCanceledException();
            ValidateFolder(chosen);
            string normalized=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(chosen)).TrimEnd('\\');
            if(!map.Values.Any(v=>string.Equals(v.TrimEnd('\\'),normalized,StringComparison.OrdinalIgnoreCase))){
                map[Guid.NewGuid().ToString("N")]=normalized;
                diskBookmarks.Save(map);
            }
        }else if(req.Method=="disk.bookmarks.remove"){
            string id=req.Data.GetProperty("id").GetString();
            if(req.Data.TryGetProperty("staleOnly",out _)){
                if(!map.TryGetValue(id,out var path)||SelfDiagnostics.BookmarkAvailable(path)||
                    !Ask(L.T("Remove stale bookmark?")))throw new OperationCanceledException();
                map=diskBookmarks.Load();
                if(!map.TryGetValue(id,out var current)||current!=path||SelfDiagnostics.BookmarkAvailable(current))throw new InvalidOperationException();
            }
            if(map.Remove(id))diskBookmarks.Save(map);
        }
        return FormatBookmarks(map,prefs.Privacy);
    }

    object PaletteIndex(){
        if(prefs.Privacy)return new JObj {["rules"]=Array.Empty<string>(),["snapshots"]=Array.Empty<string>(),["models"]=Array.Empty<string>(),["backups"]=Array.Empty<string>()};
        var ruleNames=filters.Load().Values.Select(f=>f.Name).Where(s=>!string.IsNullOrWhiteSpace(s)).Take(32).ToArray();
        var snapStore=new HistoryFile<BootEntry[]>(AppSettings.AppDataDirectory(Workflow.Local),"startup-snapshots.json");
        var snapshots=snapStore.Load().Keys.Order(StringComparer.Ordinal).TakeLast(12).ToArray();
        var models=aiItems.Values.Where(x=>x.Kind=="model").Select(x=>x.Name)
            .Concat(aiRelocationLog.Load().Values.Select(r=>r.Name))
            .Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();
        var backups=regHistory.Load().Keys.Select(id=>"reg:"+id[..8])
            .Concat(aiRelocationLog.Load().Values.Select(r=>r.Platform+" · "+r.Name))
            .Take(24).ToArray();
        return new JObj {["rules"]=ruleNames,["snapshots"]=snapshots,["models"]=models,["backups"]=backups};
    }
    static string Accent(){
        try{return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM","ColorizationColor",0xff5588) is int color?"#"+((color&0xffffff).ToString("X6",System.Globalization.CultureInfo.InvariantCulture)):"#4488ff";}
        catch{return "#4488ff";}
    }
    object Settings(){
        editor=new Exclusions(Workflow.Local,home);
        return SettingsWire(prefs,editor,TaskSchedulerClient.Watch(),TaskSchedulerClient.LastSample(),AppSettings.IsPortable);
    }
    internal static object SettingsWire(AppSettings.SettingsData prefs,Exclusions editor,string watch,string last,bool portable)=>new JObj {["hidePhotos"]=prefs.HidePhotos,["watch"]=watch,["last"]=last,["ttl"]=prefs.QuarantineTtlDays,["threshold"]=prefs.LowDiskThresholdPercent,["accent"]=prefs.UseSystemAccent,["tray"]=prefs.MinimizeToTray,
            ["profile"]=prefs.ScheduleProfile??"Basic",["time"]=prefs.ScheduleTime??"09:00",["schedule"]=prefs.Schedule??"Off",["portable"]=portable,
            ["recovery"]=editor.State!=ExclusionStorageState.Ready,["recoveryToken"]=editor.State==ExclusionStorageState.Recovery?editor.RecoveryToken:null,
            ["rules"]=editor.TypedRules.Select(x=>new JObj {["kind"]=x.Kind.ToString(),["path"]=x.Path})};
    async Task<object> Extra(Request req,CoreWebView2WebMessageReceivedEventArgs e,CancellationToken token){
        var p=req.Data;
        string S(string key)=>p.GetProperty(key).GetString();
        int Index()=>p.GetProperty("index").GetInt32();
        var updated=AppSettings.Normalize(prefs);
        switch(req.Method){
            case "settings":return Settings();
            case "palette.index":return PaletteIndex();
            case "disk.bookmarks" or "disk.bookmarks.add" or "disk.bookmarks.remove":return DiskBookmarks(req);
            case "env.script":return SaveMigrationScript(req);
            case "env.check":return await CheckMigrationAvailability(req,token);
            case "env.install":return await InstallMigrationQueue(req,token);
            case "env.export" or "env.preview":return await EnvironmentProfile(req,token);
            case "ai.transfer":return await Transfer(req,token);
            case "ai.relocate":return await Relocate(req,token);
            case "ai.rollback":return await RollbackReloc(req,token);
            case "ai.planStore":return await PlanStoreReloc(req,token);
            case "boot.pin" or "boot.list" or "boot.save" or "boot.compare" or "boot.drift" or "boot.driftDiff" or "boot.timeline" or "boot.export":return await Boot(req,token);
            case "filters.move" or "filters.list" or "filters.save" or "filters.remove" or "filters.preview":return await Workspace(req,token);
            case "dev.venvScan":return await ScanVenvActions(token);
            case "dev.venvMove":return await MoveVenvActions(p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).ToArray(),token);
            case "dev.venvRestore":return await RestoreVenvGroup(p.GetProperty("id").GetGuid(),token);
            case "settings.backup.export":{
                bool privExport=p.GetProperty("privacy").GetBoolean()||prefs.Privacy;
                var payload=BuildSettingsBackupPayload();
                using var save=new SaveFileDialog{FileName="cleanup-studio-settings.json",Filter="JSON|*.json",CreatePrompt=false,DereferenceLinks=false};
                if(save.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                string backupJson=SettingsBackup.Serialize(payload,privExport);
                using var existing=AppSettings.OpenExisting(save.FileName);
                AppSettings.WriteText(save.FileName,backupJson,new System.Text.UTF8Encoding(false),existing,settings:false);
                return new JObj{["saved"]=true,["privacy"]=privExport};
            }
            case "settings.backup.preview":{
                using var open=new OpenFileDialog{Filter="JSON|*.json",DereferenceLinks=false};
                if(open.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                string raw;
                using(var opened=FileGuard.OpenRegularRead(open.FileName)){
                    if(opened.Stream.Length is <=0 or >SettingsBackup.MaxBackupBytes)throw new InvalidDataException("Backup file exceeds size limit.");
                    using var sr=new StreamReader(opened.Stream);
                    raw=sr.ReadToEnd();
                }
                var incoming=SettingsBackup.ParseAndValidate(raw);
                var current=BuildSettingsBackupPayload();
                var diff=SettingsBackup.BuildDiff(current,incoming);
                pendingBackupToken=Guid.NewGuid();
                pendingBackupPayload=incoming;
                return new JObj{["token"]=pendingBackupToken,["privacyExport"]=incoming.PrivacyExport,["diff"]=diff};
            }
            case "settings.backup.apply":{
                Guid tok=p.GetProperty("token").GetGuid();
                if(pendingBackupPayload==null||pendingBackupToken==Guid.Empty||tok!=pendingBackupToken)
                    throw new InvalidOperationException("No validated settings backup pending.");
                if(!Ask(L.T("Apply validated settings backup?")))throw new OperationCanceledException();
                var inc=pendingBackupPayload;
                pendingBackupPayload=null;pendingBackupToken=Guid.Empty;
                updated=AppSettings.Normalize(prefs);
                updated.ThemeMode=inc.Theme;
                updated.Language=inc.Language;
                updated.Privacy=inc.Privacy;
                updated.CleanupProfile=inc.CleanupProfile;
                updated.QuarantineTtlDays=inc.QuarantineTtlDays;
                updated.LowDiskThresholdPercent=inc.LowDiskThresholdPercent;
                updated.MinimizeToTray=inc.MinimizeToTray;
                updated.CheckUpdatesOnStartup=inc.CheckUpdatesOnStartup;
                AppSettings.Save(root,updated);
                prefs=updated;L.Use(prefs.Language);Theme();ConfigureTray();
                return Preferences();
            }
            case "preset.export":
                if(editor==null||!Ask(L.T("Export saved appearance and profile masks (*.ext)? Check extensions for private information. Paths are omitted.")))throw new OperationCanceledException();
                using(var save=new SaveFileDialog{FileName="Cleanup-preset.json",Filter="JSON|*.json",CreatePrompt=false,DereferenceLinks=false}){
                    if(save.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                    editor.ExportPreset(save.FileName,prefs);
                }
                return Settings();
            case "preset.import":
                using(var open=new OpenFileDialog{Filter="JSON|*.json",DereferenceLinks=false}){
                    if(editor==null||open.ShowDialog(this)!=DialogResult.OK||!Ask(L.T("Merge masks and replace theme, language and photo preview settings?")))throw new OperationCanceledException();
                    prefs=editor.ImportPreset(open.FileName,prefs);
                }
                L.Use(prefs.Language);Theme();ConfigureTray();return Preferences();
            case "watch.enable":case "watch.remove":
                if(req.Method=="watch.enable"&&!Ask(L.T("Schedule a daily free space sample at 09:00?")))throw new OperationCanceledException();
                TaskSchedulerClient.Watch(req.Method);
                return Settings();
            case "settings.save":{
                string schedule=S("schedule"),time=S("time"),profile=S("profile");
                if(schedule!=(prefs.Schedule??"Off")||schedule!="Off"&&(time!=prefs.ScheduleTime||profile!=prefs.ScheduleProfile)){
                    if(!Ask((L.T("Change automatic cache cleanup? "))+schedule+" "+time+" · "+profile))throw new OperationCanceledException();
                    TaskSchedulerClient.Apply(profile,schedule,time);
                }
                updated=AppSettings.Normalize(prefs);
                if(p.TryGetProperty("hidePhotos",out var hide))updated.HidePhotos=hide.GetBoolean();
                updated.UseSystemAccent=p.GetProperty("accent").GetBoolean();
                updated.MinimizeToTray=p.GetProperty("tray").GetBoolean();
                updated.QuarantineTtlDays=p.GetProperty("ttl").GetInt32();
                updated.LowDiskThresholdPercent=p.GetProperty("threshold").GetInt32();
                updated.Schedule=schedule;updated.ScheduleTime=time;updated.ScheduleProfile=profile;
                AppSettings.Save(root,updated);prefs=updated;Theme();ConfigureTray();return Preferences();
            }
            case "rules.drop":case "rules.edit":
                if(editor?.State!=ExclusionStorageState.Ready)throw new IOException();
                var rules=editor.TypedRules.ToList();
                if(req.Method=="rules.drop"){
                    if(e.AdditionalObjects?.Count is not (>=1 and <=32))throw new FormatException();
                    foreach(CoreWebView2File f in e.AdditionalObjects){
                        if(!Path.IsPathFullyQualified(f.Path))throw new FormatException();
                        rules.Add(editor.CreateRule(f.Path,Directory.Exists(f.Path)?ExclusionKind.Directory:ExclusionKind.File));
                    }
                }else if(S("kind")=="remove")rules.RemoveAt(Index());
                else {
                    var rule=editor.CreateRule(S("path"),Enum.Parse<ExclusionKind>(S("kind")));
                    if(Index()<0)rules.Add(rule);else rules[Index()]=rule;
                }
                editor.SaveRules(rules);return Settings();
            case "rules.recover":{
                if(editor?.State!=ExclusionStorageState.Recovery)throw new IOException();
                string recoveryToken=p.TryGetProperty("token",out var tokenValue)?tokenValue.GetString():null;
                if(string.IsNullOrEmpty(recoveryToken)||!string.Equals(recoveryToken,editor.RecoveryToken,StringComparison.Ordinal))throw new IOException();
                editor.SaveRules(Array.Empty<ExclusionRule>(),recoveryToken);
                return Settings();
            }
            case "rules.reset":{
                if(editor==null)throw new IOException();
                if(editor.State==ExclusionStorageState.Recovery){
                    string recoveryToken=p.TryGetProperty("token",out var tokenValue)?tokenValue.GetString():null;
                    if(string.IsNullOrEmpty(recoveryToken)||!string.Equals(recoveryToken,editor.RecoveryToken,StringComparison.Ordinal))throw new IOException();
                    editor.SaveRules(Array.Empty<ExclusionRule>(),recoveryToken);
                }else editor.SaveRules(Array.Empty<ExclusionRule>());
                return Settings();
            }
            case "readiness.open":
                Process.Start(new ProcessStartInfo(Readiness.Uri(S("key"))??throw new InvalidDataException()){UseShellExecute=true})?.Dispose();
                return true;
            case "games.open":
                if(prefs.Privacy||library==null)throw new IOException();
                var game=library.Resolve(p.GetProperty("id").GetGuid());
                if(!GameLibrary.Local(game))throw new IOException();
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){ArgumentList={game}})?.Dispose();return true;
            case "games.move":
                var reviewed=library;
                if(prefs.Privacy||reviewed==null)throw new IOException();
                var download=reviewed.Download(p.GetProperty("id").GetGuid());
                if(!Ask(L.T(download.category=="Shader caches"?"Move to quarantine?":"Quit Steam before moving this download to quarantine.")+"\n"+download.path+"\n"+download.bytes+" B"))return false;
                library=null;
                using(var audit=auditLog.Begin("games",token)){
                    await Task.Run(()=>DuplicateQuarantineService.Locked(()=>{
                        var rules=new Exclusions(Workflow.Local,home);
                        if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                        reviewed.MoveDownload(download.id,audit.Track(QuarantineStore.Default()),rules.Matches,token);
                    }),token);
                    audit.Complete();
                }
                return true;
            case "games":case "games.add":case "games.remove":
                library=null;
                var folders=(prefs.GameFolders??[]).ToList();
                if(req.Method is "games.add" or "games.remove"){
                    bool changed=false;
                    if(req.Method=="games.add"){
                        string folder=PickRoot();
                        if(GameLibrary.Local(folder)&&folder.Length>3&&!folders.Contains(folder,StringComparer.OrdinalIgnoreCase)){folders.Add(folder);changed=true;}
                    }else{folders.RemoveAt(Index());changed=true;}
                    if(changed){
                        updated=AppSettings.Normalize(prefs);
                        updated.GameFolders=folders.ToArray();
                        AppSettings.Save(root,updated);
                        prefs=updated;
                    }
                }
                var scannedLibrary=new GameLibrary(token);
                var inventory=await Task.Run(()=>scannedLibrary.Scan(folders.ToArray()),token);
                token.ThrowIfCancellationRequested();
                library=scannedLibrary;
                return inventory;
            case "utility":Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,S("name")+".exe")){UseShellExecute=true})?.Dispose();return true;
            case "share":CopyTextToClipboard(S("text"));return true;
            case "report":
                bool json=p.GetProperty("json").GetBoolean(),privacy=prefs.Privacy||p.GetProperty("privacy").GetBoolean();
                string ext=json?"json":"html";
                using(var dialog=new SaveFileDialog{FileName=$"Cleanup-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}",Filter=ext+"|*."+ext,DereferenceLinks=false}){
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
                    if(!string.Equals(Path.GetExtension(dialog.FileName),"."+ext,StringComparison.OrdinalIgnoreCase)||!FileGuard.SafeDirectory(Path.GetDirectoryName(dialog.FileName)))throw new IOException();
                    string destination=dialog.FileName;
                    var forecast=lastForecast;
                    var radar=lastAi;
                    await Task.Run(()=>{
                        var body=ReportExporter.Export(privacy,json,forecast,radar,token);
                        token.ThrowIfCancellationRequested();
                        FileGuard.WriteNewText(destination,"."+ext,body);
                    },token);
                    return true;
                }
            default:throw new FormatException();
        }
    }
}
