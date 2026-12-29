using System;
using System.Collections.Generic;
using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio {
    internal sealed partial class QuarantineStore {
        internal QuarantineEntry QuarantineFile(ScanEntry entry,string expectedHash,string kind,CancellationToken cancel,bool resolveLockOwner=true,Action<long,long> onBytesProgress=null,string groupId=null,bool isManifest=false,Action verifyReferences=null,bool allowReadOnly=false,bool allowHardLinks=false) {
            if(entry==null || entry.Directory)throw new ArgumentException("Ожидался файл.");
            return QuarantineFileCore(entry.Path,entry,expectedHash,kind,allowReadOnly,false,resolveLockOwner,cancel,onBytesProgress,groupId,isManifest,verifyReferences,allowHardLinks);
        }

        internal QuarantineEntry QuarantineFile(string path,string kind,CancellationToken cancel,bool forceCrossVolume=false,bool resolveLockOwner=true,Action<long,long> onBytesProgress=null) {
            return QuarantineFileCore(path,null,null,kind,false,forceCrossVolume,resolveLockOwner,cancel,onBytesProgress);
        }

        QuarantineEntry QuarantineFileCore(string path,ScanEntry expected,string expectedHash,string kind,
            bool allowReadOnly,bool forceCrossVolume,bool resolveLockOwner,CancellationToken cancel,Action<long,long> onBytesProgress=null,string groupId=null,bool isManifest=false,Action verifyReferences=null,bool allowHardLinks=false) {
            cancel.ThrowIfCancellationRequested();
            string normalized=FileGuard.NormalizePath(path);
            ProtectedPaths.EnsureFileAllowed(normalized);
            string id=Guid.NewGuid().ToString("N");
            string destination=Path.Combine(ItemsDirectory,id);
            string sha256Hex;
            QuarantineEntry record=null;

            using(FileGuard.LockSettings(RootDirectory)) {
                using var single=batch==null?BeginBatch():null;
                var activeBatch=batch??throw new InvalidOperationException("Quarantine batch unavailable.");
                int lockLookups=0;
                try {
                    using(var source=FileGuard.OpenForQuarantine(normalized,expected,allowReadOnly,allowHardLinks)) {
                        if((source.Attributes&1u)!=0)FileGuard.ClearReadOnlyOnHandle(source.Handle,source.Attributes,normalized);
                        record=new QuarantineEntry {
                            Id=id,
                            Kind=String.IsNullOrEmpty(kind)?QuarantineKind.Duplicate:kind,
                            OriginalPath=FileGuard.StripExtendedPrefix(normalized),
                            QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),
                            SizeBytes=source.Length,
                            FileCount=1,
                            IsDirectory=false,
                            GroupId=groupId,IsManifest=isManifest
                        };
                        MoveOpenFileToDestination(source,destination,expectedHash,forceCrossVolume,cancel,out sha256Hex,onBytesProgress,hash=>{
                            record.Sha256=hash;
                            activeBatch.Prepare(record);
                        },verifyReferences);
                    }
                } catch(Exception error) {
                    if(resolveLockOwner && (error is Win32Exception || error is IOException)) {
                        var enriched=EnrichLockError(error,normalized,ref lockLookups,1);
                        if(!Object.ReferenceEquals(enriched,error))throw enriched;
                    }
                    throw;
                }
                activeBatch.Moved(record);
                return record;
            }
        }

        internal QuarantineEntry QuarantineDirectory(ScanEntry rootEntry,Action<ScanEntry> validateItem,CancellationToken cancel,string kind=QuarantineKind.Leftover,bool allowReadOnly=false,bool allowHardLinks=false) {
            if(rootEntry==null || !rootEntry.Directory)throw new ArgumentException("Ожидался каталог.");
            cancel.ThrowIfCancellationRequested();
            string rootPath=FileGuard.NormalizePath(rootEntry.Path);
            string rootTrimmed=rootPath.TrimEnd('\\');
            var protectedRoots=ProtectedPaths.DiscoverVirtualDiskRoots();
            ProtectedPaths.EnsureDirectoryAllowed(rootTrimmed,protectedRoots);

            string id=Guid.NewGuid().ToString("N");
            string destRoot=Path.Combine(ItemsDirectory,id);
            var subDirs=new List<string>();
            var files=new List<ScanEntry>();
            var moved=new List<Tuple<string,string>>();
            QuarantineEntry record=null;

            using(FileGuard.LockSettings(RootDirectory)) {
                using var single=batch==null?BeginBatch():null;
                var activeBatch=batch??throw new InvalidOperationException("Quarantine batch unavailable.");
                FileGuard.FileKey rootId;
                var rootLease=FileGuard.HoldDirectory(rootPath,reportPathErrors:true);
                bool destCreated=false;
                try {
                    if(rootEntry.HasIdentity && (rootEntry.Id!=rootLease.Id || rootEntry.Written!=default && rootEntry.Written!=rootLease.Written))
                        throw new IOException("changedSinceScan");
                    rootId=rootLease.Id;

                    var totals=new ScanTotals();
                    foreach(var item in FastScanner.Walk(rootTrimmed,totals,cancel,false,false,DateTime.MinValue,true)) {
                        if(totals.FirstError!=null)throw totals.FirstError;
                        if(totals.Skipped!=0)
                            throw new IOException("Каталог содержит точки перенаправления (junction/symlink) или недоступные объекты: "+rootPath);
                        ProtectedPaths.EnsureEntryAllowed(item.Path,item.Directory,protectedRoots);
                        if(validateItem!=null)validateItem(item);
                        if(item.Directory)subDirs.Add(item.Path);
                        else files.Add(item);
                    }
                    if(totals.FirstError!=null)throw totals.FirstError;
                    if(totals.RootUnavailable)throw new IOException("Каталог стал недоступен при проверке содержимого: "+rootPath);
                    if(totals.Errors!=0)throw new IOException("Ошибки чтения при проверке содержимого ("+totals.Errors+"): "+rootPath);
                    if(totals.Skipped!=0)throw new IOException("Каталог содержит точки перенаправления (junction/symlink) или недоступные объекты: "+rootPath);

                    using(var itemsLease=FileGuard.HoldDirectory(ItemsDirectory,reportPathErrors:true)) {
                        if(rootId.Volume!=itemsLease.Id.Volume) {
                            long plannedBytes=files.Sum(f=>f.Length);
                            EnsureCrossVolumeFreeSpace(ItemsDirectory,plannedBytes);
                        }
                        record=new QuarantineEntry {
                            Id=id,Kind=kind??QuarantineKind.Leftover,OriginalPath=FileGuard.StripExtendedPrefix(rootTrimmed),
                            QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=files.Sum(f=>f.Length),
                            FileCount=files.Count,IsDirectory=true,
                            // Reserve the digest in the manifest size budget before moving anything.
                            Sha256=new string('0',64)
                        };
                        activeBatch.Prepare(record);
                        FileGuard.CreateDirectoryStrict(destRoot);
                        destCreated=true;
                    }
                    int lockLookups=0;
                    const int MaxDirectoryLockLookups=5;
                    using var treeHash=StartTreeHash(rootTrimmed,subDirs,files);
                    foreach(string dir in subDirs.OrderBy(d=>d.Length)) {
                        cancel.ThrowIfCancellationRequested();
                        string rel=RelativePath(rootTrimmed,dir);
                        string targetSub=Path.Combine(destRoot,rel);
                        EnsureParentChain(targetSub);
                        if(!FileGuard.DirectoryExists(targetSub))FileGuard.CreateDirectoryStrict(targetSub);
                    }
                    foreach(var file in files) {
                        cancel.ThrowIfCancellationRequested();
                        string rel=RelativePath(rootTrimmed,file.Path);
                        string targetFile=Path.Combine(destRoot,rel);
                        EnsureParentChain(targetFile);
                        string fileHash;
                        try {
                            using(var open=FileGuard.OpenForQuarantine(file.Path,file,true,allowHardLinks)) {
                                if(allowReadOnly&&(open.Attributes&1u)!=0)FileGuard.ClearReadOnlyOnHandle(open.Handle,open.Attributes,file.Path);
                                MoveOpenFileToDestination(open,targetFile,null,false,cancel,out fileHash);
                            }
                        } catch(Exception error) {
                            if(error is Win32Exception || error is IOException) {
                                var enriched=EnrichLockError(error,file.Path,ref lockLookups,MaxDirectoryLockLookups);
                                if(!Object.ReferenceEquals(enriched,error))throw enriched;
                            }
                            throw;
                        }
                        moved.Add(Tuple.Create(file.Path,targetFile));
                        AppendTreeFile(treeHash,rel,Convert.FromHexString(fileHash));
                    }
                    record.Sha256=ToHex(treeHash.GetHashAndReset());
                    foreach(string dir in subDirs.OrderByDescending(d=>d.Length)) {
                        FileGuard.RemoveEmptyDirectorySafe(dir);
                    }
                    rootLease.Dispose();
                    rootLease=null;
                    FileGuard.RemoveEmptyDirectorySafe(rootPath,rootId);
                } catch {
                    if(rootLease!=null) {rootLease.Dispose();rootLease=null;}
                    if(destCreated)RollbackDirectoryMove(rootTrimmed,subDirs,moved,destRoot);
                    throw;
                } finally {
                    if(rootLease!=null)rootLease.Dispose();
                }

                batch.Completed(record);
                return record;
            }
        }

        internal static (bool Grouped,string Key) GroupKey(QuarantineEntry entry)=>
            string.IsNullOrEmpty(entry.GroupId)?(false,entry.Id):(true,entry.GroupId);

        static bool SameEntry(QuarantineEntry a,QuarantineEntry b)=>
            a.Id==b.Id&&a.GroupId==b.GroupId&&a.OriginalPath==b.OriginalPath&&a.Kind==b.Kind&&
            a.QuarantinedAtUtc==b.QuarantinedAtUtc&&a.SizeBytes==b.SizeBytes&&a.FileCount==b.FileCount&&
            a.IsDirectory==b.IsDirectory&&a.IsManifest==b.IsManifest&&a.Sha256==b.Sha256;

        internal static bool MatchesSelection(QuarantineEntry[] group,QuarantineEntry[] expected){
            if(expected==null||expected.Length!=group.Length||group.Length==0)return false;
            if(group.Length==1)return SameEntry(group[0],expected[0]);
            var remaining=group.ToDictionary(x=>x.Id,StringComparer.Ordinal);
            return expected.All(x=>remaining.Remove(x.Id,out var current)&&SameEntry(current,x));
        }

        static void ValidateSelection(QuarantineEntry[] group,QuarantineEntry[] expected){
            if(expected!=null&&!MatchesSelection(group,expected))throw new IOException("Quarantine selection changed");
        }

        internal QuarantineEntry RestoreEntry(string id,CancellationToken cancel,QuarantineEntry[] expected=null) {
            if(!IsSafeEntryId(id))throw new ArgumentException("Некорректный идентификатор записи корзины приложения.");
            cancel.ThrowIfCancellationRequested();
            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                FileStream restoreLog=null;
                void Log(string line) {
                    restoreLog??=new FileStream(FileGuard.CreateExclusiveNewFile(RestoreJournalPath),FileAccess.Write);
                    restoreLog.Write(Utf8.GetBytes(line+"\n"));
                    restoreLog.Flush(true);
                }
                try {
                    RequireResolvedJournal();
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var selected=entries[index];
                    var group=entries.Where(e=>e==selected||(!string.IsNullOrEmpty(selected.GroupId)&&e.GroupId==selected.GroupId))
                        .OrderBy(e=>e.IsManifest).ToArray();
                    ValidateSelection(group,expected);
                    // Reject known collisions anywhere in the group before moving the first member.
                    if(group.Length>1){
                        var targets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach(var member in group){
                            cancel.ThrowIfCancellationRequested();
                            string target=FileGuard.NormalizePath(member.OriginalPath);
                            if(!targets.Add(target)||FileGuard.PathExists(target))throw new IOException("restoreConflict");
                            VerifyStored(member,cancel);
                        }
                    }
                    foreach(var entry in group) {
                        cancel.ThrowIfCancellationRequested();
                        string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                        string targetPath=FileGuard.NormalizePath(entry.OriginalPath);
                        bool payloadExists=FileGuard.PathExists(payloadPath);
                        bool targetExists=FileGuard.PathExists(targetPath);

                        if(!payloadExists) {
                            if(targetExists&&IsRestoredContent(entry,targetPath)) {
                                if(entries.Remove(entry))SaveManifestStepLocked(entries,ref existing);
                                try {Log("Restored "+entry.Id);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                                continue;
                            }
                            if(targetExists)throw new IOException("restoreConflict");
                            throw new IOException("missingQuarantinePayload");
                        }
                        if(targetExists)
                            throw new IOException("restoreConflict");
                        void PrepareRestore()=>Log("Prepared "+LegacyJson.Serialize(entry));
                        string targetParent=Path.GetDirectoryName(targetPath);
                        EnsureSafeTargetDirectory(targetParent);
                        using(FileGuard.HoldDirectory(targetParent,reportPathErrors:true)) {
                            if(FileGuard.PathExists(targetPath))
                                throw new IOException("restoreConflict");
                            if(!entry.IsDirectory) {
                                if(string.IsNullOrEmpty(entry.Sha256)||entry.Sha256.Length!=64)
                                    throw new IOException("Unverified quarantine payload");
                                string restoredHash;
                                using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                    MoveOpenFileToDestination(open,targetPath,Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash,prepare:_=>PrepareRestore(),stagingPath:RestoreStagingPath(targetPath));
                                }
                            } else {
                                RestoreDirectoryTree(payloadPath,targetPath,entry,cancel,PrepareRestore);
                            }
                        }
                        entries.Remove(entry);
                        SaveManifestStepLocked(entries,ref existing);
                        try {Log("Restored "+entry.Id);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                    }
                    restoreLog?.Dispose();
                    restoreLog=null;
                    if(FileGuard.PathExists(RestoreJournalPath))FileGuard.RemoveFileSafe(RestoreJournalPath);
                    return selected;
                } finally {
                    try {restoreLog?.Dispose();} finally {existing?.Dispose();}
                }
            }
        }

        internal QuarantineEntry RestoreEntryTo(string id,string targetParentDir,CancellationToken cancel,QuarantineEntry[] expected=null) {
            if(!IsSafeEntryId(id))throw new ArgumentException("Некорректный идентификатор записи корзины приложения.");
            if(String.IsNullOrWhiteSpace(targetParentDir) || !FileGuard.IsAbsoluteDrivePath(targetParentDir))
                throw new ArgumentException("Укажите корректную локальную папку назначения.");
            cancel.ThrowIfCancellationRequested();

            string normalizedParent=FileGuard.NormalizePath(targetParentDir).TrimEnd('\\');
            if(IsSystemRestoreTarget(normalizedParent)||ProtectedPaths.IsUnderRoot(normalizedParent,RootDirectory))
                throw new IOException("Восстановление в системный каталог запрещено: "+FileGuard.StripExtendedPrefix(normalizedParent));
            ProtectedPaths.EnsureDirectoryAllowed(normalizedParent);

            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    RequireResolvedJournal();
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var entry=entries[index];
                    ValidateSelection([entry],expected);
                    if(!string.IsNullOrEmpty(entry.GroupId))throw new IOException("groupRequiresOriginalLocation");
                    string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                    string itemName=Path.GetFileName((entry.OriginalPath??"").TrimEnd('\\','/'));
                    if(String.IsNullOrWhiteSpace(itemName))
                        throw new IOException("Не удалось определить имя восстанавливаемого объекта.");

                    using(var parentLease=FileGuard.HoldDirectory(normalizedParent,reportPathErrors:true)) {
                        string targetPath=Path.Combine(normalizedParent,itemName);
                        if(FileGuard.PathExists(targetPath))
                            throw new IOException("Невозможно восстановить: в выбранной папке уже существует объект «"+itemName+"».");

                        if(targetPath.IndexOfAny(['\r','\n'])>=0)throw new IOException("invalidRestorePath");
                        if(IsDifferentVolume(payloadPath,normalizedParent)) {
                            EnsureCrossVolumeFreeSpace(normalizedParent,entry.SizeBytes);
                        }
                        void PrepareRestore(){
                            using var log=new FileStream(FileGuard.CreateExclusiveNewFile(RestoreJournalPath),FileAccess.Write);
                            log.Write(Utf8.GetBytes("Destination "+entry.Id+" "+targetPath+"\nPrepared "+LegacyJson.Serialize(entry)+"\n"));
                            log.Flush(true);
                        }

                        if(!entry.IsDirectory) {
                            if(string.IsNullOrEmpty(entry.Sha256)||entry.Sha256.Length!=64)
                                throw new IOException("Unverified quarantine payload");
                            string restoredHash;
                            using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                MoveOpenFileToDestination(open,targetPath,Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash,prepare:_=>PrepareRestore(),stagingPath:RestoreStagingPath(targetPath));
                            }
                        } else {
                            RestoreDirectoryTree(payloadPath,targetPath,entry,cancel,PrepareRestore);
                        }
                    }

                    entries.RemoveAt(index);
                    SaveManifestLocked(entries,existing);
                    FileGuard.RemoveFileSafe(RestoreJournalPath);
                    return entry;
                }
            }
        }

        internal void PurgeEntry(string id,CancellationToken cancel,QuarantineEntry[] expected=null,int days=0,Action<string> onFilePurged=null) {
            if(!IsSafeEntryId(id))throw new ArgumentException("Некорректный идентификатор записи корзины приложения.");
            cancel.ThrowIfCancellationRequested();
            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    RequireResolvedJournal();
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var entry=entries[index];
                    var group=entries.Where(x=>x==entry||(!string.IsNullOrEmpty(entry.GroupId)&&entry.GroupId==x.GroupId)).ToArray();
                    ValidateSelection(group,expected);
                    if(days>0&&!Summarize(group).OlderThan(days,DateTime.UtcNow))
                        throw new IOException("Quarantine selection is too recent");
                    if(group.Length>1) {
                        var purgeLog=ReadPurgeJournalLocked();
                        foreach(var member in group) {
                            if(purgeLog.TryGetValue(member.Id,out var record)&&member.IsDirectory)
                                ReadPurgeRemainder(Path.Combine(ItemsDirectory,member.Id),member,record,cancel);
                            else VerifyStored(member,cancel);
                        }
                    }
                    var removed=new HashSet<string>();
                    try {
                        foreach(var member in group){
                            PurgePayloadSafe(Path.Combine(ItemsDirectory,member.Id),member,cancel,onFilePurged);
                            removed.Add(member.Id);
                        }
                    } finally {
                        entries.RemoveAll(x=>removed.Contains(x.Id));
                        if(removed.Count>0)SaveManifestLocked(entries,existing);
                    }
                }
            }
        }

        internal sealed record PurgeBatchItem(int Index,string Status,string Reason,int Entries);
        internal sealed record PurgeBatchResult(int Deleted,int Locked,int Unverified,int Failed,int NotProcessed,int EntriesDeleted,PurgeBatchItem[] Items);

        static bool IsLockedFailure(Exception error){
            if(error is UnauthorizedAccessException)return true;
            if(error is Win32Exception w32)return w32.NativeErrorCode is 5 or 32 or 33 or 64 or 65;
            return error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) or unchecked((int)0x80070005);
        }
        static bool IsUnverifiedFailure(Exception error){
            string message=error.Message;
            return message.Contains("quarantineContentChanged",StringComparison.OrdinalIgnoreCase)||
                message.Contains("unexpectedStreams",StringComparison.OrdinalIgnoreCase)||
                message.Contains("unsafeQuarantine",StringComparison.OrdinalIgnoreCase)||
                message.Contains("quarantineTreeChanged",StringComparison.OrdinalIgnoreCase)||
                message.Contains("Verification",StringComparison.OrdinalIgnoreCase)||
                message.Contains("too recent",StringComparison.OrdinalIgnoreCase)||
                message.Contains("Unverified",StringComparison.OrdinalIgnoreCase)&&error is IOException;
        }

        internal PurgeBatchResult PurgeSelected(QuarantineEntry[][] selected,int days,CancellationToken cancel,
            Action<QuarantineEntry> onDeleted=null,Action<int,int> progress=null,Action<int> onGroupDeleted=null) {
            using var storeLock=FileGuard.LockSettings(RootDirectory);
            EnsureStoreLocked();
            var entries=ReadManifestLocked(out var existing);
            using var manifest=existing;
            RequireResolvedJournal();
            var current=entries.ToLookup(GroupKey);
            var handled=new HashSet<(bool,string)>();
            var removed=new HashSet<string>();
            var items=new List<PurgeBatchItem>(selected.Length);
            int deleted=0,locked=0,unverified=0,failed=0,done=0;
            static int EntryCount(QuarantineEntry[] group)=>group==null?0:(int)Math.Min(int.MaxValue,group.Sum(e=>(long)e.FileCount));
            try{
                for(int index=0;index<selected.Length;index++){
                    if(cancel.IsCancellationRequested){
                        for(int rest=index;rest<selected.Length;rest++)
                            items.Add(new(rest,"notProcessed","cancelled",EntryCount(selected[rest])));
                        break;
                    }
                    var expected=selected[index];
                    if(expected==null||expected.Length==0){
                        failed++;items.Add(new(index,"failed","empty",0));done++;progress?.Invoke(done,selected.Length);continue;
                    }
                    var key=GroupKey(expected[0]);
                    var group=current[key].ToArray();
                    int entryFiles=EntryCount(group);
                    try{
                        if(!handled.Add(key))throw new IOException("Duplicate quarantine group");
                        ValidateSelection(group,expected);
                        if(days>0&&!Summarize(group).OlderThan(days,DateTime.UtcNow))
                            throw new IOException("Quarantine selection is too recent");
                        // Validate every member before deleting any payload in a group.
                        var purgeLog=group.Any(e=>e.IsDirectory)?ReadPurgeJournalLocked():null;
                        foreach(var member in group){
                            var path=Path.Combine(ItemsDirectory,member.Id);
                            if(member.IsDirectory&&purgeLog!=null&&purgeLog.TryGetValue(member.Id,out var record))
                                ReadPurgeRemainder(path,member,record,cancel);
                            else if(!VerifyStored(member,cancel))throw new IOException("Unverified quarantine payload");
                        }
                        foreach(var member in group){
                            cancel.ThrowIfCancellationRequested();
                            PurgePayloadSafe(Path.Combine(ItemsDirectory,member.Id),member,cancel);
                            removed.Add(member.Id);
                            onDeleted?.Invoke(member);
                        }
                        deleted++;
                        onGroupDeleted?.Invoke(deleted);
                        items.Add(new(index,"deleted","",entryFiles));
                    }catch(OperationCanceledException) when(cancel.IsCancellationRequested){
                        bool partial=group.Any(m=>removed.Contains(m.Id));
                        if(partial){failed++;items.Add(new(index,"failed","cancelled",entryFiles));}
                        else items.Add(new(index,"notProcessed","cancelled",entryFiles));
                        for(int rest=index+1;rest<selected.Length;rest++)
                            items.Add(new(rest,"notProcessed","cancelled",EntryCount(selected[rest])));
                        break;
                    }catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException){
                        Debug.WriteLine(error.GetType().Name);
                        string safeReason=error.Message is "Duplicate quarantine group" or "Quarantine selection changed" or "Quarantine selection is too recent" or "Unverified quarantine payload"
                            ? error.Message : null;
                        if(IsLockedFailure(error)){locked++;items.Add(new(index,"locked","inUse",entryFiles));}
                        else if(IsUnverifiedFailure(error)){unverified++;items.Add(new(index,"unverified",safeReason??"unverified",entryFiles));}
                        else if(error is UnauthorizedAccessException){failed++;items.Add(new(index,"failed","accessDenied",entryFiles));}
                        else{failed++;items.Add(new(index,"failed",safeReason??"failed",entryFiles));}
                    }
                    done++;
                    progress?.Invoke(done,selected.Length);
                }
            }finally{
                entries.RemoveAll(e=>removed.Contains(e.Id));
                if(removed.Count>0)SaveManifestLocked(entries,existing);
            }
            return new(deleted,locked,unverified,failed,items.Count(i=>i.Status=="notProcessed"),removed.Count,items.ToArray());
        }

        internal int PurgeAll(CancellationToken cancel,Action<string> onBeforeEntry=null) {
            if(!Directory.Exists(RootDirectory))return 0;
            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    RequireResolvedJournal();
                    if(entries.Count==0)return 0;
                    var remaining=new List<QuarantineEntry>();
                    int purged=0;
                    Exception firstError=null;
                    int index=0;
                    try {
                        for(;index<entries.Count;index++) {
                            var entry=entries[index];
                            cancel.ThrowIfCancellationRequested();
                            onBeforeEntry?.Invoke(entry.Id);
                            cancel.ThrowIfCancellationRequested();
                            try {
                                string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                                PurgePayloadSafe(payloadPath,entry,cancel);
                                purged++;
                            } catch(Exception error) {
                                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                                if(firstError==null)firstError=error;
                                remaining.Add(entry);
                            }
                        }
                    } finally {
                        for(int i=index;i<entries.Count;i++)remaining.Add(entries[i]);
                        if(purged>0)SaveManifestLocked(remaining,existing);
                    }
                    if(firstError!=null)throw firstError;
                    return purged;
                }
            }
        }

        static void RestoreDirectoryTree(string payloadRoot,string targetRoot,QuarantineEntry entry,CancellationToken cancel,Action prepare) {
            string payloadTrimmed=FileGuard.NormalizePath(payloadRoot).TrimEnd('\\');
            var root=FileGuard.Capture(payloadTrimmed,true);
            var (subDirs,files,digests)=ReadTree(payloadTrimmed,entry,cancel);

            var moved=new List<Tuple<string,string>>();
            var createdDirs=new List<string>();
            cancel.ThrowIfCancellationRequested();
            prepare();
            FileGuard.CreateDirectoryStrict(targetRoot);
            createdDirs.Add(targetRoot);
            try {
                using(FileGuard.HoldDirectory(targetRoot,reportPathErrors:true)) {
                    foreach(string dir in subDirs.Select(d=>d.Path).OrderBy(d=>d.Length)) {
                        cancel.ThrowIfCancellationRequested();
                        string rel=RelativePath(payloadTrimmed,dir);
                        string targetSub=Path.Combine(targetRoot,rel);
                        EnsureParentChain(targetSub);
                        if(!FileGuard.DirectoryExists(targetSub)) {
                            FileGuard.CreateDirectoryStrict(targetSub);
                            createdDirs.Add(targetSub);
                        }
                    }
                    for(int i=0;i<files.Count;i++) {
                        cancel.ThrowIfCancellationRequested();
                        var file=files[i];
                        string rel=RelativePath(payloadTrimmed,file.Path);
                        string targetFile=Path.Combine(targetRoot,rel);
                        EnsureParentChain(targetFile);
                        string dummy;
                        using(var open=FileGuard.OpenForQuarantine(file.Path,file,true)) {
                            MoveOpenFileToDestination(open,targetFile,Convert.ToBase64String(digests[i]),false,cancel,out dummy,stagingPath:RestoreStagingPath(targetFile));
                        }
                        moved.Add(Tuple.Create(file.Path,targetFile));
                    }
                }
            } catch {
                bool allReturned=true;
                for(int i=moved.Count-1;i>=0;i--) {
                    try {RollbackMovedFile(moved[i].Item2,moved[i].Item1);}
                    catch {allReturned=false;}
                }
                if(allReturned) {
                    foreach(string dir in createdDirs.OrderByDescending(d=>d.Length)) {
                        try {
                            if(FileGuard.DirectoryExists(dir))FileGuard.RemoveEmptyDirectorySafe(dir);
                        } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                    }
                }
                throw;
            }
            try {
                foreach(var dir in subDirs.OrderByDescending(d=>d.Path.Length)) {
                    FileGuard.RemoveEmptyDirectorySafe(dir.Path,dir.Id);
                }
                FileGuard.RemoveEmptyDirectorySafe(payloadTrimmed,root.Id);
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception) {
                Trace.TraceWarning("Post-restore empty payload cleanup skipped: {0}",error.Message);
            }
        }

    }
}
