using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CleanupStudio;

internal sealed partial class QuarantineStore {
    string JournalPath=>Path.Combine(RootDirectory,"pending.log");
    Batch batch;

    // Recovery is lazy. All readers and writers already own the store mutex.
    List<QuarantineEntry> ReadManifestLocked(out FileGuard.VerifiedRead existing) {
        var entries=LoadManifestLocked(out existing);
        try {
            if(!FileGuard.PathExists(JournalPath))return entries;
            var known=entries.Select(e=>e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using(var file=FileGuard.OpenRegularRead(JournalPath,true)){
                FileGuard.ValidateSettingsFile(file);
                using var reader=new StreamReader(file.Stream,Utf8);
                while(reader.ReadLine() is string line){
                    if(!line.StartsWith("Prepared ",StringComparison.Ordinal))continue;
                    QuarantineEntry entry;
                    try {entry=Json.Deserialize<QuarantineEntry>(line.Substring(9));}
                    catch when(reader.EndOfStream){break;} // Torn prepare cannot precede a rename.
                    if(!IsSafeEntryId(entry.Id))throw new IOException("invalidJournal");
                    if(known.Add(entry.Id)&&FileGuard.PathExists(Path.Combine(ItemsDirectory,entry.Id)))
                        entries.Add(entry);
                }
            }
            SaveManifestLocked(entries,existing);
            existing?.Dispose();
            FileGuard.RemoveFileSafe(JournalPath);
            return LoadManifestLocked(out existing);
        } catch {existing?.Dispose();throw;}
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
