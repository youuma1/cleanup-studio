using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace CleanupStudio;
internal sealed class SpaceWorkflow(string local,string profile,Func<long> clock,Func<string> systemRoot=null,Func<string[]> readProtectedRoots=null,string snapshotRoot=null) {
    readonly Dictionary<Guid,object> objects=new();
    readonly Dictionary<object,Guid> ids=new();
    DiskScanResult disk;
    DevSpace dev;
    Guid scan,plan;
    long expiry,planExpiry;
    DevSpace.Artifact[] selected=[];
    bool dry,direct;
    CancellationTokenSource active;
    internal bool Busy=>active!=null;
    internal void Cancel()=>active?.Cancel();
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
                case "d3dscache" or "dxcache" or "glcache" or "shadercache" or "shaders":return "shader";
                case "unity" or "unreal" or "unrealengine" or "deriveddatacache":return "engine";
                case "npm" or ".npm" or "npm-cache" or ".gradle" or "gradle":return "developer";
                case "models" or ".ollama" or "ollama" or "huggingface" or "comfyui" or ".lmstudio":return "ai";
                case "steamapps" or "steam" or "workshop" or "steamlibrary":return "games";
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
    static object Page<T>(ICollection<T> source,int offset,Func<T,object> map)=>new {
        total=source.Count,rows=source.Skip(offset).Take(50).Select(map).ToArray()
    };
    object Node(DiskNode n)=>new {id=Register(n),alias=Label(n.FullPath),name=n.Name,bytes=n.TotalBytes,files=n.FileCount,
        delta=n.DeltaBytes,fresh=n.IsNew,self=n.SelfBytes,folder=true};
    string[] protectedRoots;
    object FileRow(DiskFileItem f)=>new {locked=ProtectedPaths.IsVirtualDiskPath(f.FullPath)||
        ProtectedPaths.IsInProtectedVirtualDiskRoot(f.FullPath,protectedRoots),id=Register(f),alias=Label(f.FullPath,false),name=f.Name,bytes=f.SizeBytes,date=f.LastWriteUtc};
    object Branch(DiskNode n,int offset)=>new {node=Node(n),map=n.Treemap(48).Select(x=>x.Node!=null?(object)Node(x.Node):new {id=x.kind,bytes=x.bytes,name=x.kind}).ToArray(),page=Page(n.Children,offset,Node)};
    object DevPage(int offset)=>Page(dev.Items,offset,a=>new {id=a.Id,name=Path.GetFileName(Path.GetDirectoryName(a.Path)),
        path=a.Path,kind=a.Kind,restore=a.Restore,bytes=a.Bytes,eligible=a.Recoverable,partial=a.Partial,
        days=Math.Max(0,(int)(DateTime.UtcNow-a.Activity).TotalDays)});
    internal (string path,bool directory) Location(Guid id)=>objects[id] switch {
        DiskNode node=>(node.FullPath,true), DiskFileItem file=>(file.FullPath,false),_=>throw new IOException()
    };
    internal async Task<object> Dispatch(Request request,Func<string> pick,Func<int,long,bool> confirm,bool inspect=true,Func<string,bool> devConfirm=null,bool Ru=false,IProgress<object> meter=null) {
        if(Busy)throw new InvalidOperationException();
        using var cts=active=new();
        try {
            var token=cts.Token;
            var p=request.Data;
            int offset=p.TryGetProperty("offset",out var o)?o.GetInt32():0;
            Guid Id(string key)=>p.GetProperty(key).GetGuid();
            switch(request.Method) {
                case "disk.analyze":{
                    bool system=p.TryGetProperty("system",out var flag)&&flag.GetBoolean();
                    var root=system?(systemRoot?.Invoke()??Path.GetPathRoot(Environment.SystemDirectory)):pick();
                    var result=await Task.Run(()=>{
                        var scan=DiskAnalyzer.Analyze(root,token,null,null,
                            Path.Combine(AppSettings.AppDataDirectory(snapshotRoot??local),"disk-snapshots"),
                            DiskAnalyzer.DefaultSnapshotMinBytes,DiskAnalyzer.DefaultTopFilesLimit,
                            DiskAnalyzer.DefaultSnapshotFolderLimit,DiskAnalyzer.DefaultMaxSnapshots,
                            DiskAnalyzer.DefaultStaleMinBytes,DiskAnalyzer.DefaultStaleMinAgeDays,
                            DiskAnalyzer.DefaultStaleFilesLimit,null,meter);
                        if(scan.Totals.RootUnavailable)throw new IOException();
                        if(system) {
                            try {
                                var drive=new DriveInfo(Path.GetPathRoot(root));
                                DiagnosticsService.SaveSpaceSnapshot(snapshotRoot??local,drive.Name,drive.AvailableFreeSpace,drive.TotalSize,DateTime.Now);
                            } catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
                                scan.Totals.Errors++;
                            }
                        }
                        return scan;
                    },token);
                    protectedRoots=(readProtectedRoots??ProtectedPaths.ProtectedVirtualDiskRoots)();
                    disk=result;
                    objects.Clear();ids.Clear();labels.Clear();
                    goto case "disk.current";
                }
                case "disk.current":{
                    return new {recent=disk.RecentFiles.Select(files=>Page(files,0,FileRow)).ToArray(),
                        categories=disk.CategoryBreakdown.Select(c=>new {id=Register(c),code=c.Id,bytes=c.TotalBytes}).ToArray(),
                        branch=Branch(disk.Root,0),previous=disk.PreviousSnapshotUtc,
                        errors=disk.Totals.Errors,skipped=disk.Totals.Skipped};
                }
                case "disk.getNode":return Branch((DiskNode)objects[Id("id")],offset);
                case "disk.getCategories":return Page(disk.CategoryBreakdown,offset,c=>new {
                    id=Register(c),code=c.Id,name=c.Id,bytes=c.TotalBytes,files=c.FileCount,category=true});
                case "disk.getLargest":return Page(p.TryGetProperty("id",out _)?
                    ((DiskCategoryStats)objects[Id("id")]).TopFiles:disk.TopFiles,offset,FileRow);
                case "disk.getStale":return Page(disk.StaleLargeFiles,offset,FileRow);
                case "disk.getGrowth":return Page(disk.GrowthNodes.Where(n=>n.DeltaBytes>0).ToArray(),offset,Node);
                case "disk.changes":{
                    string mode=p.TryGetProperty("mode",out var mv)?mv.GetString():"last";
                    var report=await Task.Run(()=>StorageChanges.LoadSaved(snapshotRoot??local,mode,disk?.RootPath),token);
                    object MapEntry(StorageChangeEntry e){
                        DiskNode node=disk?.FindNode(e.Path);
                        object[] trail=null;
                        if(node!=null){
                            var chain=new List<DiskNode>();
                            for(var cur=node;cur!=null;cur=cur.Parent)chain.Add(cur);
                            chain.Reverse();
                            trail=chain.Select(Node).ToArray();
                        }
                        return new {
                            destination=Destination(e.Path),alias=Label(e.Path),path=e.Path,name=e.Name,currentBytes=e.CurrentBytes,previousBytes=e.PreviousBytes,
                            deltaBytes=e.DeltaBytes,kind=e.Kind,nodeId=node!=null?(Guid?)Register(node):null,trail
                        };
                    }
                    return new {
                        status=report.Status,mode=report.Mode,availableModes=report.AvailableModes,
                        rootPath=report.RootPath,latestUtc=report.LatestUtc,baselineUtc=report.BaselineUtc,
                        latestTotalBytes=report.LatestTotalBytes,baselineTotalBytes=report.BaselineTotalBytes,
                        logicalDeltaBytes=report.LogicalDeltaBytes,volumeFreeDeltaBytes=report.VolumeFreeDeltaBytes,
                        quarantineBytes=report.QuarantineBytes,otherDeltaBytes=report.OtherDeltaBytes,
                        grown=report.Grown.Select(MapEntry).ToArray(),
                        newFolders=report.NewFolders.Select(MapEntry).ToArray(),
                        removedFolders=report.RemovedFolders.Select(MapEntry).ToArray()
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
                    return new {scanId=scan,page=DevPage(0),containers,errors=dev.Stats.Errors,skipped=dev.Stats.Skipped};
                }
                case "dev.page":
                    if(scan!=Id("scanId"))throw new InvalidOperationException();
                    return DevPage(offset);
                case "dev.prepare":{
                    plan=Guid.Empty;
                    if(scan!=Id("scanId")||clock()>=expiry)throw new InvalidOperationException();
                    var wanted=p.GetProperty("ids").EnumerateArray().Select(e=>e.GetGuid()).ToArray();
                    selected=dev.Items.Where(a=>wanted.Contains(a.Id)&&a.Files.Count>0).ToArray();
                    if(selected.Length!=wanted.Length)throw new InvalidOperationException();
                    direct=p.TryGetProperty("direct",out var mode)&&mode.GetBoolean();if(direct)throw new FormatException();dry=p.GetProperty("dryRun").GetBoolean();
                    planExpiry=Math.Min(expiry,clock()+60000);
                    plan=Guid.NewGuid();
                    return new {planId=plan,count=selected.Sum(a=>a.Files.Count),bytes=selected.Sum(a=>a.Recoverable)};
                }
                case "dev.execute":{
                    if(plan!=Id("planId")||clock()>=planExpiry)throw new InvalidOperationException();
                    plan=Guid.Empty;
                    var question=(direct?(L.T("Delete permanently?")):(L.T("Quarantine?")))+"\n"+selected.Length+" • "+selected.Sum(a=>a.Recoverable)+" B\nnpm ci / cargo build / dotnet build / python -m venv .venv";
                    if(!dry&&!(devConfirm?.Invoke(question)??confirm(selected.Sum(a=>a.Files.Count),selected.Sum(a=>a.Recoverable))))return new {declined=true};
                    if(clock()>=planExpiry)throw new InvalidOperationException();
                    if(!dry)scan=Guid.Empty;
                    var watch=Stopwatch.StartNew();
                    var r=await Task.Run(()=>{(long bytes,int skipped) outcome=default;DuplicateQuarantineService.Locked(()=>outcome=DevSpace.Execute(selected,new Exclusions(local,profile),dry,token,direct,new QuarantineStore(Path.Combine(AppSettings.AppDataDirectory(local),"Quarantine"))));return outcome;});
                    if(!dry)new AuditLogStore(local).Append("dev",selected.Length,r.bytes,r.skipped>0?"partial":"ok",!direct,$"{selected.Length} dev artifacts");
                    return new {bytes=r.bytes,skipped=r.skipped,dryRun=dry,seconds=watch.Elapsed.TotalSeconds};
                }
                default:throw new FormatException();
            }
        }finally {active=null;}
    }
}

internal sealed partial class Shell {
    readonly SpaceWorkflow space;
    internal Func<string> PickRootOverride;
    string PickRoot(){
        if(PickRootOverride!=null)return PickRootOverride();
        using var dialog=new FolderBrowserDialog {ShowNewFolderButton=false};
        if(dialog.ShowDialog(this)!=DialogResult.OK||!FileGuard.SafeDirectory(dialog.SelectedPath))throw new OperationCanceledException();
        return dialog.SelectedPath;
    }
    bool ActOnLocation(Request req){
        var (path,dir)=space.Location(req.Data.GetProperty("id").GetGuid());
        path=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));
        var parent=dir?path:Path.GetDirectoryName(path);
        if(prefs.Privacy||!FileGuard.SafeDirectory(parent)||!dir&&(!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))throw new IOException();
        if(req.Method=="shell.copyPath"){Clipboard.SetText(path);return true;}
        if(req.Method=="shell.openApprovedLocation"){
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){
                UseShellExecute=false,ArgumentList={parent}})?.Dispose();
            return true;
        }
        if(MessageBox.Show(this,(L.T("Exclude this location?"))+"\n"+(prefs.Privacy?"":path),
            Program.Brand,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
        var rules=new Exclusions(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
        rules.SaveRules(rules.TypedRules.Append(rules.CreateRule(path,dir?ExclusionKind.Directory:ExclusionKind.File)));
        return true;
    }
}
