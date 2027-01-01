using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Collections.Generic;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal object LiveDiskSlice {get;set;}
    readonly DropInspector drops=new();
    internal const string Policy="default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    bool resourceFilterInstalled;
    internal static Stream WebAsset(string name){
        var input=typeof(Shell).Assembly.GetManifestResourceStream(name)??throw new InvalidDataException();
        if(!name.EndsWith(".pack",StringComparison.Ordinal))return input;
        using(input){
            Span<byte> header=stackalloc byte[4];
            input.ReadExactly(header);
            int length=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
            if(length is <=0 or >2*1024*1024)throw new InvalidDataException();
            byte[] data=GC.AllocateUninitializedArray<byte>(length);
            using var reader=new System.IO.Compression.BrotliStream(input,System.IO.Compression.CompressionMode.Decompress);
            reader.ReadExactly(data);
            if(reader.ReadByte()!=-1)throw new InvalidDataException();
            return new MemoryStream(data,writable:false);
        }
    }

    bool recovering,awaitingDashboardContent;
    internal int RendererRecoveries=>restarts;
    int restarts;
    internal int MaxRestarts=1;
    CoreWebView2Environment webEnv;
    static readonly Dictionary<string,string> WebFiles=new(StringComparer.Ordinal){
        [Rpc.Page]="ui/index.html",
        [Rpc.Origin+"index.css"]="ui/index.css.pack",
        [Rpc.Origin+"main.js"]="ui/main.js.pack"
    };
    int receiving;
    void OnNavigationStarting(object sender,CoreWebView2NavigationStartingEventArgs e)=>e.Cancel=e.Uri!=Rpc.Page || ready;
    void OnFrameNavigationStarting(object sender,CoreWebView2NavigationStartingEventArgs e)=>e.Cancel=true;
    void OnNewWindowRequested(object sender,CoreWebView2NewWindowRequestedEventArgs e)=>e.Handled=true;
    void OnDownloadStarting(object sender,CoreWebView2DownloadStartingEventArgs e)=>e.Cancel=true;
    void OnPermissionRequested(object sender,CoreWebView2PermissionRequestedEventArgs e)=>e.State=CoreWebView2PermissionState.Deny;
    void OnContentLoading(object sender,CoreWebView2ContentLoadingEventArgs e){
        if(sender!=web||recovering||e.IsErrorPage)return;
        awaitingDashboardContent=false;
        if(Program.Timing)content=Program.Age;
    }
    void OnWebResourceRequested(object sender,CoreWebView2WebResourceRequestedEventArgs e){
        var uri=e.Request.Uri;
        if(Program.Timing){
            if(uri==Rpc.Page)html=Program.Age;
            if(uri.EndsWith(".js",StringComparison.Ordinal))script=Program.Age;
        }
        var type=(uri==Rpc.Page?".html":Path.GetExtension(uri)) switch {
            ".html"=>"text/html",".js"=>"text/javascript",".css"=>"text/css",_=>null
        };
        var env=webEnv;
        if(env!=null && type!=null && e.Request.Method=="GET" && WebFiles.TryGetValue(uri,out string name))
            e.Response=env.CreateWebResourceResponse(WebAsset(name),200,"OK",
                $"Content-Type: {type}; charset=utf-8\r\nContent-Security-Policy: {Policy}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
        else if(env!=null)e.Response=env.CreateWebResourceResponse(null,403,"Forbidden","");
    }
    internal static int RecoveryDrainTimeoutMs=5000;
    internal static async Task<bool> DrainActiveRequestsAsync(Func<bool> isClosing,Func<int> activeCount,int timeoutMs,int pollMs=50){
        long deadline=Environment.TickCount64+Math.Max(0,timeoutMs);
        await Task.Yield();
        while(!isClosing()&&activeCount()!=0){
            if(Environment.TickCount64>=deadline)return false;
            await Task.Delay(pollMs);
        }
        return !isClosing();
    }
    async void ProcessFailed(object sender,CoreWebView2ProcessFailedEventArgs failure){
        if(closing||recovering||sender!=web||failure.ProcessFailedKind is not
           (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited))return;
        recovering=true;
        CancelStartTimeout();
        ready=false;
        timer.Stop();
        operations.CancelCurrent();
        var failed=controller;
        var previous=web;
        bool browserExited=failure.ProcessFailedKind==CoreWebView2ProcessFailedKind.BrowserProcessExited;
        activity?.Dispose();activity=null;
        toolCancel?.Cancel();workflow.Cancel();space.Cancel();
        // Drain requests before the replacement document can reuse numeric IDs, bounded by RecoveryDrainTimeoutMs.
        bool drained=await DrainActiveRequestsAsync(()=>closing,()=>System.Threading.Volatile.Read(ref receiving),RecoveryDrainTimeoutMs);
        if(closing)return;
        if(!drained){
            System.Diagnostics.Trace.TraceWarning("WebView2 recovery drain timed out with {0} active request(s).",System.Threading.Volatile.Read(ref receiving));
            if(!probe&&!Program.Timing&&LiveTest==null)Prompt.Show(L.T("Check the WebView2 Runtime."),this,dark:Dark);
            DestroyHandle();
            return;
        }
        if(restarts>=MaxRestarts||(probe&&LiveTest==null)||Program.Timing){
            if(!probe&&!Program.Timing)Prompt.Show(L.T("Check the WebView2 Runtime."),this,dark:Dark);
            DestroyHandle();
            return;
        }

        restarts++;
        if(!browserExited&&failed!=null){
            try{
                failed.IsVisible=false;
                recovering=false;
                // Navigate to the internal page explicitly. The runtime may be showing an error page.
                await LoadDashboard(previous);
                return;
            }catch(Exception error){
                System.Diagnostics.Debug.WriteLine(error.GetType().Name);
                if(LiveTest!=null)Console.Error.WriteLine(error);
                if(closing||controller!=failed||recovering)return;
                recovering=true;
            }
        }

        controller=null;
        web=null;
        resourceFilterInstalled=false;
        if(browserExited)webEnv=null;
        try{
            previous.ProcessFailed-=ProcessFailed;
            previous.NavigationStarting-=OnNavigationStarting;
            previous.FrameNavigationStarting-=OnFrameNavigationStarting;
            previous.NewWindowRequested-=OnNewWindowRequested;
            previous.DownloadStarting-=OnDownloadStarting;
            previous.PermissionRequested-=OnPermissionRequested;
            previous.WebResourceRequested-=OnWebResourceRequested;
            previous.ContentLoading-=OnContentLoading;
            previous.WebMessageReceived-=Receive;
        }catch(Exception error){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
        try{failed?.Close();}catch(Exception error){System.Diagnostics.Debug.WriteLine(error.GetType().Name);}
        recovering=false;
        Start();
    }

    void Configure(CoreWebView2Environment env){
        webEnv=env;
        web.ProcessFailed+=ProcessFailed;
        var s=web.Settings;
        s.AreHostObjectsAllowed=s.AreDevToolsEnabled=s.AreDefaultContextMenusEnabled=false;
        s.AreDefaultScriptDialogsEnabled=s.AreBrowserAcceleratorKeysEnabled=s.IsStatusBarEnabled=false;
        s.IsPasswordAutosaveEnabled=s.IsGeneralAutofillEnabled=false;
        s.IsWebMessageEnabled=true;
        web.NavigationStarting+=OnNavigationStarting;
        web.FrameNavigationStarting+=OnFrameNavigationStarting;
        web.NewWindowRequested+=OnNewWindowRequested;
        web.DownloadStarting+=OnDownloadStarting;
        web.PermissionRequested+=OnPermissionRequested;
        web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        web.WebResourceRequested+=OnWebResourceRequested;
        resourceFilterInstalled=true;
        web.ContentLoading+=OnContentLoading;
        web.WebMessageReceived+=Receive;
    }
    void Send(object message){
        var target=web;
        if(closing||recovering||awaitingDashboardContent||target==null)return;
        string json=JsonSerializer.Serialize(message);
        if(prefs?.Privacy==true)json=PrivacyPolicy.FilterJson(json);
        try{
            if(target.Source==Rpc.Page)target.PostWebMessageAsJson(json);
        }catch(Exception error) when(error is System.Runtime.InteropServices.COMException or InvalidOperationException){
            // The renderer can exit before ProcessFailed is delivered on the UI thread.
            System.Diagnostics.Debug.WriteLine(error.GetType().Name);
        }
    }
    readonly OperationCoordinator operations=new();
    internal static bool NeedsOperationSlot(string method)=> method is not (
        "init" or "ready" or "folders.preview" or "cancel" or "queue.pause" or "queue.resume" or "preferences" or "hub.cache" or "hub.github.list" or "disk.drives" or "disk.forecast" or "disk.changes" or
        "disk.getNode" or "disk.getCategories" or "disk.getLargest" or "disk.getStale" or "disk.getGrowth");
    void Notify(string method,object data,int operationId=0){
        if(operationId==0||operations.Active(operationId))
            Send(new JObj {["jsonrpc"]="2.0",["method"]=method,["params"]=data,["operationId"]=operationId});
    }
    object initialPreferences;
    object Preferences()=>new JObj {["selections"]=prefs.Selections,["backdrop"]=backdrop,["brand"]=Program.Brand,["dark"]=Dark,["profile"]=(int)AppSettings.ParseCleanupProfile(prefs.CleanupProfile),["theme"]=prefs.ThemeMode,["lang"]=L.Code,["choice"]=prefs.Language??"auto",["languages"]=L.Languages,["dict"]=L.Dict,
        ["accent"]=prefs.UseSystemAccent?Accent():null,["tweaks"]=TweakCatalog.All.Select(x=>x.Id),["privacy"]=prefs.Privacy,["user"]=prefs.Privacy?null:Environment.UserName,["probe"]=probe,["version"]=Program.BuildVersion};
    bool Confirm(int count,long bytes)=>Ask(L.T("Permanently delete {0:N0} items ({1:N0} bytes)?",count,bytes));

    internal static int ErrorCode(Exception ex,bool parsed,int? requestId)=>!parsed?(requestId.HasValue?-32602:-32600):
        ex is OperationCanceledException?-32800:
        ex is UpdateException update?update.Code switch {
            "network"=>-32010,"rateLimited"=>-32011,"missingAsset"=>-32012,"checksum"=>-32013,"disk"=>-32014,
            "busy"=>-32015,"uacCancelled"=>-32016,"rolledBack"=>-32017,"rollbackFailed"=>-32018,
            "managed"=>-32019,"wrongVariant"=>-32020,"installFailed"=>-32021,
            "readOnly"=>-32022,"releaseUnavailable"=>-32023,"changed"=>-32024,"adminRequired"=>-32025,"pathTooLong"=>-32026,_=>-32000
        }:ex.Message switch {
            "unexpectedStreams"=>-32003,"restoreConflict"=>-32002,"changedSinceScan"=>-32001,_=>-32000
        };

    static readonly string[] PreviewFolders=["downloads","documents","pictures"];
    async void Receive(object sender,CoreWebView2WebMessageReceivedEventArgs e){
        if(closing||recovering||awaitingDashboardContent||sender!=web)return;
        receiving++;
        Request req=null;
        int? requestId=null;
        int reserved=0;
        try{
            string source=e.Source;
            if(source!=Rpc.Page||web?.Source!=Rpc.Page)return;
            req=Rpc.Parse(source,e.WebMessageAsJson,out requestId);
            var p=req.Data;
            object result=true;
            if(NeedsOperationSlot(req.Method)){
                operations.Reserve(req.Id);
                reserved=req.Id;
            }
            using var bar=req.Method is "cleanup.scan" or "cleanup.execute" or "disk.analyze" or "dev.scan" or "dev.execute" or "dev.inspect" or "dev.inspect.execute" or "hub.list" or "hub.execute" or "tools.execute" or "duplicates.pick" or "duplicates.drop" or "ai.scan" or "ai.execute" or "sweeper.scan" or "sweeper.execute" ? activity=new TaskbarProgress(Handle) : null;
            IProgress<string> progress=new Progress<string>(v=>{if(!operations.Active(req.Id))return;bar?.Report(v);Notify("stage",v.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '-' or '_')?v:"scan",req.Id);});
            long files=0,bytes=0,last=0;
            IProgress<object> meter=new Progress<object>(v=>Notify("meter",v,req.Id));
            FastScanner.Meter.Value=req.Method is "disk.analyze" or "cleanup.scan"?null:n=>{
                var f=System.Threading.Interlocked.Increment(ref files);
                var b=System.Threading.Interlocked.Add(ref bytes,n);
                long now=Environment.TickCount64;
                if(now-last>=120){last=now;meter.Report(new JObj {["files"]=f,["bytes"]=b});}
            };
            switch(req.Method){
                case "init":mounted=Program.Age;result=initialPreferences??Preferences();initialPreferences=null;break;
                case "ready":Reveal();break;
                case "preferences":
                    initialPreferences=null;
                    var updated=Rpc.Merge(prefs,p);
                    if(!probe)AppSettings.Save(root,updated);
                    prefs=updated;L.Use(prefs.Language);
                    if(!probe&&tray!=null)ConfigureTray();Theme();result=Preferences();break;
                case "palette.index" or "disk.bookmarks" or "disk.bookmarks.add" or "disk.bookmarks.remove" or "boot.pin" or "boot.list" or "boot.save" or "boot.compare" or "boot.drift" or "boot.driftDiff" or "boot.timeline" or "boot.export" or "boot.exportCurrent" or "ai.transfer" or "ai.relocate" or "ai.rollback" or "ai.planStore" or "env.script" or "env.check" or "env.install" or "env.export" or "env.preview" or "filters.move" or "filters.list" or "filters.save" or "filters.remove" or "filters.preview" or "watch.enable" or "watch.remove" or "preset.import" or "preset.export" or "dev.venvScan" or "dev.venvMove" or "dev.venvRestore" or "settings.backup.export" or "settings.backup.preview" or "settings.backup.apply" or "settings" or "settings.save" or "rules.edit" or "rules.drop" or "rules.recover" or "rules.reset" or "games" or "games.add" or "games.remove" or "games.open" or "games.move" or "readiness.open" or "report" or "utility" or "share" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    toolBusy=true;
                    try{using var cancel=toolCancel=new();result=await Extra(req,e,cancel.Token);}
                    finally{toolBusy=false;toolCancel=null;}
                    break;
                case "disk.drives" when !probe:
                    result=await Task.Run(()=>DriveSummary.ReadyWithSnapshots(prefs.Privacy,snapshotLocal).ToArray());break;
                case "disk.forecast" when !probe:
                    result=await Task.Run(HandleForecast);break;
                case "trust.auditScript" or "trust.bundleDiff" or "trust.selfCheck" or "trust.references" or "trust.referenceRemove" or "trust.auditPrune" or "trust.resetCaches" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    toolBusy=true;
                    try{using var cancel=toolCancel=new();result=(await TryHandleHubDiagnostics(req,p,cancel.Token)).Result;}
                    finally{toolBusy=false;toolCancel=null;}
                    break;
                case "trust.status" when !probe:
                    result=await HandleTrustAndUpdates(req,default);break;
                case "ai.scan" or "ai.folders.add" or "ai.folders.remove" or "ai.prepare" or "ai.execute" or "sweeper.plan" or "sweeper.scan" or "sweeper.prepare" or "sweeper.execute" or "dev.inspect" or "dev.inspect.prepare" or "dev.inspect.execute" or "trust.export" or "trust.diagnostics" or "trust.bundle" or "updates.check" or "updates.open" or "updates.auto" or "updates.install" or "updates.copy" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    toolBusy=true;
                    try{
                        using var cancel=toolCancel=new();
                        result=req.Method.StartsWith("ai.",StringComparison.Ordinal)?await HandleAiRadar(req,cancel.Token)
                            :req.Method.StartsWith("sweeper.",StringComparison.Ordinal)?await HandleSweeper(req,cancel.Token)
                            :req.Method.StartsWith("dev.inspect",StringComparison.Ordinal)?await HandleDevInspect(req,cancel.Token)
                            :await HandleTrustAndUpdates(req,cancel.Token);
                    }finally{toolBusy=false;toolCancel=null;}
                    break;
                case "duplicates.preview" when !probe:
                    result=null;
                    if(!prefs.Privacy&&!prefs.HidePhotos&&matches.TryGetValue(p.GetProperty("id").GetGuid(),out var hit)){
                        var photo=await Task.Run(()=>PhotoPreview.Load(hit.file,false));
                        if(!prefs.Privacy&&!prefs.HidePhotos)result=photo;
                    }
                    break;
                case "share.preview":result=PrivacyPolicy.Card(p);break;
                case "share.png" when !probe:result=SharePng(p);break;
                case "drop":
                    var items=e.AdditionalObjects;
                    if(items==null || items.Count is <1 or >32 ||
                       !items.All(o=>o is CoreWebView2File f && Path.IsPathFullyQualified(f.Path)))throw new FormatException();
                    if(probe)dropMatched=items.Count==1 && ((CoreWebView2File)items[0]).Path==dropFixture;
                    result=drops.Inspect(items.Cast<CoreWebView2File>().Select(x=>x.Path).ToArray(),prefs.Privacy);break;
                case "folders.preview" when !probe:
                    result=await Task.Run(()=>PreviewFolders
                        .ToDictionary(key=>key,key=>FolderPreview(KnownFolder(key))));break;
                case "settings" when probe:
                    result=new JObj {["watch"]="Unavailable",["rules"]=Array.Empty<object>(),["ttl"]=30,["threshold"]=10,["schedule"]="Off",["time"]="09:00",["profile"]="Basic"};break;
                case "disk.analyze" when probe&&LiveDiskSlice!=null:result=LiveDiskSlice;break;
                case "disk.analyze" when probe:{
                    var page=new JObj {["total"]=0,["rows"]=Array.Empty<object>()};
                    var node=new JObj {["id"]="root",["name"]="Test",["bytes"]=123,["files"]=1,["self"]=123};
                    result=new JObj {["breakdown"]=new ScanTotals().Breakdown,["branch"]=new JObj {["node"]=node,["map"]=new[]{node},["page"]=page},["categories"]=new[]{new JObj {["id"]="other",["code"]="other",["bytes"]=123}},["recent"]=new[]{page,page,page},["errors"]=0,["skipped"]=0};break;
                }
                case "games" when probe:
                    result=new JObj {["games"]=Array.Empty<object>(),["gpu"]=0,["skipped"]=0,["folders"]=Array.Empty<string>(),
                        ["findings"]=new[]{new Finding("Steam","Unmatched folders",new string('a',180),123,false)}};
                    break;
                case "hub.cache" or "hub.github.list" when !probe:
                    result=await Hub(req,default);break;
                case "hub.list" when probe&&p.GetProperty("tab").GetString()=="storage":
                    result=(await Task.Run(()=>ListHub("storage",false,default))).Payload;break;
                case "tweaks.refresh" or "tweaks.list" or "tweaks.recheck" or "tweaks.prepare" or "tweaks.execute" or "tweaks.import" or "tweaks.export" when !probe:
                case "hub.list" or "hub.prepare" or "hub.execute" or "hub.refreshIndexes" or "hub.pipCheck" or "hub.github.add" or "hub.github.remove" or "hub.github.download" or "hub.platform" or "hub.deadAssociations" or "hub.deadAssociations.remove" or "hub.packageConfig" or "hub.due" or "hub.shellNew" or "hub.shellNew.disable" or "hub.sendTo" or "hub.networkDiag" or "hub.savings" or "hub.pathAudit" or "hub.healthSnapshots" or "hub.healthSnapshotSave" or "hub.healthSnapshotDiff" or "hub.managed" or "hub.reveal" or "vault" or "vault.page" or "vault.count" or "vault.inspect" or "downloads" or "documents" or "pictures" or "duplicates.pick" or "duplicates.drop" or "duplicates.fromDisk" or "unlock.pick" or "unlock.drop" or "unlock.refresh" or "tools.prepare" or "tools.execute" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    toolBusy=true;
                    try{using var cancel=toolCancel=new();result=req.Method.StartsWith("tweaks.",StringComparison.Ordinal)?await TweakRpc(req,cancel.Token):req.Method.StartsWith("hub.",StringComparison.Ordinal)?await Hub(req,cancel.Token):await Tools(req,e,cancel.Token);}
                    finally{toolBusy=false;toolCancel=null;}
                    break;
                case "queue.pause":
                    activeGate?.Pause();result=true;break;
                case "queue.resume":
                    activeGate?.Resume();result=true;break;
                case "cancel":
                    if(operations.Cancel(p.GetProperty("operationId").GetInt32())){
                        toolCancel?.Cancel();workflow.Cancel();space.Cancel();
                    }
                    break;
                case "disk.report" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    var mask=prefs.Privacy||p.GetProperty("private").GetBoolean();
                    var volumes=await Task.Run(()=>DriveSummary.Ready(mask).ToArray());
                    CopyTextToClipboard(StorageReport.Render(mask||prefs.Privacy,p.GetProperty("markdown").GetBoolean(),
                        volumes,space.Disk,space.Diff,aiItems.Values,devInspectItems.Values));
                    result=true;break;
                case "disk.exportSlice" when !probe:{
                    if(workflow.Busy||space.Busy||prefs.Privacy)throw new InvalidOperationException();
                    var ids=p.GetProperty("ids").EnumerateArray().Select(x=>x.GetGuid()).Distinct().ToArray();
                    var slice=space.SliceRows(ids);
                    if(slice.Length==0)throw new InvalidOperationException();
                    using var dialog=new SaveFileDialog{Filter="CSV|*.csv|JSON|*.json",FileName="CleanupStudio-disk-slice.csv",DereferenceLinks=false};
                    if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                    bool isCsv=!string.Equals(Path.GetExtension(dialog.FileName),".json",StringComparison.OrdinalIgnoreCase);
                    string body=StorageReport.RenderSlice(slice,isCsv,prefs.Privacy);
                    await Task.Run(()=>FileGuard.WriteNewText(dialog.FileName,isCsv?".csv":".json",body));
                    result=true;break;
                }
                case "shell.openApprovedLocation" or "shell.copyPath" or "disk.exclude" when !probe:
                    if(workflow.Busy||space.Busy)throw new InvalidOperationException();
                    result=ActOnLocation(req);break;
                case "disk.snapshots" or "disk.saveSnapshot" or "disk.diff" or "disk.current" or "disk.analyze" or "disk.getNode" or "disk.getCategories" or "disk.getLargest" or
                     "disk.getStale" or "disk.getGrowth" or "disk.changes" or "dev.git" or "dev.scan" or "dev.page" or "dev.prepare" or "dev.execute" when !probe:
                    await Task.Yield();
                    if(closing)return;
                    if(NeedsOperationSlot(req.Method)&&!operations.Active(req.Id))throw new OperationCanceledException();
                    if(workflow.Busy&&NeedsOperationSlot(req.Method))throw new InvalidOperationException();
                    result=await space.Dispatch(req,()=>p.TryGetProperty("bookmarkId",out var bm)?ResolveBookmark(bm.GetString()):p.TryGetProperty("dropId",out var dropped)?drops.Resolve(dropped.GetGuid()):PickRoot(req.Method=="dev.scan"&&p.TryGetProperty("folder",out var key)?KnownFolder(key.GetString()):null),Confirm,devConfirm:Ask,Ru:Ru,meter:meter,privacy:prefs.Privacy);break;
                case "cleanup.scan":
                case "cleanup.prepare" when !probe:
                case "cleanup.execute" when !probe:
                    await Task.Yield();
                    if(closing)return;
                    if(!operations.Active(req.Id))throw new OperationCanceledException();
                    if(space.Busy)throw new InvalidOperationException();
                    result=await workflow.Dispatch(req,(n,b)=>!workflow.Direct||Confirm(n,b),progress.Report,meter);break;
                default:Send(new JObj {["jsonrpc"]="2.0",["id"]=req.Id,["error"]=new JObj {["code"]=-32601,["message"]="Method not found"}});return;
            }
            Send(new JObj {["jsonrpc"]="2.0",["id"]=req.Id,["result"]=result});
        }catch(Exception ex){
            int code=ErrorCode(ex,req!=null,requestId);
            Send(new JObj {["jsonrpc"]="2.0",["id"]=requestId,["error"]=new JObj {["code"]=code,["message"]=code==-32003?"Unexpected alternate data stream (ADS)":"Request rejected"}});
        }finally{receiving--;operations.Finish(reserved);if(closing && !workflow.Busy && !space.Busy && !toolBusy && Handle!=0)DestroyHandle();}
    }
}
