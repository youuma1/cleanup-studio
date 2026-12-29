using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace CleanupStudio;

internal sealed partial class QuarantineStore {
    string JournalPath=>Path.Combine(RootDirectory,"pending.log");
    string RestoreJournalPath=>Path.Combine(RootDirectory,"restore.log");
    internal bool HasUnresolvedJournal=>FileGuard.ExistsForRecovery(JournalPath)||FileGuard.ExistsForRecovery(RestoreJournalPath);
    Batch batch;
    void RequireResolvedJournal(){
        if(HasUnresolvedJournal)throw new IOException("unresolvedJournal");
    }

    // Recovery is lazy. All readers and writers already own the store mutex.
    List<QuarantineEntry> ReadManifestLocked(out FileGuard.VerifiedRead existing) {
        var entries=LoadManifestLocked(out existing);
        try {
            bool changed=false;
            bool quarantineJournal=FileGuard.ExistsForRecovery(JournalPath);
            bool restoreJournal=FileGuard.ExistsForRecovery(RestoreJournalPath);
            bool quarantineUnresolved=false;
            bool restoreUnresolved=false;
            if(quarantineJournal) {
                changed=RecoverQuarantineJournalLocked(entries,out quarantineUnresolved)||changed;
            }
            if(restoreJournal) {
                changed=RecoverRestoreJournalLocked(entries,out restoreUnresolved)||changed;
            }
            if(changed) {
                SaveManifestLocked(entries,existing);
                existing?.Dispose();
                existing=null;
                if(quarantineJournal&&!quarantineUnresolved&&FileGuard.ExistsForRecovery(JournalPath))FileGuard.RemoveFileSafe(JournalPath);
                if(restoreJournal&&!restoreUnresolved&&FileGuard.ExistsForRecovery(RestoreJournalPath))FileGuard.RemoveFileSafe(RestoreJournalPath);
                return LoadManifestLocked(out existing);
            }
            if(quarantineJournal&&!quarantineUnresolved&&FileGuard.ExistsForRecovery(JournalPath))FileGuard.RemoveFileSafe(JournalPath);
            if(restoreJournal&&!restoreUnresolved&&FileGuard.ExistsForRecovery(RestoreJournalPath))FileGuard.RemoveFileSafe(RestoreJournalPath);
            return entries;
        } catch {existing?.Dispose();throw;}
    }

    static bool VerifyRecoveredFile(string path,QuarantineEntry entry,bool allowHardLinks=false) {
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(entry.Sha256)||!FileGuard.ExistsForRecovery(path))return false;
        try {
            using var verified=FileGuard.OpenRegularRead(path,allowHardLinks:allowHardLinks);
            if(!NamedStreams.IsSafe(NamedStreams.Inspect(verified.Stream.SafeFileHandle)))return false;
            VerifyFile(verified.Stream,entry,default);
            return true;
        } catch {return false;}
    }

    static bool TryRollbackIncompleteDirectoryMove(QuarantineEntry entry,string payload) {
        try {
            string payloadTrimmed=FileGuard.NormalizePath(payload).TrimEnd('\\');
            string rootTrimmed=FileGuard.NormalizePath(entry.OriginalPath).TrimEnd('\\');
            var totals=new ScanTotals();
            var dirs=new List<ScanEntry>();
            var files=new List<ScanEntry>();
            foreach(var item in FastScanner.Walk(payloadTrimmed,totals,default,false,false,DateTime.MinValue,true)) {
                if(totals.Skipped!=0||totals.Errors!=0)return false;
                if(item.Directory)dirs.Add(item);
                else files.Add(item);
            }
            if(totals.FirstError!=null||totals.Skipped!=0||totals.Errors!=0)return false;
            bool allRestored=true;
            if(files.Count>0||dirs.Count>0) {
                if(!FileGuard.DirectoryExists(rootTrimmed))EnsureSafeTargetDirectory(rootTrimmed);
                foreach(var dir in dirs.OrderBy(d=>d.Path.Length)) {
                    string targetSub=Path.Combine(rootTrimmed,RelativePath(payloadTrimmed,dir.Path));
                    if(!FileGuard.DirectoryExists(targetSub))EnsureSafeTargetDirectory(targetSub);
                }
                foreach(var file in files) {
                    string orig=Path.Combine(rootTrimmed,RelativePath(payloadTrimmed,file.Path));
                    try {
                        // A cross-volume staging file can coexist with its source. Preserve both on ambiguity.
                        if(orig.EndsWith(".partial",StringComparison.OrdinalIgnoreCase)&&FileGuard.ExistsForRecovery(orig[..^8])){
                            allRestored=false;
                            continue;
                        }
                        if(!FileGuard.ExistsForRecovery(orig)) {
                            EnsureParentChain(orig);
                            RollbackMovedFile(file.Path,orig,file);
                        } else {
                            allRestored=false;
                        }
                    } catch {
                        allRestored=false;
                    }
                }
            }
            if(allRestored) {
                foreach(var dir in dirs.OrderByDescending(d=>d.Path.Length)) {
                    try {FileGuard.RemoveEmptyDirectorySafe(dir.Path);}
                    catch {allRestored=false;}
                }
                if(allRestored) {
                    try {FileGuard.RemoveEmptyDirectorySafe(payloadTrimmed);}
                    catch {allRestored=false;}
                }
            }
            return allRestored&&!FileGuard.ExistsForRecovery(payloadTrimmed);
        } catch {
            return false;
        }
    }

    static Dictionary<string,string> VerifySplitTree(QuarantineEntry entry,string payload,string target,
        List<ScanEntry> dirs,List<ScanEntry> files) {
        var relativeDirs=dirs.Select(d=>RelativePath(target,d.Path)).ToHashSet(StringComparer.Ordinal);
        var combined=files.ToDictionary(f=>RelativePath(target,f.Path),StringComparer.Ordinal);
        var totals=new ScanTotals();
        foreach(var item in FastScanner.Walk(payload,totals,default,false,false,DateTime.MinValue,true)){
            string relative=RelativePath(payload,item.Path);
            if(item.Directory)relativeDirs.Add(relative);
            else combined.Add(relative,item);
        }
        if(totals.RootUnavailable||totals.FirstError!=null||totals.Errors!=0||totals.Skipped!=0||
           combined.Count!=entry.FileCount||combined.Values.Sum(f=>f.Length)!=entry.SizeBytes)
            throw new IOException("restoreConflict");
        var expected=new Dictionary<string,string>(StringComparer.Ordinal);
        using var tree=StartTreeHash(payload,relativeDirs.Select(d=>Path.Combine(payload,d)),[]);
        foreach(var (relative,file) in combined.OrderBy(x=>x.Key,StringComparer.Ordinal)){
            using var open=FileGuard.OpenVerifiedRead(file,true,sequentialScan:true);
            if(file.Links!=1||!NamedStreams.IsSafe(file.Streams))throw new IOException("unsafeQuarantineFile");
            var digest=HashStream(open.Stream,default);
            AppendTreeFile(tree,relative,digest);
            expected.Add(file.Path,Convert.ToBase64String(digest));
        }
        if(!Convert.ToHexString(tree.GetHashAndReset()).Equals(entry.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException("restoreConflict");
        return expected;
    }

    static bool TryRollbackIncompleteDirectoryRestore(QuarantineEntry entry,string payload,string target) {
        try {
            string payloadTrimmed=FileGuard.NormalizePath(payload).TrimEnd('\\');
            string targetTrimmed=FileGuard.NormalizePath(target).TrimEnd('\\');
            var totals=new ScanTotals();
            var dirs=new List<ScanEntry>();
            var files=new List<ScanEntry>();
            foreach(var item in FastScanner.Walk(targetTrimmed,totals,default,false,false,DateTime.MinValue,true)) {
                if(totals.Skipped!=0||totals.Errors!=0)return false;
                if(item.Directory)dirs.Add(item);
                else files.Add(item);
            }
            if(totals.FirstError!=null||totals.Skipped!=0||totals.Errors!=0)return false;
            // Do not move unrelated user files or infer staging ownership from a .partial suffix.
            var digests=VerifySplitTree(entry,payloadTrimmed,targetTrimmed,dirs,files);
            bool allReturned=true;
            if(files.Count>0||dirs.Count>0) {
                foreach(var dir in dirs.OrderBy(d=>d.Path.Length)) {
                    string destSub=Path.Combine(payloadTrimmed,RelativePath(targetTrimmed,dir.Path));
                    if(!FileGuard.DirectoryExists(destSub))EnsureSafeTargetDirectory(destSub);
                }
                foreach(var file in files) {
                    string dest=Path.Combine(payloadTrimmed,RelativePath(targetTrimmed,file.Path));
                    try {
                        if(!FileGuard.ExistsForRecovery(dest)) {
                            EnsureParentChain(dest);
                            RollbackMovedFile(file.Path,dest,file,digests[file.Path]);
                        } else {
                            allReturned=false;
                        }
                    } catch {
                        allReturned=false;
                    }
                }
            }
            if(allReturned) {
                foreach(var dir in dirs.OrderByDescending(d=>d.Path.Length)) {
                    try {FileGuard.RemoveEmptyDirectorySafe(dir.Path);}
                    catch {allReturned=false;}
                }
                if(allReturned) {
                    try {FileGuard.RemoveEmptyDirectorySafe(targetTrimmed);}
                    catch {allReturned=false;}
                }
            }
            return allReturned&&!FileGuard.ExistsForRecovery(targetTrimmed)&&IsRestoredContent(entry,payloadTrimmed);
        } catch {
            return false;
        }
    }

    static QuarantineEntry Prepared(string line,HashSet<string> ids){
        QuarantineEntry entry;
        try{entry=Json.Deserialize<QuarantineEntry>(line[9..]);}
        catch(ArgumentException error){throw new InvalidDataException("invalidJournal",error);}
        if(entry==null||!IsSafeEntryId(entry.Id)||entry.SizeBytes<0||entry.FileCount<0||!ids.Add(entry.Id))
            throw new InvalidDataException("invalidJournal");
        FileGuard.NormalizePath(entry.OriginalPath);
        return entry;
    }

    bool RecoverQuarantineJournalLocked(List<QuarantineEntry> entries,out bool unresolved) {
        var known=entries.Select(e=>e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var complete=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var prepared=new List<QuarantineEntry>();
        using(var file=FileGuard.OpenRegularRead(JournalPath,true)) {
            FileGuard.ValidateSettingsFile(file);
            if(file.Stream.Length>2L*ManifestLimit)throw new InvalidDataException("journalLimit");
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var reader=new StreamReader(file.Stream,Utf8,false);
            while(reader.ReadLine() is string line) {
                if(line.StartsWith("Prepared ",StringComparison.Ordinal)) {
                    prepared.Add(Prepared(line,ids));
                }else if(line.StartsWith("Moved ",StringComparison.Ordinal)||line.StartsWith("Completed ",StringComparison.Ordinal)){
                    var id=line[(line.IndexOf(' ')+1)..];
                    if(!ids.Contains(id)||!complete.Add(id))throw new InvalidDataException("invalidJournal");
                }else if(line.StartsWith("TreeHash ",StringComparison.Ordinal)){
                    var parts=line.Split(' ',4);
                    if(parts.Length!=3||!ids.Contains(parts[1])||parts[2].Length!=64||
                       !parts[2].All(char.IsAsciiHexDigit)||!trees.TryAdd(parts[1],parts[2]))
                        throw new InvalidDataException("invalidJournal");
                }else if(line!="Committed"||!reader.EndOfStream)throw new InvalidDataException("invalidJournal");
            }
        }
        bool changed=false;
        unresolved=false;
        foreach(var entry in prepared) {
            string payload=Path.Combine(ItemsDirectory,entry.Id);
            string staging=payload+".partial";
            if(!entry.IsDirectory&&FileGuard.ExistsForRecovery(staging)) {
                if(!VerifyRecoveredFile(entry.OriginalPath,entry,allowHardLinks:true)){unresolved=true;continue;}
                try {FileGuard.RemoveFileSafe(staging);}
                catch {unresolved=true;}
            }
            if(!known.Add(entry.Id))continue;
            if(!entry.IsDirectory) {
                if(!FileGuard.ExistsForRecovery(payload)){
                    if(!VerifyRecoveredFile(entry.OriginalPath,entry,allowHardLinks:true))unresolved=true;
                    continue;
                }
                if(complete.Contains(entry.Id)) {
                    if(VerifyRecoveredFile(payload,entry)) {
                        entries.Add(entry);
                        changed=true;
                    } else {
                        unresolved=true;
                    }
                    continue;
                }
                // Without an explicit completion record, only accept a fully verified file
                // (preserves v1.0 atomic-rename journal compatibility). Truncated/corrupt stubs
                // are cleaned up when the original file is intact, otherwise kept for attention.
                if(VerifyRecoveredFile(payload,entry)) {
                    entries.Add(entry);
                    changed=true;
                } else if(VerifyRecoveredFile(entry.OriginalPath,entry,allowHardLinks:true)) {
                    try {FileGuard.RemoveFileSafe(payload);}
                    catch {unresolved=true;}
                } else {
                    unresolved=true;
                }
                continue;
            }
            if(!FileGuard.ExistsForRecovery(payload)){
                if(complete.Contains(entry.Id)||!FileGuard.ExistsForRecovery(entry.OriginalPath))unresolved=true;
                continue;
            }
            if(complete.Contains(entry.Id)) {
                if(trees.TryGetValue(entry.Id,out var hash))entry.Sha256=hash;
                if(!string.IsNullOrEmpty(entry.Sha256)&&
                   (entry.Sha256==new string('0',64)||!IsRestoredContent(entry,payload))){
                    unresolved=true;
                    continue;
                }
                entries.Add(entry);
                changed=true;
                continue;
            }
            if(!TryRollbackIncompleteDirectoryMove(entry,payload))
                unresolved=true;
        }
        return changed;
    }

    bool RecoverRestoreJournalLocked(List<QuarantineEntry> entries,out bool unresolved) {
        var restored=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alternate=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var prepared=new List<QuarantineEntry>();
        using(var file=FileGuard.OpenRegularRead(RestoreJournalPath,true)) {
            FileGuard.ValidateSettingsFile(file);
            if(file.Stream.Length>2L*ManifestLimit)throw new InvalidDataException("journalLimit");
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var reader=new StreamReader(file.Stream,Utf8,false);
            while(reader.ReadLine() is string line) {
                if(line.StartsWith("Prepared ",StringComparison.Ordinal)) {
                    prepared.Add(Prepared(line,ids));
                }else if(line.StartsWith("Destination ",StringComparison.Ordinal)){
                    var parts=line.Split(' ',3);
                    if(parts.Length!=3||!IsSafeEntryId(parts[1])||!alternate.TryAdd(parts[1],FileGuard.NormalizePath(parts[2])))
                        throw new InvalidDataException("invalidJournal");
                }else if(line.StartsWith("Restored ",StringComparison.Ordinal)){
                    if(!IsSafeEntryId(line[9..])||!restored.Add(line[9..]))throw new InvalidDataException("invalidJournal");
                }else throw new InvalidDataException("invalidJournal");
            }
            if(alternate.Keys.Any(id=>!ids.Contains(id)))throw new InvalidDataException("invalidJournal");
        }
        bool changed=false;
        unresolved=false;
        foreach(var logged in prepared) {
            var entry=entries.FirstOrDefault(e=>e.Id.Equals(logged.Id,StringComparison.OrdinalIgnoreCase));
            if(entry==null)continue;
            if(!SameEntry(entry,logged)){unresolved=true;continue;}
            string payload=Path.Combine(ItemsDirectory,entry.Id);
            string target=alternate.TryGetValue(entry.Id,out var other)?other:entry.OriginalPath;
            bool payloadExists=FileGuard.ExistsForRecovery(payload);
            bool targetExists=!string.IsNullOrWhiteSpace(target)&&FileGuard.ExistsForRecovery(target);
            if(!payloadExists) {
                if(targetExists&&IsRestoredContent(entry,target)) {
                    entries.Remove(entry);
                    changed=true;
                } else {
                    unresolved=true;
                }
                continue;
            }
            if(!entry.IsDirectory) {
                if(!targetExists) {
                    if(!VerifyRecoveredFile(payload,entry))unresolved=true;
                } else {
                    unresolved=true;
                }
                continue;
            }
            if(!targetExists) {
                if(!IsRestoredContent(entry,payload))unresolved=true;
                continue;
            }
            if(!TryRollbackIncompleteDirectoryRestore(entry,payload,target))
                unresolved=true;
        }
        return changed;
    }

    static bool IsRestoredContent(QuarantineEntry entry,string target) {
        if(string.IsNullOrWhiteSpace(entry.Sha256))return false;
        try {
            if(entry.IsDirectory)ReadTree(target,entry,default);
            else{
                using var verified=FileGuard.OpenRegularRead(target);
                if(!NamedStreams.IsSafe(NamedStreams.Inspect(verified.Stream.SafeFileHandle)))return false;
                VerifyFile(verified.Stream,entry,default);
            }
            return true;
        } catch {return false;}
    }

    internal Action<QuarantineEntry> OnMoved {get;set;}
    internal IDisposable BeginBatch()=>new Batch(this);

    // Synchronous, thread-affine scope. Never hold across an await.
    sealed class Batch:IDisposable {
        readonly QuarantineStore store;
        readonly IDisposable gate;
        readonly FileGuard.VerifiedRead existing;
        readonly List<QuarantineEntry> entries;
        long manifestBytes;
        FileStream log;
        readonly HashSet<string> pending=new();

        internal Batch(QuarantineStore store){
            this.store=store;
            gate=FileGuard.LockSettings(store.RootDirectory);
            try {
                if(store.batch!=null)throw new InvalidOperationException("nestedBatch");
                store.EnsureStoreLocked();
                entries=store.ReadManifestLocked(out existing);
                store.RequireResolvedJournal();
                manifestBytes=64L+entries.Sum(e=>(long)Utf8.GetByteCount(LegacyJson.Serialize(e))+1);
                store.batch=this;
            } catch {existing?.Dispose();gate.Dispose();throw;}
        }

        void Append(string line){
            log??=new FileStream(FileGuard.CreateExclusiveNewFile(store.JournalPath),FileAccess.Write);
            log.Write(Utf8.GetBytes(line+"\n"));
            log.Flush(true);
        }

        internal void Prepare(QuarantineEntry entry){
            var json=LegacyJson.Serialize(entry);
            manifestBytes+=Utf8.GetByteCount(json)+1L;
            if(manifestBytes>ManifestLimit)throw new IOException("manifestLimit");
            Append("Prepared "+json);
            pending.Add(entry.Id);
        }

        internal void Moved(QuarantineEntry entry){
            Append("Moved "+entry.Id);
            entries.Add(entry);
            pending.Remove(entry.Id);
            store.OnMoved?.Invoke(entry);
        }

        internal void Completed(QuarantineEntry entry){
            Append("TreeHash "+entry.Id+" "+entry.Sha256);
            Append("Completed "+entry.Id);
            entries.Add(entry);
            pending.Remove(entry.Id);
            store.OnMoved?.Invoke(entry);
        }

        public void Dispose(){
            try {
                if(log==null)return;
                store.SaveManifestLocked(entries,existing);
                if(pending.Count==0){
                    Append("Committed");
                    log.Dispose();
                    FileGuard.RemoveFileSafe(store.JournalPath);
                }
            } finally {
                store.batch=null;
                try {log?.Dispose();existing?.Dispose();} finally {gate.Dispose();}
            }
        }
    }
}
