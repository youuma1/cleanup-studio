using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal sealed class DuplicateRowDto(Guid id,string name,long bytes,bool keep,bool blocked,string lastWriteUtc,bool hasDate,
        int links=1,bool hardLinked=false,string ext=null,string dimensions=null){
        public Guid id {get;}=id;
        public string name {get;}=name;
        public long bytes {get;}=bytes;
        public bool keep {get;}=keep;
        public bool blocked {get;}=blocked;
        public string lastWriteUtc {get;}=lastWriteUtc;
        public bool hasDate {get;}=hasDate;
        public int links {get;}=links;
        public bool hardLinked {get;}=hardLinked;
        public string ext {get;}=ext;
        public string dimensions {get;}=dimensions;
    }
    internal sealed class DuplicateGroupDto(string hash,DuplicateRowDto[] rows){
        public string hash {get;}=hash;
        public DuplicateRowDto[] rows {get;}=rows;
    }
    internal static DuplicateGroupDto[] FormatDuplicateGroups(
        IEnumerable<DuplicateSet> groups,
        IDictionary<Guid,(DuplicateSet group,ScanEntry file)> map){
        return groups.Select(g=>{
            var keeper=DuplicateSelectionPolicy.ChooseKeeper(g,[]);
            string dims=g.Files.Length>0?PhotoPreview.TryReadDimensions(g.Files[0]):null;
            return new DuplicateGroupDto(g.Hash,g.Files.Select(f=>{
                var id=Guid.NewGuid();map[id]=(g,f);
                var lastWriteUtc=DuplicateSelectionPolicy.FormatLastWriteUtc(f);
                int links=f.Links>int.MaxValue?int.MaxValue:Math.Max(1,(int)f.Links);
                bool hardLinked=links>1;
                string ext=Path.GetExtension(f.Path)?.ToLowerInvariant();
                return new DuplicateRowDto(id,f.Path,f.Length,f==keeper,
                    DuplicateSelectionPolicy.ProtectedDuplicatePath(f.Path)||hardLinked,
                    lastWriteUtc,lastWriteUtc!=null,links,hardLinked,
                    string.IsNullOrEmpty(ext)?null:ext,dims);
            }).ToArray());
        }).ToArray();
    }

    internal static Dictionary<DuplicateSet,ScanEntry> ValidateKeepers(
        IReadOnlyDictionary<Guid,(DuplicateSet group,ScanEntry file)> matches,Guid[] ids,Guid[] keepers){
        var selected=ids.ToHashSet();
        var groups=new HashSet<DuplicateSet>();
        foreach(var id in selected){
            if(!matches.TryGetValue(id,out var match))throw new InvalidOperationException();
            groups.Add(match.group);
        }
        var result=new Dictionary<DuplicateSet,ScanEntry>();
        foreach(var id in keepers){
            if(selected.Contains(id)||!matches.TryGetValue(id,out var match)||!groups.Remove(match.group))
                throw new InvalidOperationException();
            result.Add(match.group,match.file);
        }
        if(groups.Count!=0||selected.Count==0)throw new InvalidOperationException();
        return result;
    }

    internal enum ToolVerb { Restore, RestoreToFolder, Purge, CloseOwner, ShowOwner, QuarantineDisk, QuarantineFile, QuarantineCopies }
    internal sealed record ToolPlan(
        Guid Id,
        long ExpiresAtMs,
        ToolVerb Verb,
        int PurgeDays,
        Guid[] Ids,
        Guid[] Keepers,
        Dictionary<Guid,QuarantineEntry[]> VaultSnapshot,
        ProcessOwner.Owner OwnerSnapshot,
        string TargetPath,
        Guid TargetId,
        Dictionary<Guid,ScanEntry> BoundEntries){
        internal bool IsExpired(long nowMs)=>ExpiresAtMs<=nowMs;
        internal string AuditKind=>Verb switch {
            ToolVerb.Restore or ToolVerb.RestoreToFolder or ToolVerb.Purge=>"quarantine",
            ToolVerb.CloseOwner or ToolVerb.ShowOwner=>"close",
            ToolVerb.QuarantineCopies=>"copies",
            ToolVerb.QuarantineDisk=>"disk",
            ToolVerb.QuarantineFile=>"file",
            _=>"tools"
        };
        internal string AuditDetail=>Verb switch {
            ToolVerb.Restore=>"restore",
            ToolVerb.RestoreToFolder=>"folder",
            ToolVerb.Purge=>PurgeDays>0?"purge"+PurgeDays:"purge",
            ToolVerb.CloseOwner=>"close",
            ToolVerb.ShowOwner=>"show",
            ToolVerb.QuarantineCopies=>"copies",
            ToolVerb.QuarantineDisk=>"disk",
            ToolVerb.QuarantineFile=>"file",
            _=>""
        };
        internal static bool TryParseVerb(string action,out ToolVerb verb,out int purgeDays){
            purgeDays=0;
            switch(action){
                case "restore":verb=ToolVerb.Restore;return true;
                case "folder":verb=ToolVerb.RestoreToFolder;return true;
                case "purge":verb=ToolVerb.Purge;return true;
                case "purge14":verb=ToolVerb.Purge;purgeDays=14;return true;
                case "purge30":verb=ToolVerb.Purge;purgeDays=30;return true;
                case "close":verb=ToolVerb.CloseOwner;return true;
                case "show":verb=ToolVerb.ShowOwner;return true;
                case "disk":verb=ToolVerb.QuarantineDisk;return true;
                case "file":verb=ToolVerb.QuarantineFile;return true;
                case "copies":verb=ToolVerb.QuarantineCopies;return true;
                default:verb=default;return false;
            }
        }
    }

    bool toolBusy;
    CancellationTokenSource toolCancel;
    readonly Dictionary<Guid,(DuplicateSet group,ScanEntry file)> matches=new();
    readonly Dictionary<Guid,ProcessOwner.Owner> owners=new();
    Dictionary<Guid,QuarantineEntry[]> vault=new();
    Guid vaultScan;
    Guid[] vaultOrder=[];
    DateTime vaultAsOf;
    bool vaultUnresolved;
    object VaultPage(int offset){
        const int limit=1024;
        if(offset<0||offset>vaultOrder.Length)throw new FormatException();
        int end=Math.Min(offset+limit,vaultOrder.Length);
        var rows=new object[end-offset];
        for(int i=offset;i<end;i++){
            var id=vaultOrder[i];
            var members=vault[id];
            var x=members[0];
            var summary=QuarantineStore.Summarize(members);
            bool Old(int days)=>summary.OlderThan(days,vaultAsOf);
            rows[i-offset]=VaultWire(id,x,summary,Old(prefs.QuarantineTtlDays),Old(14),Old(30));
        }
        return new JObj {["entries"]=rows,["unresolved"]=vaultUnresolved,["scanId"]=vaultScan,["total"]=vaultOrder.Length};
    }
    internal static object VaultWire(Guid id,QuarantineEntry x,QuarantineSummary summary,bool expired,bool old14,bool old30)=>new JObj {["id"]=id,["name"]=x.OriginalPath,["kind"]=x.Kind,["grouped"]=!string.IsNullOrEmpty(x.GroupId),
                ["bytes"]=summary.TotalBytes,["count"]=summary.Count,["files"]=summary.Files,["date"]=summary.OldestUtc,
                ["expired"]=expired,["old14"]=old14,["old30"]=old30};
    string target;
    Guid targetId;
    ToolPlan pending;
    bool asking;
    bool Ask(string text){
        if(asking||closing||recovering||web==null)return false;
        var owner=web;
        asking=true;
        try{
            bool answer=Prompt.Show(text,this,true,Dark);
            if(closing||owner!=web||toolCancel?.IsCancellationRequested==true)return false;
            controller?.MoveFocus(Microsoft.Web.WebView2.Core.CoreWebView2MoveFocusReason.Programmatic);
            return answer;
        }finally{asking=false;}
    }
    static readonly string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string KnownFolder(string id)=>id switch {
        "downloads"=>DiagnosticsService.DownloadsFolder(),
        "documents"=>Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments,Environment.SpecialFolderOption.DoNotVerify),
        "pictures"=>Environment.GetFolderPath(Environment.SpecialFolder.MyPictures,Environment.SpecialFolderOption.DoNotVerify),
        _=>throw new FormatException()
    };

    // Bounded directory metadata only. Never open file contents or send filenames to the renderer.
    internal static object FolderPreview(string path){
        int files=0,folders=0,seen=0;
        long bytes=0;
        bool partial=false;
        try{
            using var lease=FileGuard.HoldDirectory(path);
            foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos()){
                if(++seen>1024){partial=true;break;}
                if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0||
                    FileGuard.IsCloud((uint)entry.Attributes)){partial=true;continue;}
                if(entry is FileInfo f){files++;bytes+=f.Length;}
                else folders++;
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException){
            return null;
        }
        return new JObj {["files"]=files,["folders"]=folders,["bytes"]=bytes,["partial"]=partial};
    }

    async Task<object> Tools(Request request,CoreWebView2WebMessageReceivedEventArgs e,CancellationToken token){
        var p=request.Data;
        var method=request.Method;
        string Dropped(){
            if(e.AdditionalObjects?.Count!=1||e.AdditionalObjects[0] is not CoreWebView2File f||
                !Path.IsPathFullyQualified(f.Path))throw new IOException();
            return f.Path;
        }
        if(method=="vault.count")return await Task.Run(()=>QuarantineStore.Default().ReadTotals().Count,token);
        if(method=="vault.inspect"){
            var ids=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().ToArray();
            if(ids.Length==0||ids.Any(id=>!vault.ContainsKey(id)))throw new InvalidOperationException();
            var selected=ids.Select(id=>vault[id]).ToArray();
            IProgress<int> progress=new Progress<int>(done=>Notify("vault.progress",done,request.Id));
            var results=await Task.Run(()=>{
                long last=Environment.TickCount64;
                return QuarantineStore.Default().InspectSelection(selected,token,done=>{
                    long now=Environment.TickCount64, prev=System.Threading.Interlocked.Read(ref last);
                    if(done!=ids.Length&&(now-prev<100||System.Threading.Interlocked.CompareExchange(ref last,now,prev)!=prev))return;
                    progress.Report(done);
                });
            },token);
            token.ThrowIfCancellationRequested();
            return ids.Select((id,i)=>new JObj {["id"]=id,["status"]=results[i]}).ToArray();
        }
        if(method=="tools.prepare"){
            pending=null;
            var ids=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidOperationException();
            var action=p.GetProperty("action").GetString();
            if(!ToolPlan.TryParseVerb(action,out var prepVerb,out int purgeDays))throw new FormatException();
            Dictionary<Guid,QuarantineEntry[]> vaultSnap=null;
            ProcessOwner.Owner ownerSnap=null;
            string targetSnap=null;
            Guid targetIdSnap=Guid.Empty;
            Dictionary<Guid,ScanEntry> boundSnap=null;
            Guid[] originals=[];
            if(prepVerb is ToolVerb.Restore or ToolVerb.RestoreToFolder or ToolVerb.Purge){
                if(ids.Any(id=>!vault.ContainsKey(id)))throw new InvalidOperationException();
                vaultSnap=ids.ToDictionary(id=>id,id=>vault[id]);
            }else if(prepVerb is ToolVerb.CloseOwner or ToolVerb.ShowOwner){
                if(ids.Length!=1||!owners.TryGetValue(ids[0],out ownerSnap))throw new InvalidOperationException();
                targetSnap=target;targetIdSnap=targetId;
            }else if(prepVerb is ToolVerb.QuarantineDisk or ToolVerb.QuarantineFile){
                boundSnap=new Dictionary<Guid,ScanEntry>(ids.Length);
                targetSnap=target;targetIdSnap=targetId;
                foreach(var id in ids){
                    var location=prepVerb==ToolVerb.QuarantineDisk?space.Location(id):(path:id==targetId?target:throw new IOException(),directory:false);
                    var captured=await Task.Run(()=>{
                        ProtectedPaths.EnsureEntryAllowed(location.path,location.directory);
                        return prepVerb==ToolVerb.QuarantineDisk?space.Capture(id):FileGuard.Capture(location.path,location.directory);
                    },token);
                    boundSnap.Add(id,captured);
                }
            }else if(prepVerb==ToolVerb.QuarantineCopies){
                originals=p.GetProperty("keepers").EnumerateArray().Select(i=>i.GetGuid()).ToArray();
                ValidateKeepers(matches,ids,originals);
            }
            pending=new ToolPlan(Guid.NewGuid(),Environment.TickCount64+60000,prepVerb,purgeDays,ids,originals,
                vaultSnap,ownerSnap,targetSnap,targetIdSnap,boundSnap);
            return new JObj {["planId"]=pending.Id};
        }
        var plan=pending;
        if(method=="tools.execute")pending=null;
        if(method=="vault.page"){
            if(vaultScan==Guid.Empty||p.GetProperty("scanId").GetGuid()!=vaultScan)throw new InvalidOperationException();
            return VaultPage(p.GetProperty("offset").GetInt32());
        }
        if(method=="vault"){
            vaultScan=Guid.Empty;
            vaultOrder=[];
            vault=new();
            var (snapshot,order,needsRecovery)=await Task.Run(()=>{
                var store=QuarantineStore.Default();
                QuarantineEntry[] entries=[];
                bool unresolved=true;
                DuplicateQuarantineService.Locked(()=>entries=store.ListEntries(out unresolved,presentOnly:true,recover:true));
                var index=new Dictionary<Guid,QuarantineEntry[]>();
                foreach(var group in entries.GroupBy(QuarantineStore.GroupKey)){
                    token.ThrowIfCancellationRequested();
                    index.Add(Guid.NewGuid(),group.ToArray());
                }
                return (index,index.Keys.ToArray(),unresolved);
            },token);
            token.ThrowIfCancellationRequested();
            vault=snapshot;
            vaultOrder=order;
            vaultUnresolved=needsRecovery;
            vaultAsOf=DateTime.UtcNow;
            vaultScan=Guid.NewGuid();
            return VaultPage(0);
        }
        if(method.StartsWith("unlock.",StringComparison.Ordinal)){
            string PickFile(){
                using var dialog=new OpenFileDialog{DereferenceLinks=false};
                if(p.TryGetProperty("folder",out var key)){
                    string folder=KnownFolder(key.GetString());
                    if(!FileGuard.SafeDirectory(folder))throw new IOException();
                    dialog.InitialDirectory=folder;
                }
                return dialog.ShowDialog(this)==DialogResult.OK?dialog.FileName:null;
            }
            var path=method switch {"unlock.drop"=>Dropped(),"unlock.refresh"=>target,_=>PickFile()};
            owners.Clear();targetId=Guid.Empty;
            if(!File.Exists(path))throw new OperationCanceledException();
            target=path;
            var processes=await Task.Run(()=>ProcessOwner.Owners(path),token);
            targetId=Guid.NewGuid();
            return new JObj {["name"]=path,["id"]=targetId,["rows"]=processes.Select(x=>{
                var id=Guid.NewGuid();owners[id]=x;
                return new JObj {["id"]=id,["name"]=x.Name,["path"]=x.Exe,["pid"]=x.Pid,["allowed"]=x.Allowed};
            }).ToArray()};
        }
        if(method!="tools.execute"){
            string DiskFolder(Guid id){
                var loc=space.Location(id);
                return loc.directory?loc.path:throw new IOException();
            }
            var path=method switch {"downloads" or "documents" or "pictures"=>KnownFolder(method),"duplicates.drop"=>Dropped(),"duplicates.fromDisk"=>DiskFolder(p.GetProperty("id").GetGuid()),_=>PickRoot()};
            matches.Clear();
            if(string.IsNullOrEmpty(path))throw new OperationCanceledException();
            if(!FileGuard.SafeDirectory(path)||DevSpace.Protected(path))throw new IOException();
            IProgress<(long Files,long Bytes)> hashMeter=new Progress<(long Files,long Bytes)>(m=>Notify("meter",new JObj {["files"]=m.Files,["bytes"]=m.Bytes},request.Id));
            var scan=await Task.Run(()=>DuplicateFinder.Find(path,token,null,(f,b)=>hashMeter.Report((f,b)),DuplicateHashCache.Default(Workflow.Local)),token);
            return FormatDuplicateGroups(scan.Groups,matches);
        }
        if(plan==null||plan.Id==Guid.Empty||plan.Id!=p.GetProperty("planId").GetGuid()||plan.IsExpired(Environment.TickCount64))throw new IOException();
        var idsToUse=plan.Ids;
        var verb=plan.Verb;
        int days=plan.PurgeDays;
        var folder=verb==ToolVerb.RestoreToFolder?PickRoot():null;
        if(verb==ToolVerb.RestoreToFolder&&string.IsNullOrEmpty(folder))throw new OperationCanceledException();
        if(verb==ToolVerb.ShowOwner){
            if(prefs.Privacy)throw new IOException();
            var showOwner=plan.OwnerSnapshot??throw new InvalidOperationException();
            var exe=showOwner.Exe;
            if(!File.Exists(exe))throw new IOException();
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){ArgumentList={Path.GetDirectoryName(exe)}})?.Dispose();
            return true;
        }
        Dictionary<Guid,QuarantineEntry[]> vaultSnapshot=null;
        if(verb is ToolVerb.Restore or ToolVerb.RestoreToFolder or ToolVerb.Purge){
            vaultSnapshot=plan.VaultSnapshot??throw new InvalidOperationException();
            if(idsToUse.Any(id=>!vault.ContainsKey(id)||!vaultSnapshot.ContainsKey(id)))throw new InvalidOperationException();
        }
        var ownerSnapshot=verb==ToolVerb.CloseOwner?(plan.OwnerSnapshot??throw new InvalidOperationException()):null;
        var targetSnapshot=plan.TargetPath;
        var targetIdSnapshot=plan.TargetId;
        var boundSnapshot=verb is ToolVerb.QuarantineDisk or ToolVerb.QuarantineFile?(plan.BoundEntries??throw new InvalidOperationException()):null;
        if(verb==ToolVerb.Purge&&(!p.TryGetProperty("confirmed",out var consent)||!consent.GetBoolean()))
            throw new OperationCanceledException();
        if(verb==ToolVerb.CloseOwner&&!Ask(L.T("Request window close? PID ")+(ownerSnapshot?.Pid??throw new InvalidOperationException())))
            throw new OperationCanceledException();
        if(plan.IsExpired(Environment.TickCount64))throw new OperationCanceledException();
        if(vaultSnapshot!=null){
            var removedIds=idsToUse.ToHashSet();
            foreach(var id in idsToUse)vault.Remove(id);
            vaultOrder=vaultOrder.Where(id=>!removedIds.Contains(id)).ToArray();
            if(vaultOrder.Length==0)vaultScan=Guid.Empty;
        }
        if(verb==ToolVerb.QuarantineFile){targetId=Guid.Empty;owners.Clear();}
        var purgeUi=new Progress<object>(v=>Notify("vault.purge",v,request.Id));
        var meterUi=new Progress<object>(v=>Notify("meter",v,request.Id));
        void EmitTransfer(int done,int total,long movedBytes,long totalBytes,string label){
            activity?.Report($"{done}/{Math.Max(1,total)}");
            ((IProgress<object>)meterUi).Report(new JObj {["action"]="transfer",["files"]=done,["totalFiles"]=total,["bytes"]=movedBytes,["totalBytes"]=totalBytes,["item"]=prefs.Privacy?"":label});
        }
        static long? Free(){
            try{return new DriveInfo(Path.GetPathRoot(QuarantineStore.DefaultRoot)).AvailableFreeSpace;}
            catch(IOException){return null;}
        }
        var before=verb==ToolVerb.Purge?Free():null;
        long deletedBytes=0,deletedFiles=0;
        QuarantineStore.PurgeBatchResult purgeResult=null;
        var purgeIds=idsToUse;
        using var audit=auditLog.Begin(plan.AuditKind,token,verb is not (ToolVerb.Purge or ToolVerb.CloseOwner),plan.AuditDetail);
        await Task.Run(()=>{
            if(verb==ToolVerb.CloseOwner){
                var closeOwner=ownerSnapshot??throw new InvalidOperationException();
                ProcessOwner.Close(targetSnapshot,closeOwner);
                audit.Record(0);return;
            }
            var store=audit.Track(QuarantineStore.Default());
            if(verb==ToolVerb.QuarantineCopies){
                var keepers=ValidateKeepers(matches,idsToUse,plan.Keepers);
                long totalCopyBytes=idsToUse.Sum(id=>matches[id].file.Length);
                long movedBytes=0;
                int doneCopies=0;
                EmitTransfer(0,idsToUse.Length,0,totalCopyBytes,matches[idsToUse[0]].file.Name);
                DuplicateQuarantineService.Locked(()=>{
                    using var batch=store.BeginBatch();
                    foreach(var group in idsToUse.Select(id=>matches[id]).GroupBy(x=>x.group)){
                        var files=group.Select(x=>x.file).ToArray();
                        var keeper=keepers[group.Key];
                        DuplicateQuarantineService.MoveLocked(group.Key,keeper,files,Workflow.Local,home,store,token);
                        movedBytes+=files.Sum(f=>f.Length);
                        doneCopies+=files.Length;
                        EmitTransfer(doneCopies,idsToUse.Length,movedBytes,totalCopyBytes,files[^1].Name);
                    }
                });
                return;
            }
            DuplicateQuarantineService.Locked(()=>{
                if(verb==ToolVerb.Purge){
                    var groups=idsToUse.Select(id=>vaultSnapshot?[id]??throw new InvalidOperationException()).ToArray();
                    long lastPurgeTick=-1000;
                    int completedGroups=0;
                    void EmitPurge(int done,int total,bool force=false){
                        long nowTick=Environment.TickCount64;
                        if(!force&&nowTick-lastPurgeTick<100)return;
                        lastPurgeTick=nowTick;
                        ((IProgress<object>)purgeUi).Report(new JObj {["done"]=done,["total"]=total,["deleted"]=completedGroups,["deletedFiles"]=deletedFiles,["deletedBytes"]=deletedBytes});
                    }
                    EmitPurge(0,groups.Length,true);
                    purgeResult=store.PurgeSelected(groups,days,token,entry=>{
                        audit.Record(entry.SizeBytes);
                        deletedFiles+=entry.FileCount;
                        deletedBytes+=entry.SizeBytes;
                    },(done,total)=>EmitPurge(done,total,done>=total),deleted=>completedGroups=deleted);
                    EmitPurge(groups.Length-purgeResult.NotProcessed,groups.Length,true);
                    return;
                }
                using var batch=verb is ToolVerb.QuarantineDisk or ToolVerb.QuarantineFile?store.BeginBatch():null;
                Exclusions rules=verb is ToolVerb.QuarantineDisk or ToolVerb.QuarantineFile?new Exclusions(Workflow.Local,home):null;
                int doneCount=0;
                foreach(var id in idsToUse){
                    token.ThrowIfCancellationRequested();
                    switch(verb){
                        case ToolVerb.Restore:{
                            var entries=vaultSnapshot?[id]??throw new InvalidOperationException();
                            EmitTransfer(doneCount,idsToUse.Length,0,0,"");
                            store.RestoreEntry(entries[0].Id,token,entries);
                            audit.Record(entries.Sum(e=>e.SizeBytes));
                            break;
                        }
                        case ToolVerb.RestoreToFolder:{
                            var entries=vaultSnapshot?[id]??throw new InvalidOperationException();
                            var destFolder=folder??throw new InvalidOperationException();
                            EmitTransfer(doneCount,idsToUse.Length,0,0,"");
                            store.RestoreEntryTo(entries[0].Id,destFolder,token,entries);
                            audit.Record(entries.Sum(e=>e.SizeBytes));
                            break;
                        }
                        case ToolVerb.QuarantineDisk:
                        case ToolVerb.QuarantineFile:{
                            var entries=boundSnapshot??throw new InvalidOperationException();
                            var entry=entries[id];
                            string path=verb==ToolVerb.QuarantineDisk?entry.Path:id==targetIdSnapshot?targetSnapshot:throw new IOException();
                            string nativePath=FileGuard.NativePath(path);
                            long fSize=!entry.Directory&&File.Exists(nativePath)?new FileInfo(nativePath).Length:entry.Length;
                            EmitTransfer(doneCount,idsToUse.Length,0,fSize,Path.GetFileName(path));
                            if(verb==ToolVerb.QuarantineDisk&&entry.Directory){
                                path=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).TrimEnd('\\');
                                var parent=Path.GetDirectoryName(path);
                                if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(path)||
                                    Enum.GetValues<Environment.SpecialFolder>().Select(f=>Environment.GetFolderPath(f))
                                        .Any(p=>p.Equals(path,StringComparison.OrdinalIgnoreCase)||p.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase)))throw new IOException();
                                ProtectedPaths.EnsureDirectoryAllowed(path);
                                DuplicateQuarantineService.Check(rules,path);
                                store.QuarantineDirectory(entry,f=>DuplicateQuarantineService.Check(rules,f.Path),token,QuarantineKind.DiskAnalyzer);
                                break;
                            }
                            if(!File.Exists(nativePath)||verb==ToolVerb.QuarantineFile&&ProcessOwner.Owners(path).Length>0)throw new IOException();
                            ProtectedPaths.EnsureFileAllowed(path);
                            DuplicateQuarantineService.Check(rules,path);
                            store.QuarantineFile(entry,null,QuarantineKind.DiskAnalyzer,token,onBytesProgress:(copied,tot)=>EmitTransfer(doneCount,idsToUse.Length,copied,tot,Path.GetFileName(path)));
                            break;
                        }
                        default:throw new IOException();
                    }
                    doneCount++;
                    EmitTransfer(doneCount,idsToUse.Length,0,0,"");
                }
            });
        },token);
        if(verb==ToolVerb.QuarantineCopies)foreach(var id in idsToUse)matches.Remove(id);
        if(verb==ToolVerb.Purge&&purgeResult!=null){
            bool anyIssue=purgeResult.Locked>0||purgeResult.Unverified>0||purgeResult.Failed>0||purgeResult.NotProcessed>0;
            if(purgeResult.Deleted>0||!anyIssue)audit.Complete(anyIssue);
        }else{
            audit.Complete();
        }
        long? delta=before.HasValue?Free()-before:null;
        if(verb==ToolVerb.Purge&&purgeResult!=null){
            var mapped=purgeResult.Items.Select(i=>new JObj {
                ["id"]=purgeIds[i.Index],
                ["status"]=i.Status,
                ["reason"]=i.Reason,
                ["entries"]=i.Entries
            }).ToArray();
            return new JObj {
                ["delta"]=delta,
                ["deletedBytes"]=deletedBytes,["deletedFiles"]=deletedFiles,["purged"]=purgeResult.Deleted,
                ["entriesDeleted"]=purgeResult.EntriesDeleted,
                ["locked"]=purgeResult.Locked,
                ["unverified"]=purgeResult.Unverified,
                ["failed"]=purgeResult.Failed,
                ["notProcessed"]=purgeResult.NotProcessed,
                ["results"]=mapped
            };
        }
        return new JObj {["delta"]=delta};
    }
}
