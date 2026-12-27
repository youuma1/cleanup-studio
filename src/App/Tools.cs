using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal sealed record DuplicateRowDto(Guid id,string name,long bytes,bool keep,bool blocked,string lastWriteUtc,bool hasDate);
    internal sealed record DuplicateGroupDto(string hash,DuplicateRowDto[] rows);
    internal static DuplicateGroupDto[] FormatDuplicateGroups(
        IEnumerable<DuplicateSet> groups,
        IDictionary<Guid,(DuplicateSet group,ScanEntry file)> map){
        return groups.Select(g=>{
            var keeper=DuplicateSelectionPolicy.ChooseKeeper(g,[]);
            return new DuplicateGroupDto(g.Hash,g.Files.Select(f=>{
                var id=Guid.NewGuid();map[id]=(g,f);
                var lastWriteUtc=DuplicateSelectionPolicy.FormatLastWriteUtc(f);
                return new DuplicateRowDto(id,f.Path,f.Length,f==keeper,
                    DuplicateSelectionPolicy.ProtectedDuplicatePath(f.Path),
                    lastWriteUtc,lastWriteUtc!=null);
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

    bool toolBusy;
    CancellationTokenSource toolCancel;
    readonly Dictionary<Guid,(DuplicateSet group,ScanEntry file)> matches=new();
    readonly Dictionary<Guid,ProcessOwner.Owner> owners=new();
    Dictionary<Guid,QuarantineEntry[]> vault=new();
    readonly Dictionary<Guid,ScanEntry> bound=new();
    string target;
    Guid targetId;
    (Guid id,long expires,string verb,Guid[] ids,Guid[] originals) pending;
    bool asking;
    bool Ask(string text){
        if(asking||closing||recovering||web==null)return false;
        var owner=web;
        asking=true;
        try{
            var answer=MessageBox.Show(this,text,Program.Brand,MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2);
            if(closing||owner!=web||toolCancel?.IsCancellationRequested==true)return false;
            controller?.MoveFocus(Microsoft.Web.WebView2.Core.CoreWebView2MoveFocusReason.Programmatic);
            return answer==DialogResult.Yes;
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
        return new {files,folders,bytes,partial};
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
            return ids.Select((id,i)=>new {id,status=results[i]}).ToArray();
        }
        if(method=="tools.prepare"){
            pending=default;
            var ids=p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).Distinct().ToArray();
            if(ids.Length==0)throw new InvalidOperationException();
            bound.Clear();
            var action=p.GetProperty("action").GetString();
            if(action is "restore" or "folder" or "purge" or "purge14" or "purge30"){
                if(ids.Any(id=>!vault.ContainsKey(id)))throw new InvalidOperationException();
            }else if(action is "close" or "show"){
                if(ids.Length!=1||!owners.ContainsKey(ids[0]))throw new InvalidOperationException();
            }else if(action is "disk" or "file"){
                foreach(var id in ids){
                    var location=action=="disk"?space.Location(id):(path:id==targetId?target:throw new IOException(),directory:false);
                    ProtectedPaths.EnsureEntryAllowed(location.path,location.directory);
                    bound.Add(id,action=="disk"?space.Capture(id):FileGuard.Capture(location.path,location.directory));
                }
            }
            Guid[] originals=action=="copies"?p.GetProperty("keepers").EnumerateArray().Select(i=>i.GetGuid()).ToArray():[];
            if(action=="copies")ValidateKeepers(matches,ids,originals);
            pending=(Guid.NewGuid(),Environment.TickCount64+60000,action,ids,originals);
            return new {planId=pending.id};
        }
        var plan=pending;
        if(method=="tools.execute")pending=default;
        if(method=="vault"){
            vault=new();
            var ttl=prefs.QuarantineTtlDays;
            var (snapshot,response)=await Task.Run(()=>{
                var store=QuarantineStore.Default();
                QuarantineEntry[] entries=[];
                bool unresolved=true;
                DuplicateQuarantineService.Locked(()=>entries=store.ListEntries(out unresolved,presentOnly:true,recover:true));
                var now=DateTime.UtcNow;
                var index=new Dictionary<Guid,QuarantineEntry[]>();
                var rows=entries.GroupBy(QuarantineStore.GroupKey).Select(group=>{
                    token.ThrowIfCancellationRequested();
                    var members=group.ToArray();
                    var x=members[0];
                    var summary=QuarantineStore.Summarize(members);
                    bool Old(int days)=>summary.OlderThan(days,now);
                    var id=Guid.NewGuid();
                    index.Add(id,members);
                    return new {id,name=x.OriginalPath,kind=x.Kind,grouped=!string.IsNullOrEmpty(x.GroupId),bytes=summary.TotalBytes,count=summary.Count,files=summary.Files,date=summary.OldestUtc,expired=Old(ttl),old14=Old(14),old30=Old(30)};
                }).ToArray();
                return (index,new {entries=rows,unresolved});
            },token);
            token.ThrowIfCancellationRequested();
            vault=snapshot;
            return response;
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
            return new {name=path,id=targetId,rows=processes.Select(x=>{
                var id=Guid.NewGuid();owners[id]=x;
                return new {id,name=x.Name,path=x.Exe,pid=x.Pid,allowed=x.Allowed};
            }).ToArray()};
        }
        if(method!="tools.execute"){
            var path=method switch {"downloads" or "documents" or "pictures"=>KnownFolder(method),"duplicates.drop"=>Dropped(),_=>PickRoot()};
            matches.Clear();
            if(string.IsNullOrEmpty(path))throw new OperationCanceledException();
            if(!FileGuard.SafeDirectory(path)||DevSpace.Protected(path))throw new IOException();
            IProgress<(long Files,long Bytes)> hashMeter=new Progress<(long Files,long Bytes)>(m=>Notify("meter",new {files=m.Files,bytes=m.Bytes},request.Id));
            var scan=await Task.Run(()=>DuplicateFinder.Find(path,token,null,(f,b)=>hashMeter.Report((f,b))),token);
            return FormatDuplicateGroups(scan.Groups,matches);
        }
        if(plan.id==Guid.Empty||plan.id!=p.GetProperty("planId").GetGuid()||plan.expires<=Environment.TickCount64)throw new IOException();
        var idsToUse=plan.ids;
        var verb=plan.verb;
        int days=verb switch {"purge14"=>14,"purge30"=>30,_=>0};
        if(days>0)verb="purge";
        var folder=verb=="folder"?PickRoot():null;
        if(verb=="folder"&&string.IsNullOrEmpty(folder))throw new OperationCanceledException();
        if(verb=="show"){
            if(prefs.Privacy)throw new IOException();
            var exe=owners[idsToUse.Single()].Exe;
            if(!File.Exists(exe))throw new IOException();
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){ArgumentList={Path.GetDirectoryName(exe)}})?.Dispose();
            return true;
        }
        var vaultSnapshot=verb is "restore" or "folder" or "purge"?vault:null;
        if(vaultSnapshot!=null&&idsToUse.Any(id=>!vaultSnapshot.ContainsKey(id)))throw new InvalidOperationException();
        var ownerSnapshot=verb=="close"?owners[idsToUse.Single()]:null;
        var targetSnapshot=target;
        var targetIdSnapshot=targetId;
        var boundSnapshot=verb is "disk" or "file"?new Dictionary<Guid,ScanEntry>(bound):null;
        string question=verb switch {
            "purge"=>L.T("Delete permanently?"),
            "restore" or "folder"=>L.T("Restore?"),
            "close"=>(L.T("Request window close? PID "))+ownerSnapshot.Pid,
            _=>L.T("Move to quarantine?")};
        if(verb=="purge"){
            var selection=idsToUse.SelectMany(id=>vaultSnapshot[id]).ToArray();
            question+=$"\n{L.T("Items")} {selection.Length:N0} · {L.T("Files")} {selection.Sum(e=>(long)e.FileCount):N0} · {L.T("Total bytes")} {selection.Sum(e=>e.SizeBytes):N0}";
        }else question+=" × "+idsToUse.Length;
        if(!Ask(question)||plan.expires<=Environment.TickCount64)throw new OperationCanceledException();
        if(vaultSnapshot!=null)vault=new();
        if(boundSnapshot!=null)bound.Clear();
        if(verb=="file"){targetId=Guid.Empty;owners.Clear();}
        var meterUi=new Progress<object>(v=>Notify("meter",v,request.Id));
        void EmitTransfer(int done,int total,long movedBytes,long totalBytes,string label){
            activity?.Report($"{done}/{Math.Max(1,total)}");
            ((IProgress<object>)meterUi).Report(new {action="transfer",files=done,totalFiles=total,bytes=movedBytes,totalBytes,item=prefs.Privacy?"":label});
        }
        static long? Free(){
            try{return new DriveInfo(Path.GetPathRoot(QuarantineStore.DefaultRoot)).AvailableFreeSpace;}
            catch(IOException){return null;}
        }
        var before=verb=="purge"?Free():null;
        using var audit=auditLog.Begin(verb is "restore" or "folder" or "purge"?"quarantine":verb,token,verb is not ("purge" or "close"),verb);
        await Task.Run(()=>{
            if(verb=="close"){ProcessOwner.Close(targetSnapshot,ownerSnapshot);audit.Record(0);return;}
            var store=audit.Track(QuarantineStore.Default());
            if(verb=="copies"){
                var keepers=ValidateKeepers(matches,idsToUse,plan.originals);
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
                using var batch=verb is "disk" or "file"?store.BeginBatch():null;
                int doneCount=0;
                foreach(var id in idsToUse){
                    token.ThrowIfCancellationRequested();
                    switch(verb){
                        case "restore":EmitTransfer(doneCount,idsToUse.Length,0,0,"");store.RestoreEntry(vaultSnapshot[id][0].Id,token,vaultSnapshot[id]);break;
                        case "folder":EmitTransfer(doneCount,idsToUse.Length,0,0,"");store.RestoreEntryTo(vaultSnapshot[id][0].Id,folder,token,vaultSnapshot[id]);break;
                        case "purge":EmitTransfer(doneCount,idsToUse.Length,0,0,"");store.PurgeEntry(vaultSnapshot[id][0].Id,token,vaultSnapshot[id],days);break;
                        case "disk":case "file":
                            string path=verb=="disk"?space.Location(id).path:id==targetIdSnapshot?targetSnapshot:throw new IOException();
                            long fSize=File.Exists(path)?new FileInfo(path).Length:0;
                            EmitTransfer(doneCount,idsToUse.Length,0,fSize,Path.GetFileName(path));
                            if(verb=="disk"&&space.Location(id).directory){
                                path=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).TrimEnd('\\');
                                var parent=Path.GetDirectoryName(path);
                                if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(path)||
                                    Enum.GetValues<Environment.SpecialFolder>().Select(f=>Environment.GetFolderPath(f))
                                        .Any(p=>p.Equals(path,StringComparison.OrdinalIgnoreCase)||p.StartsWith(path+"\\",StringComparison.OrdinalIgnoreCase)))throw new IOException();
                                ProtectedPaths.EnsureDirectoryAllowed(path);
                                var rules=new Exclusions(Workflow.Local,home);
                                var entry=boundSnapshot[id];
                                DuplicateQuarantineService.Check(rules,path);
                                store.QuarantineDirectory(entry,f=>DuplicateQuarantineService.Check(rules,f.Path),token,QuarantineKind.DiskAnalyzer);
                                break;
                            }
                            if(!File.Exists(path)||verb=="file"&&ProcessOwner.Owners(path).Length>0)throw new IOException();
                            ProtectedPaths.EnsureFileAllowed(path);
                            DuplicateQuarantineService.Check(new Exclusions(Workflow.Local,home),path);
                            store.QuarantineFile(boundSnapshot[id],null,QuarantineKind.DiskAnalyzer,token,onBytesProgress:(copied,tot)=>EmitTransfer(doneCount,idsToUse.Length,copied,tot,Path.GetFileName(path)));break;
                        default:throw new IOException();
                    }
                    if(verb is "restore" or "folder" or "purge")audit.Record(vaultSnapshot[id].Sum(e=>e.SizeBytes));
                    doneCount++;
                    EmitTransfer(doneCount,idsToUse.Length,0,0,"");
                }
            });
        },token);
        if(verb=="copies")foreach(var id in idsToUse)matches.Remove(id);
        audit.Complete();
        return new {delta=before.HasValue?Free()-before:null};
    }
}
