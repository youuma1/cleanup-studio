using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;

internal sealed partial class Shell {
    internal static object AuditRow(AuditEntry entry)=>new JObj{
        ["id"]=entry.Id,["utc"]=entry.Utc,["kind"]=entry.Kind,["section"]=AuditLogStore.Section(entry.Kind),
        ["count"]=entry.Count,["bytes"]=entry.Bytes,["status"]=entry.Status,["reversible"]=entry.Reversible,
        ["detail"]=entry.Detail,["undoKey"]=AuditLogStore.SafeLink(entry.UndoKey),["undoKeys"]=AuditLogStore.Links(entry)
    };
    readonly AuditLogStore auditLog=new(Workflow.Local);

    // AI Radar state (opaque scanId + single-use planId)
    Guid aiScanId,aiPlanId;
    long aiScanExpiry,aiPlanExpiry;
    Dictionary<Guid,AiRadarItem> aiItems=new();
    AiBlobGraph aiBlobGraph=AiBlobGraph.Empty;
    bool aiAllCopies,aiDirect;
    AiRadarItem[] aiSelected=[];

    // Smart Downloads Sweeper state (opaque scanId + single-use planId)
    Guid sweeperScanId,sweeperPlanId;
    long sweeperScanExpiry,sweeperPlanExpiry;
    Dictionary<Guid,SweeperItem> sweeperItems=new();
    SweeperItem[] sweeperSelected=[];

    // Last validated GitHub release URL (only set on explicit opt-in user click)
    string lastReleaseUrl;

    StorageForecastResult lastForecast;
    AiRadarResult lastAi;
    object FormatAiScan(AiRadarResult scan){
        lastAi=new(){TotalBytes=scan.TotalBytes,DuplicateBytes=scan.DuplicateBytes,Errors=scan.Errors,Skipped=scan.Skipped,
            OllamaAudit=scan.OllamaAudit,ActiveProcesses=scan.ActiveProcesses};
        lastAi.Locations.AddRange(scan.Locations);
        aiBlobGraph=scan.BlobGraph??AiBlobGraph.Empty;
        aiItems.Clear();
        foreach(var item in scan.Items)aiItems[item.Id]=item;
        aiScanId=Guid.NewGuid();
        aiScanExpiry=Environment.TickCount64+900_000;
        aiPlanId=Guid.Empty;
        aiSelected=[];
        // The verification hash stays in Core. Only a scan-local identifier crosses the bridge.
        var groups=scan.Items.Where(x=>x.DuplicateGroup!=null).GroupBy(x=>x.DuplicateGroup)
            .ToDictionary(g=>g.Key,g=>Guid.NewGuid().ToString("N"));
        var excludedQuarantine=scan.Items.Where(x=>!x.Reviewable&&x.DuplicateGroup!=null).Select(x=>x.DuplicateGroup).ToHashSet();
        var excludedDelete=scan.Items.Where(x=>!x.CanDirectDelete&&x.DuplicateGroup!=null).Select(x=>x.DuplicateGroup).ToHashSet();
        return new JObj{
            ["scanId"]=aiScanId,
            ["activeProcesses"]=scan.ActiveProcesses,
            ["totalModels"]=scan.TotalModels,
            ["logicalBytes"]=scan.LogicalBytes,["sharedBytes"]=scan.SharedBytes,
            ["totalBytes"]=scan.TotalBytes,
            ["duplicateBytes"]=scan.DuplicateBytes,
            ["duplicateGroupCount"]=scan.DuplicateGroupCount,
            ["crossEcosystemDuplicateGroups"]=scan.CrossEcosystemDuplicateGroups,
            ["skipped"]=scan.Skipped,
            ["errors"]=scan.Errors,
            ["hardware"]=scan.Hardware==null?null:new JObj{
                ["ramBytes"]=scan.Hardware.TotalRamBytes,
                ["vramBytes"]=scan.Hardware.MaxVramBytes,
                ["gpuCount"]=scan.Hardware.GpuCount,
                ["gpuName"]=prefs.Privacy?"":scan.Hardware.PrimaryGpuName
            },
            ["errorDetails"]=scan.ErrorDetails.Select(e=>new JObj{
                ["platform"]=e.Platform,
                ["path"]=prefs.Privacy?"••••":e.Path,
                ["reason"]=e.Reason
            }).ToArray(),
            ["locations"]=scan.Locations.Select(r=>new JObj{["platform"]=r.Platform,["source"]=r.Source,["path"]=prefs.Privacy?"••••":r.Path,["status"]=r.Status,["index"]=r.Index}).ToArray(),
            ["rows"]=scan.Items.Select((x,index)=>new JObj{
                ["id"]=x.Id,
                ["platform"]=x.Platform,
                ["kind"]=x.Kind,
                ["format"]=x.Format,["componentFolder"]=x.ComponentFolder,
                ["label"]=prefs.Privacy?(x.Kind=="model"?L.T("Model"):L.T("File"))+" "+PrivacyPolicy.Ordinal(index):x.DisplayLabel(false),
                ["transferable"]=!prefs.Privacy&&Transferable(x),
                ["relocatable"]=!prefs.Privacy&&Relocatable(x),
                ["hasMmproj"]=x.HasMmproj,
                ["inventoryOnly"]=x.InventoryOnly,
                ["directOnly"]=x.DirectOnly,
                ["canQuarantine"]=x.Reviewable&&!excludedQuarantine.Contains(x.DuplicateGroup),
                ["canDelete"]=x.CanDirectDelete&&!excludedDelete.Contains(x.DuplicateGroup),
                ["blocked"]=!x.CanDirectDelete||excludedDelete.Contains(x.DuplicateGroup),
                ["blockReason"]=x.BlockReason,
                ["linked"]=x.Linked,
                ["name"]=prefs.Privacy?"••••":x.Name,
                ["path"]=prefs.Privacy?"••••":x.Path,
                ["bytes"]=x.SizeBytes,
                ["uniqueBytes"]=x.UniqueBytes,
                ["exclusiveBytes"]=x.ExclusiveBytes,
                ["otherModelRefs"]=x.OtherModelRefs,
                ["relation"]=x.RelationKind,
                ["cloudOnly"]=x.CloudOnly,["logicalBytes"]=x.LogicalBytes,
                ["lastUsed"]=x.LastUsedUtc,
                ["duplicateGroup"]=x.DuplicateGroup==null?null:groups[x.DuplicateGroup],
                ["crossEcosystem"]=x.CrossEcosystemDuplicate,
                ["sharedBlobs"]=x.SharedBlobCount,
                ["files"]=x.IsDirectory?0:1+(x.Blocks?.Length??0),
                ["isDirectory"]=x.IsDirectory,
                ["busy"]=x.Busy,
                ["partial"]=x.Partial,
                ["gguf"]=x.Gguf==null?null:new JObj{
                    ["arch"]=x.Gguf.Architecture,
                    ["quant"]=x.Gguf.Quant,
                    ["paramsLabel"]=x.Gguf.ParamLabel,
                    ["ctx"]=x.Gguf.ContextLength,
                    ["layers"]=x.Gguf.BlockCount,
                    ["kvPer1k"]=x.Gguf.KvBytesPer1kFp16
                },
                ["modelfile"]=x.Modelfile
            }).ToArray(),
            ["ollamaAudit"]=scan.OllamaAudit==null?null:new JObj{
                ["rootPath"]=prefs.Privacy?"••••":scan.OllamaAudit.RootPath,
                ["validManifests"]=scan.OllamaAudit.ValidManifests,
                ["corruptManifests"]=scan.OllamaAudit.CorruptManifests,
                ["corruptNames"]=prefs.Privacy?Array.Empty<string>():scan.OllamaAudit.CorruptManifestNames,
                ["missingBlobRefs"]=scan.OllamaAudit.MissingBlobRefs,
                ["referencedBlobs"]=scan.OllamaAudit.ReferencedBlobs,
                ["orphanBlobs"]=scan.OllamaAudit.OrphanBlobs,
                ["orphanBytes"]=scan.OllamaAudit.OrphanBytes,
                ["partialBlobs"]=scan.OllamaAudit.PartialBlobs,
                ["partialBytes"]=scan.OllamaAudit.PartialBytes,
                ["totalStoreBytes"]=scan.OllamaAudit.TotalStoreBytes
            },
            ["blobSummary"]=aiBlobGraph.Summarize() is var bs?new JObj{
                ["totalBlobs"]=bs.TotalBlobs,
                ["sharedBlobs"]=bs.SharedBlobs,
                ["uniqueBlobs"]=bs.UniqueBlobs,
                ["sharedPhysicalBytes"]=bs.SharedPhysicalBytes,
                ["logicalSharedBytes"]=bs.LogicalSharedBytes,
                ["dedupSavedBytes"]=bs.DedupSavedBytes
            }:null,
            ["relocations"]=prefs.Privacy?Array.Empty<object>():aiRelocationLog.Load().OrderByDescending(kv=>kv.Value.Utc).Select(kv=>new JObj{
                ["id"]=kv.Key,
                ["name"]=kv.Value.Name,
                ["platform"]=kv.Value.Platform,
                ["sourcePath"]=kv.Value.SourcePath,
                ["targetPath"]=kv.Value.TargetPath,
                ["files"]=kv.Value.FileCount,
                ["bytes"]=kv.Value.TotalBytes,
                ["stage"]=kv.Value.Stage,
                ["utc"]=kv.Value.Utc,
                ["intact"]=(FileGuard.TryReadJunctionTarget(kv.Value.SourcePath,out var resolved)&&
                    string.Equals(FileGuard.StripExtendedPrefix(resolved).TrimEnd('\\'),FileGuard.StripExtendedPrefix(kv.Value.TargetPath).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))||
                    (!string.IsNullOrEmpty(kv.Value.BackupPath)&&Directory.Exists(FileGuard.NativePath(kv.Value.BackupPath)))
            }).ToArray(),
            ["blobGraph"]=aiBlobGraph.SharedOrLinkedNodes().Select((b,idx)=>new JObj{
                ["k"]="b"+idx,
                ["b"]=b.Bytes,
                ["saved"]=b.ModelIds.Length>1?b.Bytes*(b.ModelIds.Length-1):0,
                ["kind"]=b.RelationKind,
                ["ext"]=b.ExternalLinkCount,
                ["m"]=b.ModelIds
            }).ToArray()
        };
    }

    static (string Code,string Path) DescribeAiFailure(Exception error){
        string message=error?.Message??"";
        const string busyPrefix="aiFileBusy:";
        if(message.StartsWith(busyPrefix,StringComparison.Ordinal))return ("fileBusy",message.Substring(busyPrefix.Length).Trim());
        if(error is OperationCanceledException)return ("cancelled",null);
        if(message.Contains("Active AI process blocks",StringComparison.OrdinalIgnoreCase))return ("busy",null);
        if(message.Contains("Protected AI item",StringComparison.OrdinalIgnoreCase)||
           message.Contains("protectedPath",StringComparison.OrdinalIgnoreCase)||
           message.Contains("ComfyUI output",StringComparison.OrdinalIgnoreCase)||
           message.Contains("Virtual disk",StringComparison.OrdinalIgnoreCase)||
           message.Contains("виртуальн",StringComparison.OrdinalIgnoreCase)||
           message.Contains("WSL/Docker",StringComparison.OrdinalIgnoreCase)||
           message.Contains("защищ",StringComparison.OrdinalIgnoreCase))return ("protected",null);
        if(message.Contains("duplicateKeeperRequired",StringComparison.OrdinalIgnoreCase))return ("keeper",null);
        if(message.Contains("changedSinceScan",StringComparison.OrdinalIgnoreCase)||
           message.Contains("incompleteScan",StringComparison.OrdinalIgnoreCase)||
           message.Contains("unverifiedDirectory",StringComparison.OrdinalIgnoreCase)||
           message.Contains("changed",StringComparison.OrdinalIgnoreCase))return ("changed",null);
        string path=null;
        try {
            var match=System.Text.RegularExpressions.Regex.Match(message,@"[A-Za-z]:\\[^\r\n""]+");
            if(match.Success)path=match.Value.TrimEnd('.',' ');
        } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        if(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)return ("fileBusy",path);
        return ("failed",path);
    }

    void ClearAiScan(){
        aiScanId=aiPlanId=Guid.Empty;
        aiSelected=[];
        aiItems.Clear();
        aiBlobGraph=AiBlobGraph.Empty;
        aiAllCopies=false;
        aiDirect=false;
        lastAi=null;
    }

    void ClearSweeperScan(){
        sweeperScanId=sweeperPlanId=Guid.Empty;
        sweeperSelected=[];
        sweeperItems.Clear();
    }

    async Task<object> RunAiScanAsync(Request req,string[] folders,CancellationToken token){
        ClearAiScan();
        bool privacy=prefs.Privacy;
        var meterUi=new Progress<object>(v=>Notify("meter",v,req.Id));
        var batchUi=new Progress<object>(v=>Notify("ai.batch",v,req.Id));
        long walkedFiles=0,walkedBytes=0,lastWalkTick=0,lastBatchTick=0;
        string activePlatform="";
        int foundModels=0,foundTotal=0;
        long foundBytes=0;
        // Only the largest 40 items can survive the UI's running top 40.
        var pendingBatch=new PriorityQueue<object,long>(41);
        object batchGate=new();
        void FlushBatch(bool force){
            object[] send=null;
            int modelsSnapshot=0;
            long bytesSnapshot=0;
            lock(batchGate){
                if(pendingBatch.Count==0)return;
                long now=Environment.TickCount64;
                if(!force&&now-lastBatchTick<120)return;
                lastBatchTick=now;
                send=pendingBatch.UnorderedItems.Select(x=>x.Element).ToArray();
                pendingBatch.Clear();
                modelsSnapshot=foundModels;
                bytesSnapshot=foundBytes;
            }
            if(send!=null)((IProgress<object>)batchUi).Report(new JObj{["items"]=send,["totalModels"]=modelsSnapshot,["totalBytes"]=bytesSnapshot});
        }
        void OnItemFound(AiRadarItem item){
            int ordinal;
            lock(batchGate){
                ordinal=foundTotal++;
                if(item.Kind=="model")foundModels++;
                foundBytes+=item.LogicalBytes;
                pendingBatch.Enqueue(new JObj{
                    ["id"]=item.Id,
                    ["platform"]=item.Platform,
                    ["kind"]=item.Kind,
                    ["format"]=item.Format,
                    ["label"]=privacy?(item.Kind=="model"?L.T("Model"):L.T("File"))+" "+PrivacyPolicy.Ordinal(ordinal):item.DisplayLabel(false),
                    ["bytes"]=item.SizeBytes,
                    ["logicalBytes"]=item.LogicalBytes,
                    ["cloudOnly"]=item.CloudOnly
                },item.LogicalBytes);
                if(pendingBatch.Count>40)pendingBatch.Dequeue();
            }
            FlushBatch(false);
        }
        void OnProgress(AiScanProgress p){
            if(p.Phase=="scan"){
                Volatile.Write(ref activePlatform,p.Item??"");
                ((IProgress<object>)meterUi).Report(new JObj{
                    ["phase"]="scan",
                    ["files"]=Volatile.Read(ref walkedFiles),
                    ["bytes"]=Volatile.Read(ref walkedBytes),
                    ["item"]=privacy?"":p.Item
                });
                return;
            }
            FlushBatch(true);
            if(p.Phase=="hash"&&p.TotalBytes>0){
                int pct=(int)Math.Clamp(p.Bytes*100L/Math.Max(1L,p.TotalBytes),0,100);
                activity?.Report($"{pct}/100");
            }
            ((IProgress<object>)meterUi).Report(new JObj{
                ["phase"]=p.Phase,
                ["files"]=p.Done>0?p.Done:Volatile.Read(ref walkedFiles),
                ["totalFiles"]=p.Total,
                ["bytes"]=p.Phase=="hash"?p.Bytes:Volatile.Read(ref walkedBytes),
                ["totalBytes"]=p.TotalBytes,
                ["item"]=privacy?"":p.Item
            });
        }
        var scan=await Task.Run(()=>{
            var previousMeter=FastScanner.Meter.Value;
            FastScanner.Meter.Value=n=>{
                long f=Interlocked.Increment(ref walkedFiles);
                long b=Interlocked.Add(ref walkedBytes,n);
                long now=Environment.TickCount64;
                if(now-Volatile.Read(ref lastWalkTick)>=120){
                    Volatile.Write(ref lastWalkTick,now);
                    string stage=Volatile.Read(ref activePlatform);
                    ((IProgress<object>)meterUi).Report(new JObj{
                        ["phase"]="scan",
                        ["files"]=f,
                        ["bytes"]=b,
                        ["item"]=privacy?"":stage
                    });
                }
            };
            try{
                var r=AiRadar.ScanDefault(folders,token,OnProgress,OnItemFound);
                FlushBatch(true);
                return r;
            }finally{
                FastScanner.Meter.Value=previousMeter;
            }
        },token);
        token.ThrowIfCancellationRequested();
        return FormatAiScan(scan);
    }

    async Task<object> HandleAiRadar(Request req,CancellationToken token){
        var p=req.Data;
        switch(req.Method){
            case "ai.scan":
                return await RunAiScanAsync(req,prefs.AiFolders??[],token);
            case "ai.folders.add":{
                string folder=PickRoot();
                var list=(prefs.AiFolders??[]).ToList();
                if(GameLibrary.Local(folder)&&folder.Length>3&&FileGuard.SafeDirectory(folder)&&!list.Contains(folder,StringComparer.OrdinalIgnoreCase)){
                    list.Add(folder);
                    var updated=AppSettings.Normalize(prefs);
                    updated.AiFolders=list.ToArray();
                    AppSettings.Save(root,updated);
                    prefs=updated;
                }
                return await RunAiScanAsync(req,prefs.AiFolders??[],token);
            }
            case "ai.folders.remove":{
                int idx=p.GetProperty("index").GetInt32();
                var list=(prefs.AiFolders??[]).ToList();
                if(idx<0||idx>=list.Count)throw new ArgumentOutOfRangeException(nameof(req),"Invalid AI folder index.");
                list.RemoveAt(idx);
                var updated=AppSettings.Normalize(prefs);
                updated.AiFolders=list.ToArray();
                AppSettings.Save(root,updated);
                prefs=updated;
                return await RunAiScanAsync(req,prefs.AiFolders??[],token);
            }
            case "ai.prepare":{
                aiPlanId=Guid.Empty;
                aiSelected=[];
                aiDirect=false;
                if(aiScanId==Guid.Empty||p.GetProperty("scanId").GetGuid()!=aiScanId||Environment.TickCount64>=aiScanExpiry)
                    throw new InvalidOperationException();
                var wanted=p.GetProperty("ids").EnumerateArray().Select(x=>x.GetGuid()).ToArray();
                if(wanted.Length==0||wanted.Any(id=>!aiItems.ContainsKey(id)))throw new InvalidOperationException();
                var chosen=wanted.Select(id=>aiItems[id]).ToArray();
                bool direct=p.TryGetProperty("direct",out var directProp)&&directProp.GetBoolean();
                if(chosen.Any(x=>direct?!x.CanDirectDelete:!x.Reviewable))throw new InvalidOperationException();

                aiAllCopies=p.TryGetProperty("confirmAllCopies",out var confirm)&&confirm.GetBoolean();
                aiDirect=direct;
                AiRadar.ValidateKeeperSelection(chosen,aiItems.Values,aiAllCopies);
                aiSelected=chosen;
                aiPlanId=Guid.NewGuid();
                aiPlanExpiry=Math.Min(aiScanExpiry,Environment.TickCount64+60_000);
                long estReclaim=aiBlobGraph.EstimateReclaimable(chosen.Select(x=>x.Id));
                return new JObj{["planId"]=aiPlanId,["count"]=chosen.Length,["bytes"]=estReclaim,["direct"]=direct};
            }
            case "ai.execute":{
                if(aiPlanId==Guid.Empty||p.GetProperty("planId").GetGuid()!=aiPlanId||Environment.TickCount64>=aiPlanExpiry)
                    throw new InvalidOperationException();
                var chosen=aiSelected;
                bool allCopies=aiAllCopies;
                bool direct=aiDirect;
                aiPlanId=Guid.Empty;
                aiSelected=[];
                aiDirect=false;
                bool reviewed=p.TryGetProperty("confirmed",out var confirmed)&&confirmed.GetBoolean();
                if(direct!=reviewed)throw new InvalidOperationException();
                long estBytes=aiBlobGraph.EstimateReclaimable(chosen.Select(x=>x.Id));
                if(Environment.TickCount64>=aiPlanExpiry)throw new InvalidOperationException();
                var sw=Stopwatch.StartNew();
                var meterUi=new Progress<object>(v=>Notify("meter",v,req.Id));
                void EmitTransfer(int done,int total,long movedBytes,long totalBytes,string name){
                    activity?.Report($"{done}/{Math.Max(1,total)}");
                    ((IProgress<object>)meterUi).Report(new JObj{
                        ["action"]="transfer",
                        ["files"]=done,
                        ["totalFiles"]=total,
                        ["bytes"]=movedBytes,
                        ["totalBytes"]=totalBytes,
                        ["item"]=prefs.Privacy?"":name
                    });
                }
                EmitTransfer(0,chosen.Length,0,estBytes,chosen[0].Name);
                using var audit=auditLog.Begin("ai",token,!direct);
                AiQuarantineOutcome outcome;
                try {
                    outcome=await Task.Run(()=>{
                        AiQuarantineOutcome r=new(0,0,0,0);
                        DuplicateQuarantineService.Locked(()=>{
                            var rules=new Exclusions(Workflow.Local,home);
                            AiRadar.VerifyPlan(chosen,aiItems.Values,token,allCopies,direct);
                            r=direct
                                ?AiRadar.DeleteSelected(chosen,rules,token,onProgress:EmitTransfer,onDeleted:audit.Record)
                                :AiRadar.QuarantineSelected(chosen,rules,audit.Track(QuarantineStore.Default()),token,onProgress:EmitTransfer);
                        });
                        return r;
                    },token);
                } catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException) {
                    audit.Complete(true);
                    var (code,path)=DescribeAiFailure(error);
                    return new JObj{["declined"]=false,["direct"]=direct,["errorCode"]=code,["errorPath"]=prefs.Privacy?null:path};
                }
                aiScanId=Guid.Empty;
                audit.Complete(outcome.Skipped>0);
                return new JObj{
                    ["declined"]=false,
                    ["direct"]=direct,
                    ["bytes"]=outcome.FreedBytes,
                    ["quarantined"]=outcome.QuarantinedCount,
                    ["preservedSharedBlobs"]=outcome.PreservedSharedBlobs,
                    ["skipped"]=outcome.Skipped,
                    ["seconds"]=sw.Elapsed.TotalSeconds
                };
            }
            default:throw new FormatException();
        }
    }

    async Task<object> HandleSweeper(Request req,CancellationToken token){
        var p=req.Data;
        switch(req.Method){
            case "sweeper.plan":return SpacePlan();
            case "sweeper.scan":{
                ClearSweeperScan();
                int minDays=p.GetProperty("minDays").GetInt32();
                int minMb=p.GetProperty("minMb").GetInt32();
                string picked=p.TryGetProperty("pick",out var pick)&&pick.GetBoolean()?PickRoot()??throw new OperationCanceledException():null;
                long minBytes=(long)minMb*1024L*1024L;
                var scan=await Task.Run(()=>{
                    var rules=new Exclusions(Workflow.Local,home);
                    string folder=picked??DiagnosticsService.DownloadsFolder();
                    if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                    if(picked!=null)ValidateFolder(picked);
                    var result=DownloadsSweeper.Scan(folder,minDays,minBytes,rules.Matches,token);
                    if(!prefs.Privacy&&result.Items.Count>0)DownloadsSweeper.MatchInstalled(result.Items,InstalledAppsManager.LoadAll(token));
                    return result;
                },token);
                token.ThrowIfCancellationRequested();
                sweeperItems.Clear();
                foreach(var item in scan.Items)sweeperItems[item.Id]=item;
                sweeperScanId=Guid.NewGuid();
                sweeperScanExpiry=Environment.TickCount64+900_000;
                sweeperPlanId=Guid.Empty;
                sweeperSelected=[];
                return new JObj{
                    ["scanId"]=sweeperScanId,
                    ["folder"]=prefs.Privacy?"••••":scan.Folder,
                    ["inspectedBytes"]=scan.InspectedBytes,["totalBytes"]=scan.TotalBytes,
                    ["skipped"]=scan.Skipped,
                    ["errors"]=scan.Errors,
                    ["rows"]=scan.Items.Select(x=>new JObj{
                        ["id"]=x.Id,
                        ["name"]=prefs.Privacy?"••••"+x.Extension:x.Name,
                        ["ext"]=x.Extension,["match"]=prefs.Privacy?null:x.Match,
                        ["category"]=x.Category,
                        ["bytes"]=x.SizeBytes,
                        ["ageDays"]=x.AgeDays,
                        ["date"]=x.LastWriteUtc
                    }).ToArray()
                };
            }
            case "sweeper.prepare":{
                sweeperPlanId=Guid.Empty;
                sweeperSelected=[];
                if(sweeperScanId==Guid.Empty||p.GetProperty("scanId").GetGuid()!=sweeperScanId||Environment.TickCount64>=sweeperScanExpiry)
                    throw new InvalidOperationException();
                var wanted=p.GetProperty("ids").EnumerateArray().Select(x=>x.GetGuid()).Distinct().ToArray();
                if(wanted.Length==0||wanted.Any(id=>!sweeperItems.ContainsKey(id)))throw new InvalidOperationException();
                sweeperSelected=wanted.Select(id=>sweeperItems[id]).ToArray();
                sweeperPlanId=Guid.NewGuid();
                sweeperPlanExpiry=Math.Min(sweeperScanExpiry,Environment.TickCount64+60_000);
                return new JObj{["planId"]=sweeperPlanId,["count"]=sweeperSelected.Length,["bytes"]=sweeperSelected.Sum(x=>x.SizeBytes)};
            }
            case "sweeper.execute":{
                if(sweeperPlanId==Guid.Empty||p.GetProperty("planId").GetGuid()!=sweeperPlanId||Environment.TickCount64>=sweeperPlanExpiry)
                    throw new InvalidOperationException();
                var chosen=sweeperSelected;
                sweeperPlanId=Guid.Empty;
                sweeperSelected=[];
                long estBytes=chosen.Sum(x=>x.SizeBytes);
                if(!Ask($"{L.T("Move to Quarantine")} · {chosen.Length} · {estBytes:N0} B\n{L.T("Quarantined · space is freed after permanent deletion")}"))
                    return new JObj {["declined"]=true};
                if(Environment.TickCount64>=sweeperPlanExpiry)throw new InvalidOperationException();
                sweeperScanId=Guid.Empty;
                var sw=Stopwatch.StartNew();
                var meterUi=new Progress<object>(v=>Notify("meter",v,req.Id));
                void EmitTransfer(int done,int total,long movedBytes,long totalBytes,string name){
                    activity?.Report($"{done}/{Math.Max(1,total)}");
                    ((IProgress<object>)meterUi).Report(new JObj{
                        ["action"]="transfer",
                        ["files"]=done,
                        ["totalFiles"]=total,
                        ["bytes"]=movedBytes,
                        ["totalBytes"]=totalBytes,
                        ["item"]=prefs.Privacy?"":name
                    });
                }
                EmitTransfer(0,chosen.Length,0,estBytes,chosen[0].Name);
                using var audit=auditLog.Begin("sweeper",token);
                var outcome=await Task.Run(()=>{
                    SweeperOutcome r=new(0,0,0);
                    DuplicateQuarantineService.Locked(()=>{
                        var rules=new Exclusions(Workflow.Local,home);
                        r=DownloadsSweeper.QuarantineSelected(chosen,rules,audit.Track(QuarantineStore.Default()),token,onProgress:EmitTransfer);
                    });
                    return r;
                },token);
                audit.Complete(outcome.Skipped>0);
                return new JObj{
                    ["declined"]=false,
                    ["bytes"]=outcome.FreedBytes,
                    ["quarantined"]=outcome.QuarantinedCount,
                    ["skipped"]=outcome.Skipped,
                    ["seconds"]=sw.Elapsed.TotalSeconds
                };
            }
            default:throw new FormatException();
        }
    }

    // Developer & Shader Storage Inspector state (opaque scanId + single-use planId)
    Guid devInspectScanId,devInspectPlanId;
    long devInspectScanExpiry,devInspectPlanExpiry;
    Dictionary<Guid,DeveloperStorageItem> devInspectItems=new();
    DeveloperStorageItem[] devInspectSelected=[];

    async Task<object> HandleDevInspect(Request req,CancellationToken token){
        var p=req.Data;
        switch(req.Method){
            case "dev.inspect":{
                devInspectScanId=devInspectPlanId=Guid.Empty;
                devInspectSelected=[];
                devInspectItems.Clear();
                var scan=await Task.Run(()=>DeveloperStorageInspector.InspectDefault(token),token);
                token.ThrowIfCancellationRequested();
                foreach(var item in scan.Items)devInspectItems[item.Id]=item;
                devInspectScanId=Guid.NewGuid();
                devInspectScanExpiry=Environment.TickCount64+900_000;
                return new JObj{
                    ["scanId"]=devInspectScanId,
                    ["dockerSummary"]=prefs.Privacy?null:scan.DockerSummary,
                    ["dockerRows"]=prefs.Privacy?Array.Empty<object>():scan.DockerRows.Select(d=>new JObj{
                        ["type"]=d.Type,["total"]=d.Total,["active"]=d.Active,["size"]=d.Size,["reclaimable"]=d.Reclaimable,["reclaimableBytes"]=d.ReclaimableBytes
                    }).ToArray(),
                    ["totalVhdxBytes"]=scan.TotalVhdxBytes,
                    ["totalCacheBytes"]=scan.TotalCacheBytes,
                    ["skipped"]=scan.Skipped,
                    ["errors"]=scan.Errors,
                    ["rows"]=scan.Items.Select(x=>new JObj{
                        ["id"]=x.Id,
                        ["category"]=x.Category,
                        ["platform"]=x.Platform,
                        ["label"]=x.DisplayLabel(prefs.Privacy),
                        ["name"]=x.DisplayLabel(prefs.Privacy),
                        ["allocatedBytes"]=x.AllocatedBytes,
                        ["availability"]=x.Availability,
                        ["path"]=prefs.Privacy?"••••":x.Path,
                        ["bytes"]=x.SizeBytes,
                        ["files"]=x.FileCount,
                        ["readOnly"]=x.ReadOnly,
                        ["canQuarantine"]=DeveloperStorageInspector.IsQuarantineAllowed(x),
                        ["reasonCode"]=x.ReasonCode,
                        ["commands"]=x.MaintenanceCommands,
                        ["samples"]=prefs.Privacy?Array.Empty<string>():x.SampleFiles
                    }).ToArray()
                };
            }
            case "dev.inspect.prepare":{
                devInspectPlanId=Guid.Empty;
                devInspectSelected=[];
                if(devInspectScanId==Guid.Empty||p.GetProperty("scanId").GetGuid()!=devInspectScanId||Environment.TickCount64>=devInspectScanExpiry)
                    throw new InvalidOperationException();
                var wanted=p.GetProperty("ids").EnumerateArray().Select(x=>x.GetGuid()).Distinct().ToArray();
                if(wanted.Length==0||wanted.Any(id=>!devInspectItems.ContainsKey(id)))throw new InvalidOperationException();
                var chosen=wanted.Select(id=>devInspectItems[id]).ToArray();
                if(chosen.Any(x=>!DeveloperStorageInspector.IsQuarantineAllowed(x)))throw new InvalidOperationException("vhdxForbidden");
                devInspectSelected=chosen;
                devInspectPlanId=Guid.NewGuid();
                devInspectPlanExpiry=Math.Min(devInspectScanExpiry,Environment.TickCount64+60_000);
                return new JObj{["planId"]=devInspectPlanId,["count"]=chosen.Length,["bytes"]=chosen.Sum(x=>x.SizeBytes)};
            }
            case "dev.inspect.execute":{
                if(devInspectPlanId==Guid.Empty||p.GetProperty("planId").GetGuid()!=devInspectPlanId||Environment.TickCount64>=devInspectPlanExpiry)
                    throw new InvalidOperationException();
                var chosen=devInspectSelected;
                devInspectPlanId=Guid.Empty;
                devInspectSelected=[];
                if(chosen.Any(x=>!DeveloperStorageInspector.IsQuarantineAllowed(x)))throw new InvalidOperationException("vhdxForbidden");
                if(Environment.TickCount64>=devInspectPlanExpiry)throw new InvalidOperationException();
                devInspectScanId=Guid.Empty;
                var sw=Stopwatch.StartNew();
                using var audit=auditLog.Begin("dev",token);
                var outcome=await Task.Run(()=>{
                    DeveloperStorageOutcome r=new(0,0,0);
                    DuplicateQuarantineService.Locked(()=>{
                        var rules=new Exclusions(Workflow.Local,home);
                        r=DeveloperStorageInspector.QuarantineSelected(chosen,rules,audit.Track(QuarantineStore.Default()),token);
                    });
                    return r;
                },token);
                audit.Complete(outcome.Skipped>0);
                return new JObj{
                    ["declined"]=false,
                    ["bytes"]=outcome.FreedBytes,
                    ["quarantined"]=outcome.QuarantinedCount,
                    ["skipped"]=outcome.Skipped,
                    ["seconds"]=sw.Elapsed.TotalSeconds
                };
            }
            default:throw new FormatException();
        }
    }

    object HandleForecast(){
        var f=lastForecast=StorageForecast.ComputeForSystemDrive(Workflow.Local,prefs.Privacy);
        return new JObj{
            ["status"]=f.Status,
            ["drive"]=f.Drive,
            ["sampleCount"]=f.SampleCount,
            ["history"]=f.History.Select(s=>new JObj{["day"]=s.Date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),["free"]=s.Free}),
            ["spanDays"]=f.SpanDays,
            ["currentFreeBytes"]=f.CurrentFreeBytes,
            ["totalBytes"]=f.TotalBytes,
            ["bytesPerWeek"]=f.BytesPerWeek,
            ["daysUntilFull"]=f.DaysUntilFull,
            ["confidence"]=f.Confidence,["driverName"]=f.DriverName
        };
    }

    internal static object TrustStatusWire(bool aclActive,bool filterInstalled,bool nonAdmin,string mode,
        string version,string repoSlug,bool auto,object update,object[] audit,AuditCapacity auditCapacity)=>new JObj{
        ["runtime"]=new JObj{
            ["fileGuardAcl"]=aclActive,
            ["resourceFilterInstalled"]=filterInstalled,
            ["nonAdmin"]=nonAdmin,
            ["mode"]=mode
        },
        ["version"]=version,
        ["repoSlug"]=repoSlug,["auto"]=auto,["update"]=update,
        ["audit"]=audit,
        ["auditCapacity"]=auditCapacity
    };

    async Task<object> HandleTrustAndUpdates(Request req,CancellationToken token){
        var p=req.Data;
        switch(req.Method){
            case "trust.status":{
                bool aclActive=false;
                try{FileGuard.ValidateSettingsDirectory(Storage);aclActive=true;}catch{aclActive=false;}
                var (entries,capacity)=await Task.Run(()=>(auditLog.Load(prefs.Privacy),auditLog.Capacity()),token);
                return TrustStatusWire(aclActive,resourceFilterInstalled,!SystemStorageAnalyzer.IsElevated(),
                    AppSettings.IsPortable?"Portable":"Standard",Program.BuildVersion,ReleaseChecker.RepoSlug,
                    prefs.CheckUpdatesOnStartup,updateInfo,entries.Select(AuditRow).ToArray(),capacity);
            }
            case "trust.export":{
                bool timeline=p.TryGetProperty("format",out var format);
                bool json=!timeline&&p.GetProperty("json").GetBoolean();
                bool privacy=timeline||prefs.Privacy||p.GetProperty("privacy").GetBoolean();
                string ext=timeline?format.GetString():json?"json":"txt";
                using var dialog=new SaveFileDialog{
                    FileName=$"CleanupStudio-Audit-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}",
                    Filter=ext.ToUpperInvariant()+"|*."+ext,
                    DefaultExt=ext,
                    DereferenceLinks=false
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
                string destination=dialog.FileName;
                await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    if(timeline)FileGuard.WriteNewText(destination,"."+ext,AuditLogStore.TimelineExport(auditLog.Load(true),
                        p.GetProperty("section").GetString(),p.GetProperty("status").GetString(),p.GetProperty("days").GetInt32(),ext,DateTime.UtcNow));
                    else auditLog.SaveExport(destination,privacy,json);
                },token);
                return true;
            }
            case "trust.diagnostics":{
                Dictionary<string,string> errors;
                lock(lastSourceErrors)errors=new(lastSourceErrors,StringComparer.OrdinalIgnoreCase);
                string text=await Task.Run(()=>{
                    var diag=SupportDiagnostics.Collect(Program.BuildVersion,Cli.DetectDistribution(),AppSettings.IsPortable,errors);
                    return SupportDiagnostics.FormatText(diag);
                },token);
                token.ThrowIfCancellationRequested();
                if(p.TryGetProperty("preview",out _))return text;
                if(!p.GetProperty("save").GetBoolean()){
                    CopyTextToClipboard(text);
                    return true;
                }
                using var dialog=new SaveFileDialog{
                    FileName=$"CleanupStudio-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                    Filter="TXT|*.txt",
                    DefaultExt="txt",
                    DereferenceLinks=false
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
                string destination=dialog.FileName;
                await Task.Run(()=>FileGuard.WriteNewText(destination,".txt",text),token);
                return true;
            }
            case "trust.bundle":{
                if(p.TryGetProperty("preview",out _))
                    return new JObj{["files"]=SupportBundle.EntryNames};
                if(!p.GetProperty("save").GetBoolean())throw new FormatException();
                using var dialog=new SaveFileDialog{
                    FileName=$"CleanupStudio-SupportBundle-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                    Filter="ZIP|*.zip",
                    DefaultExt="zip",
                    DereferenceLinks=false
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
                string destination=dialog.FileName;
                await Task.Run(()=>{
                    Dictionary<string,string> errors;
                    lock(lastSourceErrors)errors=new Dictionary<string,string>(lastSourceErrors,StringComparer.OrdinalIgnoreCase);
                    var diag=SupportDiagnostics.Collect(Program.BuildVersion,Cli.DetectDistribution(),AppSettings.IsPortable,errors);
                    var health=SystemHealth.Inspect(token,includeDiskMeasure:false);
                    var audit=auditLog.Load(privacy:false);
                    int rulesCount=filters.Load().Count;
                    var bundleInput=new SupportBundle.Inputs(Program.BuildVersion,Cli.DetectDistribution(),AppSettings.IsPortable,
                        prefs,diag,health,audit,rulesCount,0,Events:p.TryGetProperty("events",out var opt)&&opt.GetBoolean()?PlatformHealth.Read(token,eventsOnly:true).events:null);
                    SupportBundle.WriteZip(destination,bundleInput);
                },token);
                return true;
            }
            case "updates.check":return await CheckRelease(token);
            case "updates.auto":{
                var next=AppSettings.Normalize(prefs);
                next.CheckUpdatesOnStartup=!prefs.CheckUpdatesOnStartup;
                AppSettings.Save(root,next);
                prefs=next;
                return next.CheckUpdatesOnStartup;
            }
            case "updates.copy":{
                string command=UpdatePackage.Manager(Environment.ProcessPath);
                if(command=="")throw new InvalidOperationException();
                CopyTextToClipboard(command);
                return true;
            }
            case "updates.install":
                await InstallUpdate(req.Id,token);
                return true;
            case "updates.open":{
                if(lastReleaseUrl!=null&&!ReleaseChecker.IsSafeReleaseUrl(lastReleaseUrl))
                    throw new InvalidOperationException();
                Process.Start(new ProcessStartInfo(lastReleaseUrl??ReleaseChecker.LatestPage){UseShellExecute=true})?.Dispose();
                return true;
            }
            default:throw new FormatException();
        }
    }
}
