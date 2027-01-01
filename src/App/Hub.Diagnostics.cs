using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;

internal sealed partial class Shell {
    const string AssociationCommandSuffix=@"\shell\open\command";
    readonly Dictionary<Guid,DeadAssociationEntry> associationCandidates=new();

    internal static object AssociationRow(Guid id,DeadAssociationEntry d,bool eligible)=>new JObj{
        ["id"]=id,["kind"]=d.Kind,["name"]=SupportDiagnostics.DisplayLine(d.Name),
        ["subKey"]=eligible?d.SubKey+AssociationCommandSuffix:SupportBundle.ScrubSecrets(d.SubKey),
        ["targetPath"]=SupportBundle.ScrubSecrets(d.TargetPath),["eligible"]=eligible,
        ["command"]=eligible?d.Command:""
    };

    static (bool Exists,string Command,bool IsUrl) ReadAssociationCommand(string subKey){
        using var key=Registry.CurrentUser.OpenSubKey(subKey+AssociationCommandSuffix,false);
        return ReadAssociationCommand(key);
    }

    static (bool Exists,string Command,bool IsUrl) ReadAssociationCommand(RegistryKey key){
        if(key==null||key.ValueCount!=1||key.SubKeyCount!=0||
            key.GetValue(null,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command||
            key.GetValueKind("")!=RegistryValueKind.String)return default;
        return (true,command,false);
    }

    static bool AssociationTargetMissing(string exe){
        try{
            var drive=new DriveInfo(Path.GetPathRoot(exe));
            if(!drive.IsReady||drive.DriveType!=DriveType.Fixed)return false;
            string path=exe;
            while(path!=null){
                try{
                    var attrs=File.GetAttributes(FileGuard.NativePath(path));
                    return path!=exe&&(attrs&FileAttributes.Directory)!=0&&FileGuard.SafeDirectory(path);
                }catch(FileNotFoundException){}
                catch(DirectoryNotFoundException){}
                path=Path.GetDirectoryName(path);
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){}
        return false;
    }

    async Task<object> ScanAssociationActions(CancellationToken token){
        associationCandidates.Clear();
        if(prefs.Privacy)return Array.Empty<object>();
        var candidates=await Task.Run(()=>LeftoverScanner.ScanDeadAssociations(targetExistsOverride:p=>!AssociationTargetMissing(p)).Select(d=>{
            token.ThrowIfCancellationRequested();
            bool eligible=LeftoverScanner.IsAssociationCommandKey(d.SubKey)&&
                LeftoverScanner.IsSafeAssociationCommand(d.Command,out var exe)&&!HasProtectedPublisherOrSegment(d.SubKey)&&
                !HasProtectedPublisherOrSegment(exe)&&AssociationTargetMissing(exe)&&
                !SupportBundle.ContainsSecret(d.Command)&&ReadAssociationCommand(d.SubKey).Command==d.Command;
            return (Entry:d,Eligible:eligible);
        }).ToArray(),token);
        return candidates.Select(row=>{
            var (d,eligible)=row;
            var id=Guid.NewGuid();
            if(eligible)associationCandidates[id]=d;
            return AssociationRow(id,d,eligible);
        }).ToArray();
    }

    async Task<object> RemoveAssociationActions(Guid[] ids,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var pending=ids.Select(id=>associationCandidates.GetValueOrDefault(id)??throw new InvalidOperationException()).ToArray();
        if(!Ask(L.T("Back up and remove only this registry value?")+"\n"+string.Join("\n\n",pending.Select(d=>
            "HKCU\\"+d.SubKey+AssociationCommandSuffix+"\n"+d.Command+" → ∅"))))throw new OperationCanceledException();
        foreach(var id in ids)associationCandidates.Remove(id);
        return await Task.Run(()=>{
            int removed=0;
            foreach(var d in pending){
                if(token.IsCancellationRequested)break;
                string path=d.SubKey+AssociationCommandSuffix;
                using var key=Registry.CurrentUser.OpenSubKey(path,true);
                var result=LeftoverScanner.RemoveDeadAssociationWithBackup(d,AppSettings.AppDataDirectory(Workflow.Local),
                    _=>ReadAssociationCommand(key),_=>{
                        if(ReadAssociationCommand(key).Command!=d.Command||!AssociationTargetMissing(d.TargetPath))throw new IOException();
                        key.DeleteValue("",true);
                    },(file,sha)=>{
                        string id=Path.GetFileNameWithoutExtension(file)["restore-".Length..];
                        var backup=new RegBackup(DateTime.UtcNow,sha);
                        if(ReadReg(id,backup)!=new Remnant(path,d.Command,"","association"))throw new FormatException();
                        var log=regHistory.Load();
                        log.Add(id,backup);
                        regHistory.Save(log);
                    },AssociationTargetMissing);
                if(result.Removed)removed++;
            }
            return new JObj{["removed"]=removed,["skipped"]=pending.Length-removed};
        });
    }

    async Task<(bool Handled,object Result)> TryHandleHubDiagnostics(Request req,JsonElement p,CancellationToken token){
        switch(req.Method){
            case "hub.shellNew.disable":{
                if(prefs.Privacy)throw new InvalidOperationException();
                string ext=p.GetProperty("extension").GetString();
                if(!LeftoverScanner.ShellNewValueAllowed(ext,false,1,0,true))throw new InvalidOperationException();
                string key=LeftoverScanner.ShellNewPrefix+ext+LeftoverScanner.ShellNewSuffix;
                using var preview=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key);
                if(LeftoverScanner.ReadShellValue(preview,ext) is not {} snapshot)return (true,false);
                if(!Ask($"{L.T("Disable")} · {".reg"}\nHKCU\\{key} · {snapshot.Kind} · {L.T("High confidence")}\n{snapshot.Value}"))throw new OperationCanceledException();
                return (true,await Task.Run(()=>BackupAndRemoveHkcuRemnant(new Remnant(key,snapshot.Value,snapshot.Kind,"shellnew"),token),token));
            }
            case "hub.due":
                return (true,await Task.Run(()=>updateIgnores.Load().Count(r=>UpdateIgnoreStore.ReviewDue(r.ReviewOn,DateOnly.FromDateTime(DateTime.UtcNow))),token));
            case "hub.sendTo":
                return (true,prefs.Privacy?Array.Empty<LeftoverScanner.SendToRow>():await Task.Run(()=>LeftoverScanner.InspectSendTo(
                    Environment.GetFolderPath(Environment.SpecialFolder.SendTo),token),token));
            case "hub.shellNew":
                return (true,prefs.Privacy?Array.Empty<ShellNewRow>():await Task.Run(()=>LeftoverScanner.InspectShellNew(token),token));
            case "trust.auditScript":{
                using var dialog=new SaveFileDialog{FileName="CleanupStudio-Audit.ps1",Filter="PowerShell|*.ps1",DereferenceLinks=false};
                if(dialog.ShowDialog(this)!=DialogResult.OK)return (true,false);
                token.ThrowIfCancellationRequested();
                FileGuard.WriteNewText(dialog.FileName,".ps1",MaintenanceAudit.Script);
                return (true,true);
            }
            case "trust.auditPrune":{
                int days=p.GetProperty("days").GetInt32();
                var now=DateTime.UtcNow;
                var ids=await Task.Run(()=>auditLog.Load().Where(x=>AuditLogStore.CanPrune(x,now.AddDays(-days))).Select(x=>x.Id).ToHashSet(StringComparer.Ordinal),token);
                if(ids.Count==0)return (true,0);
                if(!Ask(L.T("Remove")+" · "+ids.Count+" · "+L.T("Local Audit Log")))throw new OperationCanceledException();
                return (true,await Task.Run(()=>{token.ThrowIfCancellationRequested();return auditLog.Prune(days,ids,now);},token));
            }
            case "trust.references":{
                string data=AppSettings.AppDataDirectory(Workflow.Local);
                return (true,await Task.Run(()=>StoredReferences.Inspect(data,"github").Concat(StoredReferences.Inspect(data,"venv")).ToArray(),token));
            }
            case "trust.referenceRemove":{
                string data=AppSettings.AppDataDirectory(Workflow.Local);
                string kind=p.GetProperty("kind").GetString();
                int index=p.GetProperty("index").GetInt32();
                string digest=p.GetProperty("token").GetString();
                var row=await Task.Run(()=>StoredReferences.Inspect(data,kind).SingleOrDefault(x=>x.index==index&&x.token==digest&&x.removable),token);
                if(row==null)return (true,false);
                if(!Ask(L.T("Remove")+" · "+kind+" #"+(index+1)))throw new OperationCanceledException();
                return (true,await Task.Run(()=>{token.ThrowIfCancellationRequested();return StoredReferences.Remove(data,row);},token));
            }
            case "trust.selfCheck":{
                string data=AppSettings.AppDataDirectory(Workflow.Local);
                string settings=AppSettings.SettingsJsonFile(root);
                return (true,await Task.Run(()=>SelfDiagnostics.Inspect(data,DateTime.UtcNow,token,
                    File.Exists(settings)?settings:null,root),token));
            }
            case "trust.resetCaches":{
                string data=AppSettings.AppDataDirectory(Workflow.Local);
                var preview=await Task.Run(()=>SelfDiagnostics.PreviewReset(data,DateTime.UtcNow),token);
                if(preview.Length==0)return (true,0);
                if(!Ask(L.T("Reset stale caches?")+"\n"+preview.Length+" · "+Engine.Size(preview.Sum(e=>e.Length))))
                    throw new OperationCanceledException();
                return (true,await Task.Run(()=>SelfDiagnostics.Reset(data,preview,token),token));
            }
            case "hub.platform":
                return (true,await Task.Run(()=>PlatformHealth.Read(token),token));
            case "hub.deadAssociations":
                return (true,await ScanAssociationActions(token));
            case "hub.deadAssociations.remove":
                return (true,await RemoveAssociationActions(p.GetProperty("ids").EnumerateArray().Select(i=>i.GetGuid()).ToArray(),token));
            case "hub.packageConfig":
                return (true,await Task.Run(()=>PackageConfigAudit.InspectLocal(prefs.Privacy,token),token));
            case "hub.savings":
                return (true,await Task.Run(()=>AuditLogStore.SummarizeSavings(new AuditLogStore(Workflow.Local).Load(false)),token));
            case "hub.networkDiag":
                return (true,await Task.Run(()=>NetworkDiagnostics.Inspect(),token));
            case "hub.pathAudit":
                return (true,await Task.Run(()=>PathAndVenvInspector.AnalyzePath(privacy:prefs.Privacy),token));
            case "hub.healthSnapshots":
                return (true,await Task.Run(()=>HealthSnapshotDiff.Load(root),token));
            case "hub.healthSnapshotSave":{
                string label=p.TryGetProperty("label",out var lv)&&lv.ValueKind==JsonValueKind.String?lv.GetString():"";
                var saved=await Task.Run(()=>{
                    var h=SystemHealth.Inspect(token,includeDiskMeasure:false);
                    long freeBytes=CleanupCore.TryReadSystemFreeSpace(out var fb)?fb:0;
                    long totalBytes=0;
                    try{var di=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)??@"C:\");if(di.IsReady)totalBytes=di.TotalSize;}catch{}
                    var snap=new HealthSnapshotDiff.HealthSnapshot(
                        HealthSnapshotDiff.CurrentSchemaVersion,"","",label,freeBytes,totalBytes,
                        h.Reboot.AnyPending,h.Defender.Status,h.SecureBoot,h.PowerPlan,"Unavailable","Unavailable",
                        h.PowerBattery?.FastStartup,h.PowerBattery?.WearPercent,h.PowerBattery?.HiberfilBytes,h.PowerBattery?.PagefileBytes,
                        0,new Dictionary<string,string>(),null,null,null,0,0,0,new Dictionary<string,string>());
                    return HealthSnapshotDiff.Save(root,snap);
                },token);
                return (true,saved);
            }
            case "hub.healthSnapshotDiff":{
                string aId=p.GetProperty("a").GetString(),bId=p.GetProperty("b").GetString();
                var diff=await Task.Run(()=>{
                    var snaps=HealthSnapshotDiff.Load(root);
                    var before=snaps.FirstOrDefault(s=>string.Equals(s.Id,aId,StringComparison.OrdinalIgnoreCase))
                        ??throw new InvalidOperationException("Snapshot not found.");
                    var after=snaps.FirstOrDefault(s=>string.Equals(s.Id,bId,StringComparison.OrdinalIgnoreCase))
                        ??throw new InvalidOperationException("Snapshot not found.");
                    return HealthSnapshotDiff.Compare(before,after);
                },token);
                return (true,diff);
            }
            case "trust.bundleDiff":{
                string fileA,fileB;
                using(var openA=new OpenFileDialog{Title=L.T("Compare support bundles")+" (A)",Filter="ZIP|*.zip",DereferenceLinks=false}){
                    if(openA.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                    fileA=openA.FileName;
                }
                using(var openB=new OpenFileDialog{Title=L.T("Compare support bundles")+" (B)",Filter="ZIP|*.zip",DereferenceLinks=false}){
                    if(openB.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
                    fileB=openB.FileName;
                }
                return (true,await Task.Run(()=>SupportBundleDiff.Compare(fileA,fileB),token));
            }
            default:
                return (false,null);
        }
    }
}
