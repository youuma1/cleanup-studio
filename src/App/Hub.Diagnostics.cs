using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;

internal sealed partial class Shell {
    async Task<(bool Handled,object Result)> TryHandleHubDiagnostics(Rpc.Request req,JsonElement p,CancellationToken token){
        switch(req.Method){
            case "hub.platform":
                return (true,await Task.Run(()=>PlatformHealth.Read(token),token));
            case "hub.deadAssociations":
                return (true,await Task.Run(()=>LeftoverScanner.ScanDeadAssociations().Select(d=>new JObj{
                    ["kind"]=d.Kind,["name"]=d.Name,["subKey"]=d.SubKey,
                    ["targetPath"]=prefs.Privacy?SupportBundle.ScrubSecrets(d.TargetPath):SupportDiagnostics.DisplayLine(d.TargetPath)
                }).ToArray(),token));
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
