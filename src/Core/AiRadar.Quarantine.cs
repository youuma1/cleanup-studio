using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanupStudio;

internal static partial class AiRadar {
    internal static AiQuarantineOutcome QuarantineSelected(
        AiRadarItem[] selected,
        Exclusions rules,
        QuarantineStore store,
        CancellationToken token,
        Func<string[]> activeProcessProvider=null,
        Action<int,int,long,long,string> onProgress=null,
        TimeSpan? partialMinAge=null){
        if(selected==null||selected.Length==0)return new(0,0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        var active=(activeProcessProvider??DetectActiveProcesses)();
        var effectivePartialMinAge=partialMinAge??TimeSpan.FromMinutes(DefaultPartialDownloadMinAgeMinutes);
        foreach(var item in selected){
            if(item==null||!item.Reviewable)
                throw new IOException("Protected AI item cannot be quarantined.");
            if(IsPlatformBusy(item.Platform,active))
                throw new IOException($"Active AI process blocks quarantine for {item.Platform}.");
            ProtectedPaths.EnsureEntryAllowed(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)),item.IsDirectory);
        }

        long freed=0;
        long totalPlanned=selected.Sum(x=>x.UniqueBytes);
        int doneItems=0;
        int quarantined=0;
        int preservedShared=0;
        int skipped=0;
        long lastReportTick=0;
        void Report(string label,long currentBytes,bool force=false){
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(!force&&now-lastReportTick<120)return;
            lastReportTick=now;
            onProgress(doneItems,selected.Length,Math.Clamp(currentBytes,0,Math.Max(0,totalPlanned)),totalPlanned,label);
        }

        // Pre-compute live protected blobs per Ollama root across ALL manifests NOT being removed
        using var batch=store.BeginBatch();
        static string Normal(string path)=>FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));
        HashSet<string> References(string root){
            var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string manifests=Path.Combine(root,"manifests"),blocks=Path.Combine(root,"blobs");
            if(!FileGuard.SafeDirectory(manifests)||!FileGuard.SafeDirectory(blocks))throw new IOException("incompleteScan");
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(manifests,totals,token,false,false,DateTime.MinValue,false)){
                if(entry.Directory)continue;
                if(!TryParseOllamaManifest(entry.Path,blocks,out var refs))throw new IOException("incompleteScan");
                foreach(var path in refs)keep.Add(Normal(path));
            }
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0)
                throw new IOException("incompleteScan");
            return keep;
        }

        var ollama=selected.Where(x=>x.Platform=="Ollama"&&x.Kind=="model").ToArray();
        var final=ollama.Where(x=>!rules.Matches(Normal(x.Path))).ToArray();
        skipped+=ollama.Length-final.Length;
        doneItems+=ollama.Length-final.Length;
        var roots=final.GroupBy(x=>x.OllamaRoot,StringComparer.OrdinalIgnoreCase).ToArray();
        foreach(var root in roots)References(root.Key);
        var group=Guid.NewGuid().ToString("N");
        foreach(var item in final){
            Report(item.Name,freed,force:true);
            var rec=store.QuarantineFile(item.Expected,null,QuarantineKind.AiModel,token,groupId:group,isManifest:true,allowReadOnly:true,allowHardLinks:true);
            freed+=rec.SizeBytes;
            quarantined++;
            doneItems++;
        }
        foreach(var root in roots){
            var liveRefs=References(root.Key);
            foreach(var block in root.SelectMany(x=>x.Blocks).DistinctBy(x=>Normal(x.Path),StringComparer.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                if(rules.Matches(Normal(block.Path))){skipped++;continue;}
                if(liveRefs.Contains(Normal(block.Path))){preservedShared++;continue;}
                long before=freed;
                var rec=store.QuarantineFile(block,null,QuarantineKind.AiModel,token,
                    onBytesProgress:(copied,_)=>Report("Ollama",before+copied),groupId:group,verifyReferences:()=>{
                        if(References(root.Key).Contains(Normal(block.Path)))throw new IOException("changedSinceScan");
                    },allowReadOnly:true,allowHardLinks:true);
                freed+=rec.SizeBytes;
                quarantined++;
            }
            Report("Ollama",freed,force:true);
        }
        foreach(var item in selected.Where(x=>!(x.Platform=="Ollama"&&x.Kind=="model"))){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            string targetPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)).TrimEnd('\\');
            if(item.Platform=="Ollama"&&item.Kind=="incomplete"&&!string.IsNullOrWhiteSpace(item.OllamaRoot)&&
               References(item.OllamaRoot).Contains(targetPath)){
                preservedShared++;doneItems++;Report(item.Name,freed,force:true);continue;
            }
            if(IsProtectedComfyOutput(targetPath,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
            if(rules.Matches(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            if(item.IsDirectory){
                if(!FileGuard.SafeDirectory(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Platform=="HuggingFace" && item.Kind=="cache"){
                    var liveTotals=new ScanTotals();
                    var liveNow=DateTime.UtcNow;
                    foreach(var liveEntry in FastScanner.Walk(targetPath,liveTotals,token,false,false,DateTime.MinValue,false)){
                        if(!liveEntry.Directory && liveEntry.Written!=DateTime.MinValue && (liveNow-liveEntry.Written)<effectivePartialMinAge)
                            throw new IOException("Active HuggingFace Xet cache cannot be quarantined yet.");
                    }
                }
                string parent=Path.GetDirectoryName(targetPath);
                if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var parentTotals=new ScanTotals();
                var entry=FastScanner.Walk(parent,parentTotals,token,true,false,DateTime.MaxValue,true)
                    .FirstOrDefault(f=>f.Directory&&string.Equals(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(f.Path)).TrimEnd('\\'),targetPath,StringComparison.OrdinalIgnoreCase));
                if(entry==null){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                var rec=store.QuarantineDirectory(item.Expected,f=>{
                    if(IsProtectedComfyOutput(f.Path,item.ProtectedComfyOutputs))throw new IOException("ComfyUI output is protected user data.");
                    if(item.Format=="hf-model"&&f.Path.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))throw new IOException("changedSinceScan");
                    if(rules.Matches(f.Path))throw new IOException("Excluded file inside target.");
                },token,QuarantineKind.AiModel,allowReadOnly:true,allowHardLinks:true);
                freed+=rec.SizeBytes;
                quarantined++;
            }else if(item.Blocks is {Length:>0}){
                var members=new List<ScanEntry>(1+item.Blocks.Length){item.Expected};
                members.AddRange(item.Blocks);
                bool valid=true;
                foreach(var member in members){
                    string mp=Normal(member.Path);
                    if(IsProtectedComfyOutput(mp,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
                    if(rules.Matches(mp)||!File.Exists(FileGuard.NativePath(mp))){valid=false;break;}
                }
                if(!valid){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                string bundleGroup=Guid.NewGuid().ToString("N");
                foreach(var member in members){
                    token.ThrowIfCancellationRequested();
                    long baseBytes=freed;
                    var rec=store.QuarantineFile(member,null,QuarantineKind.AiModel,token,
                        onBytesProgress:(copied,_)=>Report(item.Name,baseBytes+copied),groupId:bundleGroup,allowReadOnly:true,allowHardLinks:true);
                    freed+=rec.SizeBytes;
                    quarantined++;
                }
            }else{
                string nativeTarget=FileGuard.NativePath(targetPath);
                if(!File.Exists(nativeTarget)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Kind=="incomplete"){
                    var liveWritten=File.GetLastWriteTimeUtc(nativeTarget);
                    if(liveWritten!=DateTime.MinValue && (DateTime.UtcNow-liveWritten)<effectivePartialMinAge)
                        throw new IOException("Fresh partial download cannot be quarantined yet.");
                }
                long baseBytes=freed;
                var rec=store.QuarantineFile(item.Expected,null,QuarantineKind.AiModel,token,onBytesProgress:(copied,_)=>Report(item.Name,baseBytes+copied),allowReadOnly:true,allowHardLinks:true);
                freed+=rec.SizeBytes;
                quarantined++;
            }
            doneItems++;
            Report(item.Name,freed,force:true);
        }

        return new(freed,quarantined,preservedShared,skipped);
    }

    static long DeleteFileSafeWithExpected(ScanEntry expected,CancellationToken token){
        token.ThrowIfCancellationRequested();
        string path=FileGuard.NormalizePath(expected.Path);
        ProtectedPaths.EnsureFileAllowed(path);
        long len=expected.Length;
        using var open=FileGuard.OpenForQuarantine(path,expected,true,allowHardLinks:true);
        if(open.Length>0)len=open.Length;
        FileGuard.ClearReadOnlyOnHandle(open.Handle,open.Attributes,path);
        FileGuard.DeleteOpenHandle(open.Handle);
        return len;
    }

    internal static AiQuarantineOutcome DeleteSelected(
        AiRadarItem[] selected,
        Exclusions rules,
        CancellationToken token,
        Func<string[]> activeProcessProvider=null,
        Action<int,int,long,long,string> onProgress=null,
        TimeSpan? partialMinAge=null,
        Action<long> onDeleted=null){
        if(selected==null||selected.Length==0)return new(0,0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        var active=(activeProcessProvider??DetectActiveProcesses)();
        var effectivePartialMinAge=partialMinAge??TimeSpan.FromMinutes(DefaultPartialDownloadMinAgeMinutes);
        foreach(var item in selected){
            if(item==null||!item.CanDirectDelete)
                throw new IOException("Protected AI item cannot be deleted.");
            if(IsPlatformBusy(item.Platform,active))
                throw new IOException($"Active AI process blocks deletion for {item.Platform}.");
            ProtectedPaths.EnsureEntryAllowed(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)),item.IsDirectory);
        }

        static string Normal(string path)=>FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));
        HashSet<string> References(string root,HashSet<string> excludeManifests=null){
            var keep=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string manifests=Path.Combine(root,"manifests"),blocks=Path.Combine(root,"blobs");
            if(!FileGuard.SafeDirectory(manifests)||!FileGuard.SafeDirectory(blocks))throw new IOException("incompleteScan");
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(manifests,totals,token,false,false,DateTime.MinValue,false)){
                if(entry.Directory)continue;
                if(excludeManifests!=null&&excludeManifests.Contains(Normal(entry.Path)))continue;
                if(!TryParseOllamaManifest(entry.Path,blocks,out var refs))throw new IOException("incompleteScan");
                foreach(var path in refs)keep.Add(Normal(path));
            }
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0)
                throw new IOException("incompleteScan");
            return keep;
        }

        var ollama=selected.Where(x=>x.Platform=="Ollama"&&x.Kind=="model").ToArray();
        var final=ollama.Where(x=>!rules.Matches(Normal(x.Path))).ToArray();
        var roots=final.GroupBy(x=>x.OllamaRoot,StringComparer.OrdinalIgnoreCase).ToArray();
        var sharedBeforeDelete=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selectedManifests=final.Select(x=>Normal(x.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var root in roots)
            foreach(var keepBlob in References(root.Key,selectedManifests))
                sharedBeforeDelete.Add(keepBlob);

        // Probe every member before starting an irreversible bundle. Each actual
        // removal repeats the identity, timestamps, link and stream checks.
        var checkedPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in selected){
            if(item.IsDirectory||rules.Matches(Normal(item.Path)))continue;
            bool isOllamaModel=item.Platform=="Ollama"&&item.Kind=="model";
            foreach(var member in item.Blocks.Prepend(item.Expected)){
                token.ThrowIfCancellationRequested();
                if(member==null||!member.HasIdentity)throw new IOException("changedSinceScan");
                string path=Normal(member.Path);
                if(isOllamaModel&&!ReferenceEquals(member,item.Expected)&&sharedBeforeDelete.Contains(path))continue;
                if(rules.Matches(path)||!checkedPaths.Add(path))continue;
                if(IsProtectedComfyOutput(path,item.ProtectedComfyOutputs)||ProtectedPaths.IsVirtualDiskPath(path))
                    throw new IOException("protectedPath");
                try {
                    using var probe=FileGuard.OpenForQuarantine(path,member,true,allowHardLinks:true);
                } catch(Win32Exception error) when(error.NativeErrorCode is 32 or 33){
                    throw new IOException("aiFileBusy:"+path,error);
                }
            }
        }

        long freed=0;
        void Delete(ScanEntry entry){
            long bytes;
            try {
                bytes=DeleteFileSafeWithExpected(entry,token);
            } catch(Win32Exception error) when(error.NativeErrorCode is 32 or 33){
                throw new IOException("aiFileBusy:"+Normal(entry.Path),error);
            }
            freed+=bytes;
            onDeleted?.Invoke(bytes);
        }
        long totalPlanned=selected.Sum(x=>x.UniqueBytes);
        int doneItems=0;
        int deleted=0;
        int preservedShared=0;
        int skipped=0;
        long lastReportTick=0;
        void Report(string label,long currentBytes,bool force=false){
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(!force&&now-lastReportTick<120)return;
            lastReportTick=now;
            onProgress(doneItems,selected.Length,Math.Clamp(currentBytes,0,Math.Max(0,totalPlanned)),totalPlanned,label);
        }

        skipped+=ollama.Length-final.Length;
        doneItems+=ollama.Length-final.Length;
        foreach(var item in final){
            Report(item.Name,freed,force:true);
            Delete(item.Expected);
            deleted++;
            doneItems++;
        }
        foreach(var root in roots){
            var liveRefs=References(root.Key);
            foreach(var block in root.SelectMany(x=>x.Blocks).DistinctBy(x=>Normal(x.Path),StringComparer.OrdinalIgnoreCase)){
                token.ThrowIfCancellationRequested();
                string bp=Normal(block.Path);
                if(rules.Matches(bp)){skipped++;continue;}
                if(liveRefs.Contains(bp)||References(root.Key).Contains(bp)){preservedShared++;continue;}
                Delete(block);
                deleted++;
            }
            Report("Ollama",freed,force:true);
        }
        foreach(var item in selected.Where(x=>!(x.Platform=="Ollama"&&x.Kind=="model"))){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            string targetPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)).TrimEnd('\\');
            if(item.Platform=="Ollama"&&item.Kind=="incomplete"&&!string.IsNullOrWhiteSpace(item.OllamaRoot)&&
               References(item.OllamaRoot).Contains(targetPath)){
                preservedShared++;doneItems++;Report(item.Name,freed,force:true);continue;
            }
            if(ProtectedPaths.IsVirtualDiskPath(targetPath))throw new InvalidOperationException("Virtual disk path cannot be deleted.");
            if(IsProtectedComfyOutput(targetPath,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
            if(rules.Matches(targetPath)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            if(item.IsDirectory){
                if(item.DirectoryDigest==null)throw new IOException("unverifiedDirectory");
                var plan=InspectDirectory(item,token);
                var now=DateTime.UtcNow;
                foreach(var entry in plan.Files.Concat(plan.Directories).Concat(plan.Links)){
                    token.ThrowIfCancellationRequested();
                    if(rules.Matches(entry.Path)||ProtectedPaths.IsVirtualDiskPath(entry.Path)||
                       IsProtectedComfyOutput(entry.Path,item.ProtectedComfyOutputs))throw new IOException("protectedPath");
                }
                foreach(var file in plan.Files){
                    token.ThrowIfCancellationRequested();
                    if(item.Platform=="HuggingFace"&&item.Kind=="cache"&&effectivePartialMinAge>TimeSpan.Zero&&
                       now-file.Written<effectivePartialMinAge)throw new IOException("activeDownload");
                    try {
                        using var probe=FileGuard.OpenForQuarantine(file.Path,file,true,allowHardLinks:true);
                    } catch(Win32Exception error) when(error.NativeErrorCode is 32 or 33){
                        throw new IOException("aiFileBusy:"+Normal(file.Path),error);
                    }
                }
                foreach(var link in plan.Links){
                    token.ThrowIfCancellationRequested();
                    FileGuard.InspectSnapshotLink(link.Path,link);
                    onDeleted?.Invoke(0);
                }
                foreach(var file in plan.Files){
                    Delete(file);
                    Report(item.Name,freed);
                }
                foreach(var dir in plan.Directories.OrderByDescending(d=>d.Path.Length)){
                    token.ThrowIfCancellationRequested();
                    FileGuard.RemoveEmptyDirectorySafe(dir.Path,dir.Id);
                }
                token.ThrowIfCancellationRequested();
                FileGuard.RemoveEmptyDirectorySafe(targetPath,item.Expected.Id);
                deleted++;
            }else if(item.Blocks is {Length:>0}){
                var members=new List<ScanEntry>(1+item.Blocks.Length){item.Expected};
                members.AddRange(item.Blocks);
                bool valid=true;
                foreach(var member in members){
                    string mp=Normal(member.Path);
                    if(IsProtectedComfyOutput(mp,item.ProtectedComfyOutputs))throw new InvalidOperationException("ComfyUI output is protected user data.");
                    if(rules.Matches(mp)||!File.Exists(FileGuard.NativePath(mp))){valid=false;break;}
                }
                if(!valid){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                foreach(var member in members){
                    token.ThrowIfCancellationRequested();
                    Delete(member);
                    Report(item.Name,freed);
                    deleted++;
                }
            }else{
                string nativeTarget=FileGuard.NativePath(targetPath);
                if(!File.Exists(nativeTarget)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
                if(effectivePartialMinAge>TimeSpan.Zero && item.Kind=="incomplete"){
                    var liveWritten=File.GetLastWriteTimeUtc(nativeTarget);
                    if(liveWritten!=DateTime.MinValue && (DateTime.UtcNow-liveWritten)<effectivePartialMinAge)
                        throw new IOException("Fresh partial download cannot be deleted yet.");
                }
                Delete(item.Expected);
                deleted++;
            }
            doneItems++;
            Report(item.Name,freed,force:true);
        }

        return new(freed,deleted,preservedShared,skipped);
    }

    internal static void ValidateKeeperSelection(IEnumerable<AiRadarItem> chosen,IEnumerable<AiRadarItem> all,bool allowRemovingAllCopies){
        if(allowRemovingAllCopies)return;
        var selected=chosen.Select(x=>x.Id).ToHashSet();
        foreach(var group in all.Where(x=>!string.IsNullOrEmpty(x.DuplicateGroup)).GroupBy(x=>x.DuplicateGroup,StringComparer.Ordinal)) {
            if(group.Count()<2)continue;
            if(group.All(x=>selected.Contains(x.Id)))
                throw new InvalidOperationException("duplicateKeeperRequired");
        }
    }
}
