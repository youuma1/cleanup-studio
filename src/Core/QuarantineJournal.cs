using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CleanupStudio;

internal sealed partial class QuarantineStore {
    string JournalPath=>Path.Combine(RootDirectory,"pending.log");
    string RestoreJournalPath=>Path.Combine(RootDirectory,"restore.log");
    Batch batch;

    // Recovery is lazy. All readers and writers already own the store mutex.
    List<QuarantineEntry> ReadManifestLocked(out FileGuard.VerifiedRead existing) {
        var entries=LoadManifestLocked(out existing);
        try {
            bool changed=false;
            bool quarantineJournal=FileGuard.PathExists(JournalPath);
            bool restoreJournal=FileGuard.PathExists(RestoreJournalPath);
            if(FileGuard.PathExists(JournalPath)) {
                changed=RecoverQuarantineJournalLocked(entries)||changed;
            }
            if(FileGuard.PathExists(RestoreJournalPath)) {
                changed=RecoverRestoreJournalLocked(entries)||changed;
            }
            if(changed) {
                SaveManifestLocked(entries,existing);
                existing?.Dispose();
                existing=null;
                if(quarantineJournal&&FileGuard.PathExists(JournalPath))FileGuard.RemoveFileSafe(JournalPath);
                if(restoreJournal&&FileGuard.PathExists(RestoreJournalPath))FileGuard.RemoveFileSafe(RestoreJournalPath);
                return LoadManifestLocked(out existing);
            }
            if(quarantineJournal)FileGuard.RemoveFileSafe(JournalPath);
            if(restoreJournal)FileGuard.RemoveFileSafe(RestoreJournalPath);
            return entries;
        } catch {existing?.Dispose();throw;}
    }

    bool RecoverQuarantineJournalLocked(List<QuarantineEntry> entries) {
        var known=entries.Select(e=>e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var complete=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var prepared=new List<QuarantineEntry>();
        using(var file=FileGuard.OpenRegularRead(JournalPath,true)) {
            FileGuard.ValidateSettingsFile(file);
            using var reader=new StreamReader(file.Stream,Utf8);
            while(reader.ReadLine() is string line) {
                if(line.StartsWith("Prepared ",StringComparison.Ordinal)) {
                    QuarantineEntry entry;
                    try {entry=Json.Deserialize<QuarantineEntry>(line.Substring(9));}
                    catch when(reader.EndOfStream){break;} // Torn last line cannot precede a completed rename.
                    if(entry==null||!IsSafeEntryId(entry.Id))throw new IOException("invalidJournal");
                    prepared.Add(entry);
                } else if(line.StartsWith("Moved ",StringComparison.Ordinal)&&line.Length>6) {
                    complete.Add(line.Substring(6).Trim());
                } else if(line.StartsWith("TreeHash ",StringComparison.Ordinal)){
                    var parts=line.Split(' ');
                    if(parts.Length==3&&IsSafeEntryId(parts[1])&&parts[2].Length==64&&parts[2].All(char.IsAsciiHexDigit))
                        trees[parts[1]]=parts[2];
                } else if(line.StartsWith("Completed ",StringComparison.Ordinal)&&line.Length>10) {
                    complete.Add(line.Substring(10).Trim());
                }
            }
        }
        bool changed=false;
        foreach(var entry in prepared) {
            if(!known.Add(entry.Id))continue;
            string payload=Path.Combine(ItemsDirectory,entry.Id);
            if(!FileGuard.PathExists(payload))continue;
            // Files are published by one atomic rename, so Prepared+payload is enough for
            // compatibility with v1.0 journals. Directories are moved file-by-file and are
            // only accepted after an explicit completion record.
            if(entry.IsDirectory&&!complete.Contains(entry.Id))continue;
            if(entry.IsDirectory&&trees.TryGetValue(entry.Id,out var hash))entry.Sha256=hash;
            entries.Add(entry);
            changed=true;
        }
        return changed;
    }

    bool RecoverRestoreJournalLocked(List<QuarantineEntry> entries) {
        var restored=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var alternate=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var prepared=new List<QuarantineEntry>();
        using(var file=FileGuard.OpenRegularRead(RestoreJournalPath,true)) {
            FileGuard.ValidateSettingsFile(file);
            using var reader=new StreamReader(file.Stream,Utf8);
            while(reader.ReadLine() is string line) {
                if(line.StartsWith("Prepared ",StringComparison.Ordinal)) {
                    QuarantineEntry entry;
                    try {entry=Json.Deserialize<QuarantineEntry>(line.Substring(9));}
                    catch when(reader.EndOfStream){break;}
                    if(entry==null||!IsSafeEntryId(entry.Id))continue;
                    prepared.Add(entry);
                } else if(line.StartsWith("Destination ",StringComparison.Ordinal)){
                    var parts=line.Split(' ',3);
                    if(parts.Length==3&&IsSafeEntryId(parts[1])&&FileGuard.IsAbsoluteDrivePath(parts[2]))
                        alternate[parts[1]]=parts[2];
                } else if(line.StartsWith("Restored ",StringComparison.Ordinal)&&line.Length>9) {
                    restored.Add(line.Substring(9).Trim());
                }
            }
        }
        bool changed=false;
        foreach(var logged in prepared) {
            if(restored.Contains(logged.Id))continue;
            var entry=entries.FirstOrDefault(e=>e.Id.Equals(logged.Id,StringComparison.OrdinalIgnoreCase));
            if(entry==null||!SameEntry(entry,logged))continue;
            string payload=Path.Combine(ItemsDirectory,entry.Id);
            if(FileGuard.PathExists(payload))continue;
            string target=alternate.TryGetValue(entry.Id,out var other)?other:entry.OriginalPath;
            if(string.IsNullOrWhiteSpace(target)||!FileGuard.PathExists(target))continue;
            if(!IsRestoredContent(entry,target))continue;
            entries.Remove(entry);
            changed=true;
        }
        return changed;
    }

    bool IsRestoredContent(QuarantineEntry entry,string target) {
        if(string.IsNullOrWhiteSpace(entry.Sha256))return false;
        try {
            if(entry.IsDirectory)ReadTree(target,entry,default);
            else{
                using var verified=FileGuard.OpenRegularRead(target);
                if(NamedStreams.Inspect(verified.Stream.SafeFileHandle)!=StreamState.DefaultOnly)return false;
                VerifyFile(verified.Stream,entry,default);
            }
            return true;
        } catch {return false;}
    }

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
                manifestBytes=64L+entries.Sum(e=>(long)Utf8.GetByteCount(Json.Serialize(e))+1);
                store.batch=this;
            } catch {gate.Dispose();throw;}
        }

        void Append(string line){
            log??=new FileStream(FileGuard.CreateExclusiveNewFile(store.JournalPath),FileAccess.Write);
            log.Write(Utf8.GetBytes(line+"\n"));
            log.Flush(true);
        }

        internal void Prepare(QuarantineEntry entry){
            var json=Json.Serialize(entry);
            manifestBytes+=Utf8.GetByteCount(json)+1L;
            if(manifestBytes>ManifestLimit)throw new IOException("manifestLimit");
            Append("Prepared "+json);
            pending.Add(entry.Id);
        }

        internal void Moved(QuarantineEntry entry){
            Append("Moved "+entry.Id);
            entries.Add(entry);
            pending.Remove(entry.Id);
        }

        internal void Completed(QuarantineEntry entry){
            Append("TreeHash "+entry.Id+" "+entry.Sha256);
            Append("Completed "+entry.Id);
            entries.Add(entry);
            pending.Remove(entry.Id);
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
