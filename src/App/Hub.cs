using System.Collections.Generic;
using System.Threading;
using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal static JObj BrowserRow(BrowserProfileInspector.ProfileInfo b,int i,bool privacy)=>new JObj{
            ["browser"]=b.Browser,
            ["profile"]=privacy?$"Profile #{i+1}":b.ProfileName,
            ["running"]=b.Running,
            ["bytes"]=b.CleanableCacheBytes,
            ["files"]=b.CacheFiles,
            ["caches"]=b.CacheFoldersFound,
            ["protectedData"]=b.ProtectedDataPresent
        };

    internal enum HubAction { Rollback, Show, Copy, Export, Import, Update, Uninstall, Preview, Footprint, Move, Toggle, Pin, Skip, Review, Unpin, Remove }
    internal sealed record HubPlan(Guid Id,long ExpiresAtMs,HubAction Action,object[] Rows){
        internal bool IsExpired(long nowMs)=>ExpiresAtMs<=nowMs;
        internal static bool TryParseAction(string raw,out HubAction action){
            switch(raw){
                case "rollback":action=HubAction.Rollback;return true;
                case "show":action=HubAction.Show;return true;
                case "copy":action=HubAction.Copy;return true;
                case "export":action=HubAction.Export;return true;
                case "import":action=HubAction.Import;return true;
                case "update":action=HubAction.Update;return true;
                case "uninstall":action=HubAction.Uninstall;return true;
                case "preview":action=HubAction.Preview;return true;
                case "footprint":action=HubAction.Footprint;return true;
                case "move":action=HubAction.Move;return true;
                case "toggle":action=HubAction.Toggle;return true;
                case "pin":action=HubAction.Pin;return true;
                case "review":action=HubAction.Review;return true;
                case "skip":action=HubAction.Skip;return true;
                case "unpin":action=HubAction.Unpin;return true;
                case "remove":action=HubAction.Remove;return true;
                default:action=default;return false;
            }
        }
        internal static bool ValidRows(HubAction action,object[] rows)=>rows.Length>0 &&
            !rows.Any(r=>r is Package {Manager:"GitHub Releases" or "Go" or "Poetry" or "vcpkg"}) && action switch {
            HubAction.Rollback=>rows.Length==1&&rows[0] is UndoRow {Kind:not "history"},
            HubAction.Show=>rows.Length==1&&rows[0] is Package {Manager:"WinGet"},
            HubAction.Copy=>rows.Length==1&&rows[0] is Package pkg&&(pkg.Manager=="WinGet"||!pkg.Pinned),
            HubAction.Export=>(rows.Length==1&&rows[0] is "export" or "bundle") || rows.All(r=>r is InstalledAppEntry),
            HubAction.Import=>rows.Length==1&&rows[0] is "bundle",
            HubAction.Update=>rows.All(r=>r is Package or SystemUpdate {CanInstall:true,ReadOnly:false}) &&
                (rows.Length==1||rows.All(r=>r is Package {PinsUnknown:false} pkg && (pkg.Manager=="WinGet"||!string.IsNullOrEmpty(pkg.Available)))),
            HubAction.Uninstall=>rows.Length==1&&rows[0] is InstalledAppEntry,
            HubAction.Preview=>rows.Length==1&&rows[0] is InstalledAppEntry,
            HubAction.Footprint=>rows.Length==1&&rows[0] is InstalledAppEntry,
            HubAction.Move=>rows.All(r=>r is ScanEntry or DeadShortcutEntry or Remnant),
            HubAction.Toggle=>rows.Length==1&&rows[0] is StartupItem {CanToggle:true,IsCritical:false},
            HubAction.Pin=>rows.Length==1&&rows[0] is Package,
            HubAction.Review=>rows is [UpdateIgnoreRule],
            HubAction.Skip=>rows.Length==1&&rows[0] is Package pkg&&!string.IsNullOrWhiteSpace(pkg.Available),
            HubAction.Unpin=>rows.Length==1&&rows[0] is PinnedPackage or UpdateIgnoreRule or Package,
            HubAction.Remove=>rows.All(r=>r is StoreApp),
            _=>false
        };
    }

    static readonly JsonSerializerOptions IndentedJson=new(){WriteIndented=true};
    sealed record DownloadReveal(string Path);
    Dictionary<Guid,object> hubItems=new();
    readonly Dictionary<string,InstalledAppsManager.AppFootprint> footprintCache=new(StringComparer.OrdinalIgnoreCase);
    UpdateQueueGate activeGate;
    readonly Dictionary<string,string> lastSourceErrors=new(StringComparer.OrdinalIgnoreCase);
    readonly TweakHistoryStore tweaks=new(Workflow.Local);
    readonly UpdateIgnoreStore updateIgnores=new(Workflow.Local);
    HubPlan hubPlan;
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
    internal static string Confidence(ScanEntry entry,InstalledAppEntry app)=>app==null?"Review":
        string.Equals(Path.GetFileName(entry.Path),app.DisplayName,StringComparison.OrdinalIgnoreCase)?"high":"medium";
    static object Leftovers(Dictionary<Guid,object> items,CancellationToken token,InstalledAppEntry app=null){
        var rules=new Exclusions(Workflow.Local,home);
        var entries=app!=null?LeftoverScanner.ScanForRemovedApp(app,rules.Matches,token).Candidates:
            LeftoverScanner.Scan(rules.Matches,token);
        var list=new List<object>(entries.Length);
        foreach(var x in entries){
            list.Add(new JObj{["id"]=AddRow(items,x),["name"]=x.Path,["kind"]="folder",["info"]=(string)null,["confidence"]=Confidence(x,app),["bytes"]=x.SizeBytes,["files"]=x.FileCount,
                ["days"]=Math.Max(0,(int)(DateTime.UtcNow-x.LastWriteUtc).TotalDays)});
        }
        if(app==null){
            string sendTo=Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
            var normal=LeftoverScanner.ScanDeadShortcuts(rules.Matches,token);
            var sendRows=LeftoverScanner.ScanDeadShortcuts(path=>rules.Matches(path)||
                !string.Equals(FileGuard.StripExtendedPrefix(Path.GetDirectoryName(path)),sendTo,StringComparison.OrdinalIgnoreCase),
                token,[sendTo],targetExistsOverride:path=>!AssociationTargetMissing(path));
            foreach(var sc in normal.Concat(sendRows)){
                list.Add(new JObj{["id"]=AddRow(items,sc),["name"]=sc.Shortcut.Path,["kind"]="shortcut",["info"]="→ "+sc.TargetPath,["confidence"]="high",
                    ["bytes"]=sc.Shortcut.SizeBytes,["files"]=1,["days"]=Math.Max(0,(int)(DateTime.UtcNow-sc.Shortcut.LastWriteUtc).TotalDays)});
            }
            foreach(var rem in ScanHkcuRemnants(token)){
                string title=rem.Kind=="run"?$"HKCU\\{rem.Key}\\{rem.ValueName}":$"HKCU\\{rem.Key}";
                list.Add(new JObj{["id"]=AddRow(items,rem),["name"]=title,["kind"]=rem.Kind,["info"]="→ "+rem.Location,["confidence"]="high",
                    ["bytes"]=0L,["files"]=1,["days"]=0});
            }
        }
        return list.ToArray();
    }
    async Task<(Dictionary<Guid,object> Items,object Payload)> ListHub(string tab,bool showUnknown,CancellationToken token){
        var items=new Dictionary<Guid,object>();
        object payload=tab switch {
            "undo"=>Timeline(items),
            "apps"=>InstalledAppsManager.LoadAll(token).Select(x=>{
                bool canLaunch=InstalledAppsManager.CanLaunchUninstall(x,out var blockReason);
                var hint=UpdateProviderCatalog.MatchLocalAppToWinGet(x);
                var appHealth=InstalledAppsManager.AuditEntryHealth(x);
                return new JObj{["id"]=AddRow(items,x),["name"]=x.DisplayName,["scope"]=x.Scope,
                    ["info"]=x.Publisher+" · "+x.DisplayVersion+" · "+x.Scope,["date"]=x.InstallDateFormatted,["sort"]=x.InstallDate,
                    ["bytes"]=x.EstimatedSizeBytes,["blocked"]=!canLaunch,
                    ["missingLocation"]=appHealth.MissingLocation,["brokenUninstall"]=appHealth.BrokenUninstall,
                    ["wingetHint"]=hint!=null?new JObj{["id"]=hint.WinGetId,["confidence"]=hint.Confidence}:null,
                    ["reason"]=blockReason=="shell-wrapper"?"Blocked shell wrapper uninstall":null};
            }).ToArray(),
            "left"=>Leftovers(items,token),
            "startup"=>new StartupManager().LoadAll().Select(x=>StartupWire(AddRow(items,x),x)).ToArray(),
            "appx"=>(await StoreApp.Query(token)).Select(x=>new JObj{["id"]=AddRow(items,x),["name"]=x.Name,["info"]=x.Family,["risk"]=x.Risk}).ToArray(),
            "storage"=>new JObj{
                ["rows"]=Array.Empty<object>(),
                ["storage"]=SystemStorageAnalyzer.Explain(token),
                ["readiness"]=Readiness.Check(),
                ["health"]=SystemHealth.Inspect(token),
                ["browsers"]=BrowserProfileInspector.InspectDefault(token).Select((b,i)=>BrowserRow(b,i,prefs.Privacy)).ToArray()
            },
            "pins"=>await ListPins(items,token),
            "history"=>WinGet.ReadHistory().OrderByDescending(x=>x.Utc).Select(x=>{
                var reverse=UpdateSources.Reverse(x);
                string info=(x.Manager??"")=="System"
                    ?x.Source+(string.IsNullOrEmpty(x.ToVersion)?"":" · "+x.FromVersion+" → "+x.ToVersion)
                    :x.Source+" · "+x.Id+" · "+x.FromVersion+(string.IsNullOrEmpty(x.ToVersion)?"":" → "+x.ToVersion);
                return new JObj{["id"]=AddRow(items,(object)reverse??x),["name"]=x.Name,
                    ["info"]=info,["date"]=x.Utc,["on"]=x.Success,["key"]=(x.Manager??"WinGet")+"|"+x.Source+"|"+x.Id,
                    ["reversible"]=reverse!=null,["rollbackCmd"]=prefs.Privacy?null:UpdateSources.RollbackRecipe(x),
                    ["source"]=x.Source,["installed"]=x.ToVersion,["available"]=x.FromVersion};
            }).ToArray(),
            "winget"=>await ListWinGet(items,showUnknown,token),
            _=>throw new FormatException()
        };
        return (items,payload);
    }
    async Task<object> ListPins(Dictionary<Guid,object> items,CancellationToken token){
        var list=new List<object>();
        if(WinGet.PathToExe!=null){
            try{
                var pins=await WinGet.ListPinnedAsync(token);
                if(pins.Supported)
                    foreach(var x in pins.Pins)
                        list.Add(new JObj{["id"]=AddRow(items,x),["name"]=x.Name,["info"]=x.Id+" · "+x.Version,["manager"]="WinGet",["local"]=false});
            }catch(Exception ex) when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                System.Diagnostics.Debug.WriteLine("ListPins: "+ex.GetType().Name);
            }
        }
        foreach(var rule in updateIgnores.Load())
            list.Add(new JObj{
                ["id"]=AddRow(items,rule),
                ["name"]=rule.Name,
                ["info"]=rule.Manager+" · "+rule.Id+(string.IsNullOrEmpty(rule.Version)?"":" · "+rule.Version),
                ["manager"]=rule.Manager,
                ["local"]=true,
                ["policyReason"]=prefs.Privacy||!UpdateIgnoreStore.ValidReason(rule.Reason)?null:rule.Reason,
                ["reviewOn"]=rule.ReviewOn,
                ["reviewDue"]=UpdateIgnoreStore.ReviewDue(rule.ReviewOn,DateOnly.FromDateTime(DateTime.UtcNow)),
                ["ignoredVersion"]=string.IsNullOrEmpty(rule.Version)?null:rule.Version
            });
        return list.ToArray();
    }
    internal static object StartupWire(Guid id,StartupItem x)=>new JObj{["id"]=id,["name"]=x.Name,["publisher"]=x.Publisher,
                ["info"]=string.IsNullOrWhiteSpace(x.Publisher)?x.Source.ToString()+" · "+x.Command:x.Source.ToString()+" · "+x.Publisher+" · "+x.Command,
                ["source"]=x.Source.ToString(),["sig"]=x.SignatureStatus,["impact"]=x.ImpactHeuristic,["permTags"]=x.PermissionTags,["permRisk"]=x.PermissionRisk,
                ["canToggle"]=x.CanToggle,["isMicrosoft"]=x.IsMicrosoft,["readOnly"]=!x.CanToggle,
                ["on"]=x.Enabled,["broken"]=!x.FileExists,["duplicateTarget"]=x.DuplicateTarget,["admin"]=x.RequiresAdmin,["critical"]=x.IsCritical};

    internal static object QueueWire(IEnumerable<Package> packages,bool privacy,long freeBytes){
        var queue=packages.OrderBy(UpdateAdvisor.QueueRank).ToArray();
        var managers=queue.Select(x=>x.Manager).ToHashSet(StringComparer.Ordinal);
        return new JObj{
            ["order"]=queue.Select((x,i)=>new JObj{["manager"]=x.Manager,["name"]=privacy?PrivacyPolicy.Ordinal(i):SupportBundle.ScrubSecrets(SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine(x.Name??x.Id)))}).ToArray(),
            ["snapshots"]=new[]{("pip","pip freeze"),("npm","npm ls -g --depth=0"),("WinGet","winget export")}.Where(k=>managers.Contains(k.Item1)).Select(k=>k.Item2).ToArray(),
            ["commands"]=privacy?Array.Empty<string>():queue.Select(UpdateAdvisor.PreviewCommand).Where(x=>x!=null).ToArray(),
            ["freeBytes"]=freeBytes
        };
    }

    internal static object PackageRow(Package x,Guid id,IReadOnlyDictionary<string,UpdateIgnoreRule> ignores=null,
        IReadOnlyDictionary<string,string> duplicates=null,IReadOnlySet<string> running=null,IEnumerable<string> siblingNames=null){
        UpdateIgnoreRule rule=ignores!=null&&ignores.TryGetValue(x.Key,out var r)&&UpdateIgnoreStore.Matches(r,x)?r:null;
        bool localPin=rule!=null;
        bool pinned=x.Pinned||localPin;
        return new JObj{
            ["id"]=id,["name"]=x.Name,["key"]=x.Key,["idText"]=x.Id,
            ["info"]=x.Installed+" → "+x.Available,["installed"]=x.Installed,["available"]=x.Available,
            ["source"]=x.Source,["manager"]=x.Manager,["scope"]=x.Scope,
            ["env"]=x.Environment,["riskTag"]=x.RiskTag,["tier"]=UpdateProviderCatalog.TierFor(x.Manager),
            ["change"]=UpdateAdvisor.ClassifyVersion(x.Installed,x.Available,x.Manager),
            ["pinsUnknown"]=x.PinsUnknown,["pinned"]=pinned,["localPin"]=localPin,
            ["reviewDue"]=UpdateIgnoreStore.ReviewDue(rule?.ReviewOn,DateOnly.FromDateTime(DateTime.UtcNow)),
            ["ignoredVersion"]=localPin&&!string.IsNullOrEmpty(rule.Version)?rule.Version:null,
            ["mayNeedAdmin"]=UpdateAdvisor.MayNeedAdmin(x),
            ["duplicateOf"]=duplicates!=null&&duplicates.TryGetValue(x.Key,out var owner)?owner:null,
            ["running"]=running!=null&&running.Contains(x.Key),
            ["depRisk"]=DependencyRisk.Assess(x.Source,x.Name,siblingNames),
            ["on"]=pinned
        };
    }
    static object SystemRow(SystemUpdate x,Guid id,bool privacy)=>new JObj{
        ["id"]=id,["name"]=x.Name,["key"]=x.Key,
        ["idText"]=x.Kb.Length>0?x.Kb:x.Kind is "windows" or "driver"?"":x.Id,
        ["info"]=privacy?"":x.Description,["installed"]=x.Installed,["available"]=x.Available,
        ["source"]=x.Source,["manager"]=x.Manager,["change"]=x.Change,
        ["pinned"]=false,["pinsUnknown"]=false,["system"]=true,["kind"]=x.Kind,["severity"]=x.Severity,
        ["kb"]=x.Kb,["sizeBytes"]=x.SizeBytes,["requiresAdmin"]=x.RequiresAdmin,["rebootRequired"]=x.RebootRequired,
        ["canInstall"]=x.CanInstall,["readOnly"]=x.ReadOnly,["detailCode"]=x.DetailCode,
        ["mayNeedAdmin"]=x.RequiresAdmin,["duplicateOf"]=(string)null,["running"]=false,["on"]=false
    };
    static async Task<PackageScan> ScanWindows(bool unknown,CancellationToken token){
        var scan=await WinGet.Check(token,unknown);
        if(scan.Packages.Count==0)return scan;
        var pins=await WinGet.ListPinnedAsync(token);
        var ids=pins.Pins.Select(x=>x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var package in scan.Packages){
            package.Pinned=ids.Contains(package.Id);
            package.PinsUnknown=!pins.Supported||pins.Incomplete;
        }
        if(!pins.Supported||pins.Incomplete)scan.Partial=true;
        return scan;
    }
    async Task<object> ListWinGet(Dictionary<Guid,object> items,bool showUnknown,CancellationToken token){
        if(WinGet.PathToExe==null)
            return new JObj{["worker"]=AddRow(items,"export"),["rows"]=Array.Empty<object>(),["state"]="missing",["partial"]=false,["checkedAt"]=DateTime.UtcNow};
        var scan=await ScanWindows(showUnknown,token);
        var ignores=updateIgnores.Load().ToDictionary(r=>r.Key,StringComparer.OrdinalIgnoreCase);
        var running=UpdateAdvisor.FindRunningApps(scan.Packages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return WinGetListing(items,scan,ignores,running);
    }
    internal static object WinGetListing(Dictionary<Guid,object> items,PackageScan scan,
        IReadOnlyDictionary<string,UpdateIgnoreRule> ignores=null,IReadOnlySet<string> running=null){
        string state=scan.Failed?"error":scan.Packages.Count>0?"updates":"current";
        long freeBytes=CleanupCore.TryReadSystemFreeSpace(out var f)?f:-1L;
        // Status includes CLI stderr. Only send it on failure, in a field covered by PrivacyPolicy.
        return new JObj{["worker"]=AddRow(items,"export"),["state"]=state,["detail"]=scan.Failed?scan.Status:null,["partial"]=scan.Partial,
            ["checkedAt"]=DateTime.UtcNow,["systemFreeBytes"]=freeBytes,
            ["rows"]=scan.Packages.Select(x=>PackageRow(x,AddRow(items,x),ignores,null,running)).ToArray()};
    }
    // Keep source identifiers and fixed status codes separate from private package names and error text.
    internal sealed record SourceBatch(string manager,string state,string reason,object[] rows,
        long elapsedMs=0,int exitCode=0,bool timedOut=false,bool truncated=false,string safeError=null,
        string[] environments=null,string maskedPath=null,string tier=null);
    UpdateSources.ProbeResult[] sessionProbes;
    async Task<object> Center(int requestId,bool unknown,CancellationToken token,HashSet<string> onlySources=null){
        var items=onlySources!=null
            ?hubItems.Where(kv=>kv.Value is not string && kv.Value switch {
                Package pkg=>!onlySources.Contains(pkg.Manager),
                SystemUpdate sys=>!onlySources.Contains(sys.Source),
                _=>true
            }).ToDictionary(kv=>kv.Key,kv=>kv.Value)
            :new Dictionary<Guid,object>();
        var rawBatches=new List<(UpdateSources.Report Report,(Guid Id,Package Pkg)[] Entries,string MaskedPath)>();
        var systemBatches=new List<SourceBatch>();
        var probes=onlySources==null
            ?sessionProbes??=await Task.Run(()=>UpdateSources.Probe(),token)
            :await Task.Run(()=>UpdateSources.Probe(),token);
        var probePaths=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(WinGet.PathToExe!=null)probePaths["WinGet"]=SupportDiagnostics.MaskPaths(WinGet.PathToExe);
        var missing=new List<object>();
        if(WinGet.PathToExe==null)missing.Add(new JObj{["manager"]="WinGet",["reason"]="NotInstalled"});
        foreach(var probe in probes){
            if(probe.Tool==null){
                missing.Add(new JObj{["manager"]=probe.Name,["reason"]=probe.Reason??"NotInstalled"});
            }else{
                probePaths[probe.Name]=SupportDiagnostics.MaskPaths(probe.Tool.Exe);
            }
        }
        var selectedProbes=onlySources==null?probes:probes.Where(p=>onlySources.Contains(p.Name)).ToArray();
        var systemSources=onlySources==null?SystemUpdates.Sources:SystemUpdates.Sources.Where(onlySources.Contains).ToArray();
        bool runGitHub=(onlySources==null||onlySources.Contains("GitHub Releases"))&&UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local).Length>0;
        var activeNames=new List<string>();
        if(WinGet.PathToExe!=null&&(onlySources==null||onlySources.Contains("WinGet")))activeNames.Add("WinGet");
        foreach(var p in selectedProbes)if(p.Tool!=null)activeNames.Add(p.Name);
        if(runGitHub)activeNames.Add("GitHub Releases");
        activeNames.AddRange(systemSources);
        if(operations.Active(requestId))Notify("source.plan",new JObj{["sources"]=activeNames.ToArray(),["total"]=activeNames.Count},requestId);
        var ignores=updateIgnores.Load().ToDictionary(r=>r.Key,StringComparer.OrdinalIgnoreCase);
        IProgress<object> progress=new Progress<object>(batch=>{
            if(operations.Active(requestId))Notify("updates.batch",batch,requestId);
        });
        void Publish(UpdateSources.Report report){
            token.ThrowIfCancellationRequested();
            lock(lastSourceErrors)lastSourceErrors[report.Name]=report.Error??"";
            string maskedPath=!prefs.Privacy&&probePaths.TryGetValue(report.Name,out var mp)?mp:null;
            lock(items){
                var entries=report.Rows.Select(x=>(AddRow(items,x),x)).ToArray();
                rawBatches.Add((report,entries,maskedPath));
                var batch=new SourceBatch(report.Name,report.Error,report.Reason,
                    entries.Select(e=>PackageRow(e.Item2,e.Item1,ignores,siblingNames:entries.Select(s=>s.Item2.Name))).ToArray(),
                    report.ElapsedMs,report.ExitCode,report.TimedOut,report.Truncated,
                    prefs.Privacy?null:report.SafeError,report.Environments,maskedPath,
                    UpdateProviderCatalog.TierFor(report.Name));
                progress.Report(batch);
            }
        }
        void PublishSystem(string source,List<SystemUpdate> rows,string state,string reason,long elapsedMs=0){
            token.ThrowIfCancellationRequested();
            lock(items){
                var entries=rows.Select(x=>(AddRow(items,x),x)).ToArray();
                var batch=new SourceBatch(source,state,reason,entries.Select(e=>SystemRow(e.x,e.Item1,prefs.Privacy)).ToArray(),
                    elapsedMs,0,false,false,null,null,null,"system");
                systemBatches.Add(batch);
                progress.Report(batch);
            }
        }
        bool systemReboot=false;
        async Task Windows(){
            if(onlySources!=null&&!onlySources.Contains("WinGet"))return;
            if(WinGet.PathToExe==null)return;
            try{
                var scan=await ScanWindows(unknown,token);
                Publish(new("WinGet",scan.Packages.ToArray(),scan.Failed?"Failed":scan.Partial?"Partial":null,null,
                    scan.ElapsedMs,scan.ExitCode,scan.TimedOut,false,scan.SafeError));
            }catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                Publish(new("WinGet",[],"Failed",null,0,-1,false,false,e.GetType().Name));
            }
        }
        async Task GitHubTask(){
            if(!runGitHub)return;
            var rep=await UpdateProviderCatalog.CheckGitHubTrackedAsync(Workflow.Local,token);
            Publish(rep);
        }
        async Task SystemScan(){
            if(systemSources.Length==0)return;
            var sw=System.Diagnostics.Stopwatch.StartNew();
            var requested=new HashSet<string>(systemSources,StringComparer.OrdinalIgnoreCase);
            SystemScanResult scan;
            try{scan=await SystemUpdates.ScanAsync(token,sources:requested);}
            catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException){
                scan=new SystemScanResult();
                foreach(var source in systemSources)scan.States[source]=new SystemProbeResult{State="Failed",Reason="failed"};
            }
            sw.Stop();
            systemReboot=scan.RebootRequired;
            foreach(var source in systemSources){
                var rows=scan.Rows.TryGetValue(source,out var list)?list:new List<SystemUpdate>();
                scan.States.TryGetValue(source,out var state);
                PublishSystem(source,rows,state?.State,state?.Reason,sw.ElapsedMilliseconds);
            }
        }
        await Task.WhenAll(Task.Run(Windows,token),Task.Run(()=>UpdateSources.Scan(Publish,token,selectedProbes),token),Task.Run(GitHubTask,token),Task.Run(SystemScan,token));
        token.ThrowIfCancellationRequested();
        var allPackages=items.Values.OfType<Package>().ToArray();
        var duplicates=UpdateAdvisor.AnnotateDuplicates(allPackages);
        var running=UpdateAdvisor.FindRunningApps(allPackages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var worker=AddRow(items,"bundle");
        var packageBatches=rawBatches.Select(b=>new SourceBatch(b.Report.Name,b.Report.Error,b.Report.Reason,
            b.Entries.Select(e=>PackageRow(e.Pkg,e.Id,ignores,duplicates,running,b.Entries.Select(s=>s.Pkg.Name))).ToArray(),
            b.Report.ElapsedMs,b.Report.ExitCode,b.Report.TimedOut,b.Report.Truncated,
            prefs.Privacy?null:b.Report.SafeError,b.Report.Environments,b.MaskedPath,
            UpdateProviderCatalog.TierFor(b.Report.Name))).ToArray();
        if(onlySources==null){
            var cacheEntries=rawBatches.Select(b=>new UpdateProviderCatalog.CachedSourceEntry(
                b.Report.Name,b.Report.Error,b.Report.Reason,b.Report.ElapsedMs,b.Report.ExitCode,
                b.Report.TimedOut,b.Report.Truncated,b.Report.SafeError,b.Report.Environments,
                b.Entries.Select(e=>new UpdateProviderCatalog.CachedPackageRow(
                    e.Pkg.Manager,e.Pkg.Source,e.Pkg.Id,e.Pkg.Name,e.Pkg.Installed,e.Pkg.Available,
                    e.Pkg.Scope,e.Pkg.Environment,e.Pkg.RiskTag)).ToArray())).ToArray();
            UpdateProviderCatalog.SaveCenterCache(Workflow.Local,cacheEntries);
        }
        var batches=packageBatches.Concat(systemBatches).ToArray();
        hubItems=items;
        long freeBytes=CleanupCore.TryReadSystemFreeSpace(out var sysFree)?sysFree:-1L;
        return new JObj{["worker"]=worker,["checkedAt"]=DateTime.UtcNow,["indexStale"]=WinGet.IsIndexStale(Workflow.Local),["systemFreeBytes"]=freeBytes,["duplicates"]=duplicates,["running"]=running.ToArray(),["batches"]=batches,["missing"]=missing,["rebootRequired"]=systemReboot};
    }
    static JObj TrackedRepoRow(UpdateProviderCatalog.TrackedGitHubRepo r,bool privacy)=>new JObj{
        ["repo"]=privacy?"••••":r.Repo,["installedTag"]=r.InstalledTag,["latestTag"]=r.LatestTag,
        ["notes"]=privacy?null:r.Notes,["assetName"]=privacy?null:r.AssetName,
        ["hasChecksums"]=r.HasChecksums,["checkedUtc"]=r.CheckedUtc?.ToString("O")
    };
    async Task<object> Hub(Request req,CancellationToken token){
        var p=req.Data;
        var plan=hubPlan;
        if(req.Method is not ("hub.cache" or "hub.github.list"))hubPlan=null;
        if(req.Method=="hub.cache"){
            var snap=await Task.Run(()=>UpdateProviderCatalog.LoadCenterCache(Workflow.Local),token);
            if(snap==null||prefs.Privacy)return new JObj{["cached"]=false};
            return new JObj{
                ["cached"]=true,
                ["savedUtc"]=snap.SavedUtc.ToString("O"),
                ["batches"]=snap.Sources.Select(s=>new SourceBatch(s.Name,s.State,s.Reason,
                    s.Rows.Select(r=>new JObj{
                        ["id"]="cached:"+r.Manager+"|"+r.Source+"|"+r.Id+"|"+r.Environment,["name"]=prefs.Privacy?"••••":r.Name,
                        ["key"]=r.Manager+"|"+r.Source+"|"+(string.IsNullOrEmpty(r.Environment)?"":r.Environment+"|")+r.Id,
                        ["idText"]=r.Id,["info"]=r.Installed+" → "+r.Available,["installed"]=r.Installed,["available"]=r.Available,
                        ["source"]=r.Source,["manager"]=r.Manager,["scope"]=r.Scope,["env"]=r.Environment,["riskTag"]=r.RiskTag,
                        ["tier"]=UpdateProviderCatalog.TierFor(r.Manager),
                        ["change"]=UpdateAdvisor.ClassifyVersion(r.Installed,r.Available,r.Manager),
                        ["pinned"]=false,["pinsUnknown"]=false,["cached"]=true
                    }).ToArray(),
                    s.ElapsedMs,s.ExitCode,s.TimedOut,s.Truncated,prefs.Privacy?null:s.SafeError,s.Environments,null,
                    UpdateProviderCatalog.TierFor(s.Name))).ToArray()
            };
        }
        if(req.Method=="hub.refreshIndexes"){
            sessionProbes=null;
            var res=await WinGet.RefreshIndexesAsync(token,Workflow.Local);
            return new JObj{["ok"]=res.Ok,["elapsedMs"]=res.ElapsedMs,["detail"]=prefs.Privacy?null:res.Detail};
        }
        if(req.Method=="hub.github.list"){
            var repos=await Task.Run(()=>UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local),token);
            return repos.Select(r=>TrackedRepoRow(r,prefs.Privacy)).ToArray();
        }
        if(req.Method=="hub.github.add"){
            if(prefs.Privacy)throw new InvalidOperationException();
            string repo=p.GetProperty("repo").GetString().Trim();
            string tag=p.TryGetProperty("installedTag",out var it)?it.GetString()?.Trim()??"":"";
            var updated=await Task.Run(()=>{
                var list=UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local).ToList();
                list.RemoveAll(r=>string.Equals(r.Repo,repo,StringComparison.OrdinalIgnoreCase));
                list.Add(new UpdateProviderCatalog.TrackedGitHubRepo(repo,tag,"",null,null));
                UpdateProviderCatalog.SaveTrackedRepos(Workflow.Local,list);
                return UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local);
            },token);
            return updated.Select(r=>TrackedRepoRow(r,false)).ToArray();
        }
        var diagResult=await TryHandleHubDiagnostics(req,p,token);
        if(diagResult.Handled)return diagResult.Result;
        if(req.Method=="hub.managed"){
            var id=p.GetProperty("id").GetGuid();
            if(prefs.Privacy||!hubItems.TryGetValue(id,out var item)||item is not Package pkg||
                pkg.Manager is not ("Go" or "Poetry" or "vcpkg")||pkg.Pinned)throw new InvalidOperationException();
            var tool=await Task.Run(()=>UpdateSources.Detect().Single(t=>t.Name==pkg.Manager),token);
            var preview=await Task.Run(()=>UpdateSources.ManagedTool(tool,pkg,token),token);
            string prompt=preview.Command+"\n"+preview.Version+
                (pkg.Manager=="vcpkg"?"\n"+L.T("Rebuilding ports may take a long time."):"");
            if(!Ask(prompt+"\n"+L.T("Update")+"?"))throw new OperationCanceledException();
            var after=await Task.Run(()=>UpdateSources.ManagedTool(tool,pkg,token,preview.Command+"\n"+preview.Version),token);
            return new JObj{["before"]=preview.Version,["after"]=after.Version};
        }
        if(req.Method=="hub.pipCheck"){
            var warning=await Task.Run(()=>{
                var pipTool=UpdateSources.Probe().FirstOrDefault(x=>x.Name=="pip")?.Tool;
                return pipTool!=null?UpdateSources.RunPipCheck(pipTool,null,token):null;
            },token);
            return new JObj{["ok"]=string.IsNullOrEmpty(warning),["warning"]=prefs.Privacy?null:warning};
        }
        if(req.Method=="hub.github.download"){
            if(prefs.Privacy)throw new InvalidOperationException();
            string repo=p.GetProperty("repo").GetString().Trim();
            var item=UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local)
                .FirstOrDefault(r=>string.Equals(r.Repo,repo,StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidOperationException();
            if(string.IsNullOrEmpty(item.AssetName)||string.IsNullOrEmpty(item.AssetUrl))
                throw new InvalidOperationException();
            string prompt=$"{L.T("Download")} {item.AssetName} ({item.Repo} {item.LatestTag})?\n"
                +(item.HasChecksums?"SHA-256 will be verified against SHA256SUMS. File will NOT be executed automatically.":"No SHA256SUMS published. File will NOT be executed automatically.");
            if(!Ask(prompt))throw new OperationCanceledException();
            string downloads=KnownFolder("downloads");
            if(string.IsNullOrEmpty(downloads)||!FileGuard.SafeDirectory(downloads))
                downloads=PickRoot();
            var dl=await UpdateProviderCatalog.DownloadGitHubAssetAsync(item.Repo,item.AssetName,item.AssetUrl,item.ChecksumsUrl,downloads,token);
            Guid? revealId=null;
            if(dl.Ok&&!string.IsNullOrEmpty(dl.SavedPath))
                revealId=AddRow(hubItems,new DownloadReveal(dl.SavedPath));
            return new JObj{["ok"]=dl.Ok,["sha256Verified"]=dl.Sha256Verified,["sha256"]=dl.Sha256,["errorCode"]=dl.ErrorCode,["revealId"]=revealId};
        }
        if(req.Method=="hub.reveal"){
            if(prefs.Privacy)throw new InvalidOperationException();
            var id=p.GetProperty("id").GetGuid();
            if(!hubItems.TryGetValue(id,out var obj)||obj is not DownloadReveal rev)throw new InvalidOperationException();
            System.Diagnostics.Process.Start(Reveal(rev.Path))?.Dispose();
            return true;
        }
        if(req.Method=="hub.github.remove"){
            string repo=p.GetProperty("repo").GetString().Trim();
            var updated=await Task.Run(()=>{
                var list=UpdateProviderCatalog.LoadTrackedRepos(Workflow.Local).Where(r=>!string.Equals(r.Repo,repo,StringComparison.OrdinalIgnoreCase)).ToArray();
                UpdateProviderCatalog.SaveTrackedRepos(Workflow.Local,list);
                return list;
            },token);
            return updated.Select(r=>TrackedRepoRow(r,prefs.Privacy)).ToArray();
        }
        if(req.Method=="hub.list"){
            bool showUnknown=p.GetProperty("unknown").GetBoolean();
            includeUnknown=showUnknown;
            string tab=p.GetProperty("tab").GetString();
            HashSet<string> onlySources=tab=="center"&&p.TryGetProperty("sources",out var srcs)
                ?srcs.EnumerateArray().Select(s=>s.GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase)
                :null;
            if(onlySources==null){hubItems=new();post=false;}
            if(tab=="center")return await Center(req.Id,showUnknown,token,onlySources);
            var (snapshot,payload)=await Task.Run(()=>ListHub(tab,showUnknown,token),token);
            token.ThrowIfCancellationRequested();
            hubItems=snapshot;
            return payload;
        }
        if(req.Method=="hub.prepare"){
            var ids=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().ToArray();
            if(ids.Length==0||ids.Any(id=>!hubItems.ContainsKey(id)))throw new InvalidOperationException();
            var items=ids.Select(id=>hubItems[id]).ToArray();
            if(!HubPlan.TryParseAction(p.GetProperty("action").GetString(),out var parsedAction))throw new FormatException();
            if(!HubPlan.ValidRows(parsedAction,items))throw new InvalidOperationException();
            if(p.TryGetProperty("preview",out _))return QueueWire(items.OfType<Package>(),prefs.Privacy,
                new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace);
            hubPlan=new HubPlan(Guid.NewGuid(),Environment.TickCount64+60000,parsedAction,items);
            return new JObj{["planId"]=hubPlan.Id};
        }
        if(plan==null||plan.Id==Guid.Empty||p.GetProperty("planId").GetGuid()!=plan.Id||plan.IsExpired(Environment.TickCount64))throw new InvalidOperationException();
        var rows=plan.Rows;
        var action=plan.Action;
        if(action==HubAction.Rollback){
            hubItems=new();
            post=false;
            return await Rollback((UndoRow)rows.Single(),token);
        }
        if(action==HubAction.Show){
            var d=await WinGet.ShowPackageAsync(((Package)rows.Single()).Id,token);
            if(!d.Success)throw new IOException();
            var parts=new[]{d.Publisher,d.Version,d.License,d.Homepage,d.ReleaseNotesUrl,d.Description,d.ReleaseNotes}
                .Where(s=>!string.IsNullOrWhiteSpace(s));
            return new JObj{["details"]=string.Join("\n",parts)};
        }
        if(action==HubAction.Preview){
            var app=(InstalledAppEntry)rows.Single();
            var found=await Task.Run(()=>{
                var rules=new Exclusions(Workflow.Local,home);
                return LeftoverScanner.ScanForRemovedApp(app,rules.Matches,token).Candidates;
            },token);
            return new JObj{
                ["appName"]=prefs.Privacy?"••••":app.DisplayName,
                ["count"]=found.Length,
                ["totalBytes"]=found.Sum(x=>x.SizeBytes),
                ["entries"]=found.Take(40).Select(x=>new JObj{
                    ["path"]=prefs.Privacy?"••••":x.Path,
                    ["bytes"]=x.SizeBytes,
                    ["confidence"]=Confidence(x,app),["files"]=x.FileCount
                }).ToArray()
            };
        }
        if(action==HubAction.Footprint){
            var app=(InstalledAppEntry)rows.Single();
            string cacheKey=$"{app.Scope}|{app.RegistryKeyName}|{app.InstallLocation}";
            if(!footprintCache.TryGetValue(cacheKey,out var fp)){
                fp=await Task.Run(()=>{
                    var rules=new Exclusions(Workflow.Local,home);
                    return InstalledAppsManager.EstimateFootprint(app,rules.Matches,token);
                },token);
                footprintCache[cacheKey]=fp;
            }
            return new JObj{["bytes"]=fp.TotalBytes,["installBytes"]=fp.InstallBytes,["appDataBytes"]=fp.AppDataBytes,["files"]=fp.Files,["truncated"]=fp.Truncated};
        }
        if(action==HubAction.Copy){
            CopyTextToClipboard(UpdateSources.CommandPreview((Package)rows.Single(),includeUnknown));
            return new JObj{["copied"]=true};
        }
        if(prefs.Privacy&&action is HubAction.Export or HubAction.Import)throw new InvalidOperationException();
        if(action==HubAction.Export&&rows.All(r=>r is InstalledAppEntry)){
            var apps=rows.Cast<InstalledAppEntry>().ToArray();
            using var dialog=new SaveFileDialog{Filter="JSON|*.json|CSV|*.csv|HTML|*.html",FileName="CleanupStudio-apps.json",DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
            string ext=Path.GetExtension(dialog.FileName)?.ToLowerInvariant();
            string fmt=ext is ".csv" or ".html"?ext[1..]:"json";
            string targetExt="."+fmt;
            string content=InstalledAppsManager.FormatInventory(apps,fmt);
            await Task.Run(()=>FileGuard.WriteNewText(dialog.FileName,targetExt,content),token);
            return true;
        }
        if(action==HubAction.Export&&rows.Single() is "export" or "bundle"){
            bool bundle=rows.Single() is "bundle";
            using var dialog=new SaveFileDialog{Filter="JSON|*.json",FileName=bundle?"CleanupStudio-packages.json":"packages.json",DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
            if(bundle){
                string json=UpdateAdvisor.ExportBundleJson(hubItems.Values.OfType<Package>());
                await Task.Run(()=>FileGuard.WriteNewText(dialog.FileName,".json",json),token);
            }else if(await WinGet.ExportPackagesAsync(dialog.FileName,token)!=null)throw new IOException();
            return true;
        }
        if(action==HubAction.Import&&rows.Single() is "bundle"){
            using var dialog=new OpenFileDialog{Filter="JSON|*.json",DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
            string filePath=dialog.FileName;
            var imported=await Task.Run(()=>{
                using var file=FileGuard.OpenRegularRead(filePath);
                if(file.Stream.Length is <=0 or >512*1024)throw new InvalidDataException();
                using var reader=new StreamReader(file.Stream,System.Text.Encoding.UTF8,true);
                return UpdateAdvisor.ParseBundleJson(reader.ReadToEnd());
            },token);
            return new JObj{["entries"]=imported.Select(x=>new JObj{
                ["manager"]=x.Manager,["source"]=x.Source,["id"]=x.Id,["name"]=prefs.Privacy?"••••":x.Name,
                ["installed"]=x.Installed,["available"]=x.Available,["command"]=x.Command
            }).ToArray()};
        }
        bool hasPolicy=p.TryGetProperty("reason",out var policyReason);
        if(hasPolicy&&action is not (HubAction.Pin or HubAction.Skip or HubAction.Review))throw new InvalidOperationException();
        string reason=hasPolicy&&!prefs.Privacy?policyReason.GetString():null;
        int reviewDays=hasPolicy?p.GetProperty("reviewDays").GetInt32():0;
        if(action==HubAction.Review){
            if(!hasPolicy)throw new FormatException();
            await Task.Run(()=>updateIgnores.Review((UpdateIgnoreRule)rows.Single(),reviewDays),token);
            return true;
        }
        if(action==HubAction.Skip){
            var pkg=(Package)rows.Single();
            await Task.Run(()=>updateIgnores.Set(pkg,pkg.Available,reason,reviewDays),token);
            return new JObj{["skipped"]=pkg.Available};
        }
        if(action==HubAction.Pin&&rows.Single() is Package localPinPkg&&localPinPkg.Manager!="WinGet"){
            await Task.Run(()=>updateIgnores.Set(localPinPkg,null,reason,reviewDays),token);
            return new JObj{["pinned"]=true};
        }
        if(action==HubAction.Unpin&&rows.Single() is UpdateIgnoreRule or Package){
            if(rows.Single() is Package wingetPkg&&wingetPkg.Manager=="WinGet"&&wingetPkg.Pinned){
                if(await WinGet.UnpinPackageAsync(wingetPkg.Id,token)!=null)throw new IOException();
            }
            string key=rows.Single() is UpdateIgnoreRule r?r.Key:((Package)rows.Single()).Key;
            await Task.Run(()=>updateIgnores.Remove(key),token);
            return new JObj{["unpinned"]=true};
        }
        if(action==HubAction.Update){
            if(!p.TryGetProperty("confirmed",out var ok)||!ok.GetBoolean())throw new OperationCanceledException();
            if(rows[0] is SystemUpdate system){
                token.ThrowIfCancellationRequested();
                hubItems=new();
                post=false;
                activity?.Report("0/1");
                if(operations.Active(req.Id))Notify("package",new JObj{["step"]=1,["total"]=1,["key"]=system.Key,["name"]=prefs.Privacy?"••••":system.Name,["stage"]="installing",["percent"]=(int?)null,["detail"]=""},req.Id);
                var applied=await Task.Run(()=>SystemUpdates.Apply(system,token),token);
                try{auditLog.Append("system-update",1,0,applied.Success?"ok":"failed",false,system.Kind);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
                bool systemHistorySaved=true;
                try{
                    await Task.Run(()=>WinGet.AppendHistory([new WinGetHistoryEntry{
                        Utc=DateTime.UtcNow.ToString("O"),SessionId=Guid.NewGuid().ToString(),
                        Id=system.Id,Name=system.Name,FromVersion=system.Installed,ToVersion=system.Available,
                        Manager="System",Source=system.Source,Success=applied.Success,Message=applied.Reason
                    }]),CancellationToken.None);
                }catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException){
                    systemHistorySaved=false;
                    System.Diagnostics.Debug.WriteLine(error.GetType().Name);
                }
                return new JObj{["historySaved"]=systemHistorySaved,["done"]=applied.Success?1:0,["results"]=new[]{
                    new JObj{["id"]=system.Id,["key"]=system.Key,["name"]=prefs.Privacy?"••••":system.Name,["manager"]=system.Source,
                        ["fromVersion"]=system.Installed,["toVersion"]=system.Available,["state"]=applied.State,
                        ["code"]=applied.Code,["reason"]=applied.Reason,["retryable"]=applied.Retryable,
                        ["detail"]=prefs.Privacy?null:applied.Detail,["success"]=applied.Success}
                }};
            }
            var packages=rows.Cast<Package>().OrderBy(UpdateAdvisor.QueueRank).ToArray();
            token.ThrowIfCancellationRequested();
            hubItems=new();
            post=false;
            // Capture automatic read-only pre-update rollback snapshots (pip freeze / npm ls / winget export).
            bool snapshotSaved=false;
            UpdateSources.Tool pipTool=null;
            try{
                var managers=packages.Select(x=>x.Manager).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(managers.Contains("pip")||managers.Contains("npm")){
                    var probes=UpdateSources.Probe();
                    pipTool=probes.FirstOrDefault(x=>x.Name=="pip")?.Tool;
                    var npmTool=probes.FirstOrDefault(x=>x.Name=="npm")?.Tool;
                    if(pipTool!=null)
                        foreach(var py in packages.Where(x=>x.Manager=="pip").DistinctBy(x=>x.Environment))
                            if(await Task.Run(()=>UpdateSources.SavePreUpdateSnapshot("pip",UpdateSources.ForEnvironment(pipTool,py),Workflow.Local,token),token)!=null)
                                snapshotSaved=true;
                    if(npmTool!=null)
                        foreach(var npm in packages.Where(x=>x.Manager=="npm").DistinctBy(x=>x.Environment))
                            if(await Task.Run(()=>UpdateSources.SavePreUpdateSnapshot("npm",UpdateSources.ForEnvironment(npmTool,npm,token),Workflow.Local,token),token)!=null)
                                snapshotSaved=true;
                }
                if(managers.Contains("WinGet")&&WinGet.PathToExe!=null){
                    string snapDir=Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"snapshots");
                    Directory.CreateDirectory(snapDir);
                    string snapFile=Path.Combine(snapDir,$"winget-pre-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
                    if(await WinGet.ExportPackagesAsync(snapFile,token)==null)snapshotSaved=true;
                }
            }catch(Exception ex) when(ex is not OperationCanceledException){System.Diagnostics.Debug.WriteLine("PreUpdateSnapshot: "+ex.GetType().Name);}
            // Capture the UI synchronization context before starting the WinGet worker.
            var bar=activity;
            using var gate=new UpdateQueueGate();
            activeGate=gate;
            int activeStep=0;
            string activeKey="",activeName="",activeStage="checking";
            int? activePercent=null;
            long lastLiveTick=0;
            object liveGate=new();
            var liveUi=new Progress<object>(payload=>{
                if(!operations.Active(req.Id))return;
                try{Notify("package",payload,req.Id);}
                catch(Exception error){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
            });
            void ReportLive(WinGet.UpdateLiveProgress live){
                if(live==null)return;
                object payload=null;
                lock(liveGate){
                    if(activeStep<=0)return;
                    bool stageChanged=!string.IsNullOrEmpty(live.Stage)&&live.Stage!=activeStage;
                    if(!string.IsNullOrEmpty(live.Stage))activeStage=live.Stage;
                    if(live.Percent.HasValue)activePercent=live.Percent;
                    else if(stageChanged&&activeStage is "verifying" or "installing" or "finishing")activePercent=null;
                    long now=Environment.TickCount64;
                    if(!stageChanged&&now-lastLiveTick<150)return;
                    lastLiveTick=now;
                    payload=new JObj{
                        ["step"]=activeStep,["total"]=packages.Length,["key"]=activeKey,
                        ["name"]=prefs.Privacy?"••••":activeName,
                        ["stage"]=activeStage,["percent"]=activePercent,
                        ["detail"]=prefs.Privacy?"":live.Detail
                    };
                }
                if(payload!=null)((IProgress<object>)liveUi).Report(payload);
            }
            List<PackageUpdate> updates;
            try{
                updates=await WinGet.Update(packages,token,new Progress<(int step,int total,string name)>(p=>{
                if(!operations.Active(req.Id))return;
                try {
                    lock(liveGate){
                        activeStep=p.step;
                        activeKey=packages[p.step-1].Key;
                        activeName=p.name;
                        activeStage="checking";
                        activePercent=null;
                        lastLiveTick=0;
                    }
                    bar?.Report($"{p.step-1}/{p.total}");
                    Notify("package",new JObj{["step"]=p.step,["total"]=p.total,["key"]=packages[p.step-1].Key,["name"]=prefs.Privacy?"••••":p.name,["stage"]="checking",["percent"]=(int?)null,["detail"]=""},req.Id);
                } catch(Exception error){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
                }),includeUnknown:includeUnknown,wait:gate.Wait,onLive:ReportLive);
            }finally{activeGate=null;}
            var session=Guid.NewGuid().ToString();
            var entries=updates.Select(u=>new WinGetHistoryEntry{Utc=DateTime.UtcNow.ToString("O"),SessionId=session,
                Id=u.Package.Id,Name=u.Package.Name,FromVersion=u.Package.Installed,ToVersion=u.Package.Available,
                Manager=u.Package.Manager,Source=u.Package.Source,Success=u.State is PackageUpdateState.Completed or PackageUpdateState.Updated or PackageUpdateState.Current ||
                    (u.State==PackageUpdateState.RebootRequired && u.ErrorCode is WinGet.RebootRequiredToFinish or WinGet.ErrorSuccessRebootRequired),
                Message=u.ReasonCode is not (null or "" or "ok")?u.ReasonCode:u.State.ToString()}).ToArray();
            bool historySaved=true;
            try { await Task.Run(()=>WinGet.AppendHistory(entries),CancellationToken.None); }
            catch(Exception error) {
                historySaved=false;
                System.Diagnostics.Debug.WriteLine(error.GetType().Name);
            }
            string pipCheckWarning=null;
            if(pipTool!=null&&entries.Any(e=>e.Manager=="pip"&&e.Success)&&!token.IsCancellationRequested){
                try{
                    foreach(var py in packages.Where(x=>x.Manager=="pip").DistinctBy(x=>x.Environment)){
                        var warning=await Task.Run(()=>UpdateSources.RunPipCheck(pipTool,py,token),token);
                        if(warning!=null)pipCheckWarning=warning;
                    }
                }
                catch(Exception ex){System.Diagnostics.Debug.WriteLine("RunPipCheck: "+ex.GetType().Name);}
            }
            return new JObj{["historySaved"]=historySaved,["snapshotSaved"]=snapshotSaved,["pipCheckWarning"]=prefs.Privacy?null:pipCheckWarning,["done"]=entries.Count(x=>x.Success),["results"]=packages.Select((pkg,i)=>{
                var u=updates.ElementAtOrDefault(i);
                return new JObj{
                    ["id"]=pkg.Id,["key"]=pkg.Key,["name"]=prefs.Privacy?"••••":pkg.Name,["manager"]=pkg.Manager,
                    ["fromVersion"]=pkg.Installed,["toVersion"]=pkg.Available,
                    ["state"]=u?.State.ToString()??"Skipped",
                    ["code"]=u?.ErrorCode,
                    ["reason"]=u?.ReasonCode??"failed",
                    ["retryable"]=u?.Retryable??false,
                    ["detail"]=prefs.Privacy?null:u?.SafeDetail,
                    ["success"]=i<entries.Length&&entries[i].Success
                };
            }).ToArray()};
        }
        string title=action switch {
            HubAction.Uninstall=>L.T("Run uninstaller?"),
            HubAction.Move=>L.T("Move to quarantine?"),
            HubAction.Toggle=>L.T("Change startup state?"),
            HubAction.Pin or HubAction.Unpin=>"WinGet "+L.T(action switch{HubAction.Pin=>"Pin",HubAction.Unpin=>"Unpin",_=>"Update"})+"?",
            HubAction.Remove=>L.T("Remove for this user? Reinstall via Store or WinGet."),
            _=>throw new FormatException()
        };
        var names=rows.Select(x=>x switch {InstalledAppEntry a=>a.DisplayName,ScanEntry e=>e.Path,DeadShortcutEntry sc=>sc.Shortcut.Path,Remnant rem=>rem.Key,StartupItem s=>s.Name,
            StoreApp a=>a.Name,DriveRecycleInfo d=>d.RootPath,Package u=>u.Id,PinnedPackage b=>b.Id,_=>""});
        if(action==HubAction.Move){
            if(prefs.Privacy)throw new OperationCanceledException();
            long totalBytes=rows.Sum(x=>x switch{ScanEntry e=>e.SizeBytes,DeadShortcutEntry sc=>sc.Shortcut.SizeBytes,_=>0L});
            foreach(var group in rows.Chunk(8)){
                var diff=string.Join("\n",group.Select(x=>x switch{
                    ScanEntry e=>$"{e.Path} → {L.T("Quarantine")} · {e.SizeBytes:N0} B",
                    DeadShortcutEntry sc=>$"{sc.Shortcut.Path} → {L.T("Quarantine")} ({sc.TargetPath})",
                    Remnant rem=>$"HKCU\\{rem.Key} [{(string.IsNullOrEmpty(rem.ValueName)?"(Default)":rem.ValueName)}] = {rem.Location} → ∅ (.reg)",
                    _=>""
                }));
                if(!Ask($"{L.T("Preview leftovers")} · {rows.Length} · {totalBytes:N0} B\n{diff}\n{title}"))
                    throw new OperationCanceledException();
            }
        }
        if(action is not (HubAction.Move or HubAction.Toggle)&&!Ask(title+" ("+rows.Length+")\n"+(prefs.Privacy?"":string.Join("\n",names.Take(12)))))throw new OperationCanceledException();
        if(plan.IsExpired(Environment.TickCount64))throw new OperationCanceledException();
        bool allowRecent=post;
        hubItems=new();
        post=false;
        if(action==HubAction.Toggle)return await Toggle((StartupItem)rows.Single(),null,token);
        if(action==HubAction.Uninstall){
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
            bool registryFailed=false;
            if(!scanFailed){
                try{await ReviewRemnant(app,token);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or
                    InvalidOperationException or System.ComponentModel.Win32Exception){registryFailed=true;}
            }
            hubItems=snapshot;
            post=!scanFailed;
            return new JObj{["rows"]=leftovers,["scanFailed"]=scanFailed||registryFailed};
        }

        return await Task.Run<object>(async ()=>{
            switch(action){
                case HubAction.Move:{
                    var rules=new Exclusions(Workflow.Local,home);
                    if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                    var folders=rows.OfType<ScanEntry>().ToArray();
                    var shortcuts=rows.OfType<DeadShortcutEntry>().ToArray();
                    var remnants=rows.OfType<Remnant>().ToArray();
                    int done=0;
                    long movedBytes=0;
                    if(folders.Length>0){
                        var res=LeftoverScanner.Quarantine(folders,rules.Matches,token,rules,allowRecent:allowRecent);
                        var summary=SummarizeLeftoverQuarantine(folders,res);
                        done+=res.Moved.Count;
                        movedBytes+=summary.Bytes;
                    }
                    if(shortcuts.Length>0){
                        var vault=QuarantineStore.Default();
                        foreach(var sc in shortcuts){
                            token.ThrowIfCancellationRequested();
                            if(rules.Matches(sc.Shortcut.Path)||!AssociationTargetMissing(sc.TargetPath))continue;
                            try{
                                vault.QuarantineFile(sc.Shortcut,null,QuarantineKind.Leftover,token);
                                done++;
                                movedBytes+=sc.Shortcut.SizeBytes;
                            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){}
                        }
                    }
                    foreach(var rem in remnants){
                        token.ThrowIfCancellationRequested();
                        try{
                            if(BackupAndRemoveHkcuRemnant(rem,token))done++;
                        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception){}
                    }
                    string status=done==rows.Length?"ok":done>0?"partial":"failed";
                    auditLog.Append("leftovers",done,movedBytes,status,done>0,"leftovers");
                    return new JObj{["done"]=done};
                }
                case HubAction.Remove:foreach(var app in rows.Cast<StoreApp>())await StoreApp.Query(token,app);break;
                case HubAction.Pin:{
                    var pkg=(Package)rows.Single();
                    if(await WinGet.PinPackageAsync(pkg.Id,token)!=null)throw new IOException();
                    if(!string.IsNullOrWhiteSpace(reason)||reviewDays!=0)updateIgnores.Set(pkg,null,reason,reviewDays);
                    break;
                }
                case HubAction.Unpin:if(await WinGet.UnpinPackageAsync(((PinnedPackage)rows.Single()).Id,token)!=null)throw new IOException();break;
                default:throw new FormatException();
            }
            return true;
        });
    }
}
