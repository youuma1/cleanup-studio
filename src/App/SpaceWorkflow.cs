using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;
internal sealed class SpaceWorkflow(string local,string profile,Func<long> clock,Func<string> systemRoot=null,Func<string[]> readProtectedRoots=null,string snapshotRoot=null):IDisposable {
    readonly Dictionary<Guid,object> objects=new();
    readonly Dictionary<object,Guid> ids=new();
    DiskScanResult disk;
    internal DiskScanResult Disk=>disk;
    internal SnapshotDiff Diff {get;private set;}
    DevSpace dev;
    internal IEnumerable<ScanEntry> Artifacts=>dev?.Items.SelectMany(a=>a.Files)??[];
    Guid scan,plan;
    long expiry,planExpiry;
    DevSpace.Artifact[] selected=[];
    bool dry,direct;
    CancellationTokenSource active;
    internal bool Busy=>Volatile.Read(ref active)!=null;
    internal void Cancel(){try{Volatile.Read(ref active)?.Cancel();}catch(ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }}
    public void Dispose(){
        var cts=Interlocked.Exchange(ref active,null);
        if(cts==null)return;
        try{cts.Cancel();}catch(ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        cts.Dispose();
    }
    readonly Dictionary<string,int> labels=new(StringComparer.OrdinalIgnoreCase);
    string Label(string path,bool directory=true){
        if(!labels.TryGetValue(path,out var index))labels[path]=index=labels.Count;
        return PrivacyPolicy.Alias(path,index,directory);
    }
    internal static string Destination(string path){
        if(ProtectedPaths.IsVirtualDiskPath(path))return "virtual";
        foreach(var part in path.ToLowerInvariant().Split('\\','/').Reverse()){
            switch(part){
                case "docker" or "wsl" or "wsl2":return "virtual";
                case "d3dscache" or "dxcache" or "glcache" or "shadercache" or "shaders" or "optixcache" or "vkcache" or "dxccache" or "nv_cache" or "shader_cache":return "shader";
                case "unity" or "unreal" or "unrealengine" or "deriveddatacache":return "engine";
                case "npm" or ".npm" or "npm-cache" or ".gradle" or "gradle" or "uv" or "ruff" or "pypoetry" or ".cargo" or "pnpm" or "pnpm-cache" or ".conda" or "vcpkg" or "playwright" or "ms-playwright" or "sccache" or "node_modules" or "target" or ".zig-cache" or "zig-cache" or ".nuget":return "developer";
                case "models" or ".ollama" or "ollama" or "huggingface" or "comfyui" or ".lmstudio" or ".triton" or "modelscope" or "foundry" or "lemonade" or "llama.cpp" or "jan" or "anythingllm" or "gpt4all" or "msty" or "localai" or "stabilitymatrix" or "invokeai" or "swarmui":return "ai";
                case "steamapps" or "steam" or "workshop" or "steamlibrary" or "epic games" or "gog galaxy" or "battle.net":return "games";
                case "downloads":return "sweeper";
            }
        }
        return "disk";
    }
    Guid Register(object o) {
        if(ids.TryGetValue(o,out var id))return id;
        objects[id=Guid.NewGuid()]=o;
        return ids[o]=id;
    }
    static object Page<T>(ICollection<T> source,int offset,Func<T,object> map)=>new JObj{
        ["total"]=source.Count,["rows"]=source.Skip(offset).Take(50).Select(map).ToArray()
    };
    object Node(DiskNode n)=>new JObj{["id"]=Register(n),["alias"]=Label(n.FullPath),["name"]=n.Name,["bytes"]=n.TotalBytes,["files"]=n.FileCount,
        ["directories"]=n.DirectoryCount,["delta"]=n.DeltaBytes,["fresh"]=n.IsNew,["self"]=n.SelfBytes,["folder"]=true,
        ["storageFlags"]=n.StorageFlags,["physical"]=n.TotalPhysical,["cloudBytes"]=n.TotalCloud};
    ProtectedPaths.ProtectedRootsSnapshot protectedSnapshot;
    internal ScanEntry Capture(Guid id){
        var location=Location(id);
        if(objects[id] is DiskFileItem file){
            if(file.Scanned is not {HasIdentity:true})throw new IOException();
            return LargestFiles.Capture(file,file.Scanned);
        }
        return FileGuard.Capture(location.path,location.directory);
    }
    object[] Trail(DiskNode node){
        if(node==null)return null;
        var chain=new List<DiskNode>();
        for(var cur=node;cur!=null;cur=cur.Parent)chain.Add(cur);
        chain.Reverse();
        return chain.Select(Node).ToArray();
    }
    object FileRow(DiskFileItem f)=>new JObj{["kind"]=LargestFiles.Kind(f.FullPath),
        ["locked"]=f.Scanned is not {HasIdentity:true}||QuarantineStore.IsSystemRestoreTarget(f.FullPath)||ProtectedPaths.IsVirtualDiskPath(f.FullPath)||
        !(protectedSnapshot?.Complete??true)||ProtectedPaths.IsInProtectedVirtualDiskRoot(f.FullPath,protectedSnapshot?.Roots),["id"]=Register(f),["alias"]=Label(f.FullPath,false),["name"]=f.Name,["bytes"]=f.SizeBytes,
        ["physical"]=f.PhysicalBytes>=0&&f.PhysicalBytes<f.SizeBytes?(long?)f.PhysicalBytes:null,["date"]=f.LastWriteUtc,
        ["storageFlags"]=(f.Scanned?.IsSparseOrCompressed==true?4:0)|
            (f.Scanned!=null&&disk?.HardlinkIds?.Contains(f.Scanned.Id)==true?1:0)};
    object Branch(DiskNode n,int offset)=>new JObj{["node"]=Node(n),["trail"]=Trail(n),["map"]=n.Treemap(48).Select(x=>x.Node!=null?Node(x.Node):new JObj{
        ["id"]=x.kind,["bytes"]=x.bytes,["name"]=x.kind,
        ["storageFlags"]=x.kind=="self"?n.SelfStorageFlags:n.Children.Skip(48).Aggregate(0,(flags,c)=>flags|c.StorageFlags),
        ["physical"]=x.kind=="self"?n.SelfPhysical:n.Children.Skip(48).Sum(c=>c.TotalPhysical),
        ["cloudBytes"]=x.kind=="self"?n.SelfCloud:n.Children.Skip(48).Sum(c=>c.TotalCloud)
    }).ToArray(),["page"]=Page(n.Children,offset,Node)};
    object DevPage(int offset)=>Page(dev.Items,offset,a=>new JObj{["id"]=a.Id,["name"]=Path.GetFileName(Path.GetDirectoryName(a.Path)),
        ["needsGit"]=a.NeedsGit,["modified"]=a.Modified,["path"]=a.Path,["kind"]=a.Kind,["restore"]=a.Restore,["bytes"]=a.Bytes,["eligible"]=a.Recoverable,["partial"]=a.Partial,
        ["days"]=Math.Max(0,(int)(DateTime.UtcNow-a.Activity).TotalDays)});
    internal (string path,bool directory) Location(Guid id)=>objects[id] switch {
        DiskNode node=>(node.FullPath,true), DiskFileItem file=>(file.FullPath,false),_=>throw new IOException()
    };
    internal StorageReport.SliceRow[] SliceRows(Guid[] sliceIds){
        var list=new List<StorageReport.SliceRow>(sliceIds.Length);
        foreach(var id in sliceIds){
            if(!objects.TryGetValue(id,out var obj))continue;
            if(obj is DiskFileItem f)
                list.Add(new(f.Name,LargestFiles.Kind(f.FullPath),f.SizeBytes,f.PhysicalBytes>=0&&f.PhysicalBytes<f.SizeBytes?f.PhysicalBytes:null,f.LastWriteUtc));
            else if(obj is DiskNode n)
                list.Add(new(n.Name,"folder",n.TotalBytes,null,null));
        }
        return list.ToArray();
    }
    internal async Task<object> Dispatch(Request request,Func<string> pick,Func<int,long,bool> confirm,bool inspect=true,Func<string,bool> devConfirm=null,bool Ru=false,IProgress<object> meter=null,bool privacy=false) {
        bool passive=!Shell.NeedsOperationSlot(request.Method);
        if(!passive&&Busy)throw new InvalidOperationException();
        if(disk==null&&request.Method.StartsWith("disk.",StringComparison.Ordinal)&&request.Method is not ("disk.analyze" or "disk.changes"))
            throw new InvalidOperationException();
        var cts=passive?null:new CancellationTokenSource();
        if(cts!=null)Volatile.Write(ref active,cts);
        try {
            var token=cts?.Token??CancellationToken.None;
            var p=request.Data;
            int offset=p.TryGetProperty("offset",out var o)?o.GetInt32():0;
            Guid Id(string key)=>p.GetProperty(key).GetGuid();
            switch(request.Method) {
                case "disk.snapshots":
                case "disk.saveSnapshot":{
                    var currentDisk=disk??throw new InvalidOperationException();
                    var store=new NamedSnapshots(snapshotRoot??local,currentDisk.RootPath);
                    return await Task.Run(()=>{
                        if(request.Method=="disk.saveSnapshot")store.Save(currentDisk,p.GetProperty("name").GetString());
                        return store.List().Select(h=>new JObj{["id"]=h.Id,["name"]=h.Name,["date"]=h.Date,["bytes"]=h.Bytes,["path"]=h.Root}).ToArray();
                    },token);
                }
                case "disk.diff":{
                    var currentDisk=disk??throw new InvalidOperationException();
                    var store=new NamedSnapshots(snapshotRoot??local,currentDisk.RootPath);
                    var diff=await Task.Run(()=>store.Compare(Id("a"),Id("b")),token);
                    Diff=diff;
                    object Group(Func<FolderDelta,bool> filter)=>diff.Changes.Where(filter).Take(100).Select(x=>new JObj{
                        ["path"]=x.Path,["alias"]=Label(x.Path),["delta"]=x.Delta,
                        ["id"]=currentDisk.FindNode(x.Path) is DiskNode n?(Guid?)Register(n):null
                    }).ToArray();
                    return new JObj{["delta"]=diff.Delta,["groups"]=new[]{Group(x=>x.Delta>0),Group(x=>x.Delta<0),
                        Group(x=>x.Added),Group(x=>x.Removed)}};
                }
                case "disk.analyze":{
                    bool system=p.TryGetProperty("system",out var flag)&&flag.GetBoolean();
                    var root=p.TryGetProperty("drive",out var letter)
                        ?(await Task.Run(()=>DriveSummary.Ready(true).Single(d=>d.Letter==letter.GetString()).Letter,token))+@":\"
                        :system?(systemRoot?.Invoke()??Path.GetPathRoot(Environment.SystemDirectory)):pick();
                    ProtectedPaths.ProtectedRootsSnapshot protection=null;
                    var result=await Task.Run(()=>{
                        var scan=DiskAnalyzer.Analyze(root,token,null,null,
                            Path.Combine(AppSettings.AppDataDirectory(snapshotRoot??local),"disk-snapshots"),
                            DiskAnalyzer.DefaultSnapshotMinBytes,DiskAnalyzer.DefaultTopFilesLimit,
                            DiskAnalyzer.DefaultSnapshotFolderLimit,DiskAnalyzer.DefaultMaxSnapshots,
                            DiskAnalyzer.DefaultStaleMinBytes,DiskAnalyzer.DefaultStaleMinAgeDays,
                            DiskAnalyzer.DefaultStaleFilesLimit,null,meter,privacy);
                        if(scan.Totals.RootUnavailable)throw new IOException();
                        if(system) {
                            try {
                                var drive=new DriveInfo(Path.GetPathRoot(root));
                                DiagnosticsService.SaveSpaceSnapshot(snapshotRoot??local,drive.Name,drive.AvailableFreeSpace,drive.TotalSize,DateTime.Now);
                            } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
                                scan.Totals.Errors++;
                            }
                        }
                        protection=readProtectedRoots!=null
                            ?new ProtectedPaths.ProtectedRootsSnapshot(readProtectedRoots(),true,null)
                            :ProtectedPaths.DiscoverVirtualDiskRoots();
                        var stats=scan.Totals;
                        meter?.Report(new JObj{["phase"]="verify",["files"]=stats.Files,["directories"]=stats.Directories,["bytes"]=stats.Bytes});
                        return scan;
                    },token);
                    token.ThrowIfCancellationRequested();
                    protectedSnapshot=protection;
                    disk=result;Diff=null;
                    objects.Clear();ids.Clear();labels.Clear();
                    goto case "disk.current";
                }
                case "disk.current":{
                    var currentDisk=disk??throw new InvalidOperationException();
                    return new JObj{["breakdown"]=currentDisk.Totals.Breakdown,["cloud"]=currentDisk.CloudFiles.Select(x=>new JObj{["path"]=x.Path,["logical"]=x.LogicalBytes,["bytes"]=x.Length}).ToArray(),
                        ["largest"]=currentDisk.TopFiles.Select(FileRow).ToArray(),["recent"]=currentDisk.RecentFiles.Select(files=>Page(files,0,FileRow)).ToArray(),
                        ["categories"]=currentDisk.CategoryBreakdown.Select(c=>new JObj{["id"]=Register(c),["code"]=c.Id,["bytes"]=c.TotalBytes,["files"]=c.FileCount,
                            ["extensions"]=c.TopExtensions.Count==0?null:c.TopExtensions.Select(e=>new JObj{["ext"]=e.Extension,["bytes"]=e.Bytes,["files"]=e.FileCount}).ToArray()}).ToArray(),
                        ["branch"]=Branch(currentDisk.Root,0),["previous"]=currentDisk.PreviousSnapshotUtc,
                        ["directories"]=currentDisk.Totals.Directories,
                        ["errors"]=currentDisk.Totals.Errors,["skipped"]=currentDisk.Totals.Skipped,
                        ["hardlinks"]=currentDisk.Totals.HardlinkDuplicates,["hardlinkSaved"]=currentDisk.Totals.HardlinkSavedBytes};
                }
                case "disk.getNode":return Branch((DiskNode)objects[Id("id")],offset);
                case "disk.getCategories":return Page((disk??throw new InvalidOperationException()).CategoryBreakdown,offset,c=>new JObj{
                    ["id"]=Register(c),["code"]=c.Id,["name"]=c.Id,["bytes"]=c.TotalBytes,["files"]=c.FileCount,["category"]=true,
                    ["extensions"]=c.TopExtensions.Count==0?null:c.TopExtensions.Select(e=>new JObj{["ext"]=e.Extension,["bytes"]=e.Bytes,["files"]=e.FileCount}).ToArray()});
                case "disk.getLargest":return Page(p.TryGetProperty("id",out _)?
                    ((DiskCategoryStats)objects[Id("id")]).TopFiles:(disk??throw new InvalidOperationException()).TopFiles,offset,FileRow);
                case "disk.getStale":return Page((disk??throw new InvalidOperationException()).StaleLargeFiles,offset,FileRow);
                case "disk.getGrowth":return Page((disk??throw new InvalidOperationException()).GrowthNodes.Where(n=>n.DeltaBytes>0).ToArray(),offset,Node);
                case "disk.changes":{
                    string mode=p.TryGetProperty("mode",out var mv)?mv.GetString():"last";
                    var current=disk;
                    var report=await Task.Run(()=>StorageChanges.LoadSaved(snapshotRoot??local,mode,current?.RootPath??Path.GetPathRoot(Environment.SystemDirectory),skipTemporary:current==null),token);
                    if(current!=disk)throw new OperationCanceledException();
                    object MapEntry(StorageChangeEntry e){
                        DiskNode node=disk?.FindNode(e.Path);
                        var trail=Trail(node);
                        return new JObj{
                            ["destination"]=Destination(e.Path),["alias"]=Label(e.Path),["path"]=e.Path,["name"]=e.Name,["currentBytes"]=e.CurrentBytes,["previousBytes"]=e.PreviousBytes,
                            ["deltaBytes"]=e.DeltaBytes,["kind"]=e.Kind,["nodeId"]=node!=null?(Guid?)Register(node):null,["trail"]=trail
                        };
                    }
                    return new JObj{
                        ["status"]=report.Status,["mode"]=report.Mode,["availableModes"]=report.AvailableModes,
                        ["rootPath"]=report.RootPath,["latestUtc"]=report.LatestUtc,["baselineUtc"]=report.BaselineUtc,
                        ["latestTotalBytes"]=report.LatestTotalBytes,["baselineTotalBytes"]=report.BaselineTotalBytes,
                        ["logicalDeltaBytes"]=report.LogicalDeltaBytes,["volumeFreeDeltaBytes"]=report.VolumeFreeDeltaBytes,
                        ["quarantineBytes"]=report.QuarantineBytes,["quarantineCount"]=report.QuarantineCount,["otherDeltaBytes"]=report.OtherDeltaBytes,
                        ["grown"]=report.Grown.Select(MapEntry).ToArray(),
                        ["shrunk"]=(report.Shrunk??[]).Select(MapEntry).ToArray(),
                        ["newFolders"]=report.NewFolders.Select(MapEntry).ToArray(),
                        ["removedFolders"]=report.RemovedFolders.Select(MapEntry).ToArray(),
                        ["trends"]=StorageChanges.ComputeGrowthTrends(report)
                    };
                }
                case "dev.scan":{
                    var root=pick();
                    scan=plan=Guid.Empty;
                    dev=new();
                    await Task.Run(()=>dev.Scan(root,new Exclusions(local,profile),token));
                    var containers=inspect?await Task.Run(()=>Containers.Inspect(token)):null;
                    scan=Guid.NewGuid();
                    expiry=clock()+900000;
                    return new JObj{["scanId"]=scan,["page"]=DevPage(0),["containers"]=containers,["errors"]=dev.Stats.Errors,["skipped"]=dev.Stats.Skipped};
                }
                case "dev.git":{
                    if(privacy||scan==Guid.Empty||scan!=Id("scanId")||clock()>=expiry)throw new InvalidOperationException();
                    var item=dev.Items.Single(x=>x.Id==Id("id"));
                    var folder=Path.GetDirectoryName(item.Path);
                    if(devConfirm?.Invoke(L.T("Run Git status only for trusted projects.")+"\n"+folder)!=true)throw new OperationCanceledException();
                    item.GitApproved=false;
                    var git=await Task.Run(()=>ProjectGit.Inspect(folder,token,item.NeedsGit?item.Path:null),token);
                    item.GitApproved=git.safe;
                    return git;
                }
                case "dev.page":
                    if(scan!=Id("scanId"))throw new InvalidOperationException();
                    return DevPage(offset);
                case "dev.prepare":{
                    plan=Guid.Empty;
                    if(scan!=Id("scanId")||clock()>=expiry)throw new InvalidOperationException();
                    var wanted=p.GetProperty("ids").EnumerateArray().Select(e=>e.GetGuid()).ToHashSet();
                    selected=dev.Items.Where(a=>wanted.Contains(a.Id)&&(!a.NeedsGit||a.GitApproved)&&!a.Partial&&a.Files.Count>0).ToArray();
                    if(selected.Length!=wanted.Count||wanted.Count!=p.GetProperty("ids").GetArrayLength())throw new InvalidOperationException();
                    direct=p.TryGetProperty("direct",out var mode)&&mode.GetBoolean();if(direct)throw new FormatException();dry=p.GetProperty("dryRun").GetBoolean();
                    planExpiry=Math.Min(expiry,clock()+60000);
                    plan=Guid.NewGuid();
                    return new JObj{["planId"]=plan,["count"]=selected.Sum(a=>a.Files.Count),["bytes"]=selected.Sum(a=>a.Recoverable)};
                }
                case "dev.execute":{
                    if(plan!=Id("planId")||clock()>=planExpiry)throw new InvalidOperationException();
                    plan=Guid.Empty;
                    var question=(direct?(L.T("Delete permanently?")):(L.T("Quarantine?")))+"\n"+selected.Length+" • "+selected.Sum(a=>a.Recoverable)+" B\nnpm ci / cargo build / dotnet build / python -m venv .venv";
                    if(!dry&&!(devConfirm?.Invoke(question)??confirm(selected.Sum(a=>a.Files.Count),selected.Sum(a=>a.Recoverable))))return new JObj{["declined"]=true};
                    if(clock()>=planExpiry)throw new InvalidOperationException();
                    if(!dry)scan=Guid.Empty;
                    var watch=Stopwatch.StartNew();
                    using var audit=dry?null:new AuditLogStore(local).Begin("dev",token,!direct);
                    var r=await Task.Run(()=>{
                        var store=new QuarantineStore(Path.Combine(AppSettings.AppDataDirectory(local),"Quarantine"));
                        audit?.Track(store);
                        (long bytes,int skipped) outcome=default;
                        DuplicateQuarantineService.Locked(()=>outcome=DevSpace.Execute(selected,new Exclusions(local,profile),dry,token,direct,store));
                        return outcome;
                    },token);
                    audit?.Complete(r.skipped>0);
                    return new JObj{["bytes"]=r.bytes,["skipped"]=r.skipped,["dryRun"]=dry,["seconds"]=watch.Elapsed.TotalSeconds};
                }
                default:throw new FormatException();
            }
        }finally {
            if(cts!=null&&Interlocked.CompareExchange(ref active,null,cts)==cts)cts.Dispose();
        }
    }
}

internal sealed partial class Shell {
    readonly SpaceWorkflow space;
    internal Func<string> PickRootOverride;
    string PickRoot(string initial=null){
        if(PickRootOverride!=null)return PickRootOverride();
        using var dialog=new FolderBrowserDialog {ShowNewFolderButton=false};
        if(initial!=null&&FileGuard.SafeDirectory(initial))dialog.InitialDirectory=initial;
        if(dialog.ShowDialog(this)!=DialogResult.OK||!FileGuard.SafeDirectory(dialog.SelectedPath))throw new OperationCanceledException();
        return dialog.SelectedPath;
    }
    internal static ProcessStartInfo Reveal(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||path.Contains('"')||
           !File.Exists(path)&&!Directory.Exists(path))throw new IOException();
        return new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){
            UseShellExecute=false,ArgumentList={"/select,",path}};
    }
    bool ActOnLocation(Request req){
        var id=req.Data.GetProperty("id").GetGuid();
        bool quick=req.Method!="disk.exclude";
        var (path,dir)=quick&&aiItems.TryGetValue(id,out var ai)?(ai.Path,ai.IsDirectory):
            quick&&devInspectItems.TryGetValue(id,out var dev)?(dev.Path,Directory.Exists(dev.Path)):space.Location(id);
        path=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));
        var parent=dir?path:Path.GetDirectoryName(path);
        if(prefs.Privacy||!FileGuard.SafeDirectory(parent)||!dir&&(!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))throw new IOException();
        if(req.Method=="shell.copyPath"){CopyTextToClipboard(path);return true;}
        if(req.Method=="shell.openApprovedLocation"){
            Process.Start(Reveal(path))?.Dispose();
            return true;
        }
        if(!Ask((L.T("Exclude this location?"))+"\n"+(prefs.Privacy?"":path)))return false;
        var rules=new Exclusions(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
        rules.SaveRules(rules.TypedRules.Append(rules.CreateRule(path,dir?ExclusionKind.Directory:ExclusionKind.File)));
        return true;
    }
}
