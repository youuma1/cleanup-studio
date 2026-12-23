using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;


namespace CleanupStudio {
    public static class QuarantineKind {
        public const string Duplicate="Duplicate";
        public const string Leftover="Leftover";
        public const string DiskAnalyzer="DiskAnalyzer";
        public const string AiModel="AiModel";
        public const string Downloads="Downloads";
    }

    public sealed class QuarantineEntry {
        public string Id {get;set;}
        public string Kind {get;set;}
        public string OriginalPath {get;set;}
        public string QuarantinedAtUtc {get;set;}
        public long SizeBytes {get;set;}
        public int FileCount {get;set;}
        public bool IsDirectory {get;set;}
        public string GroupId {get;set;}
        public bool IsManifest {get;set;}
        public string Sha256 {get;set;}
    }

    public sealed class QuarantineManifest {
        public int Version {get;set;}
        public QuarantineEntry[] Entries {get;set;}
    }

    internal sealed class QuarantineSummary {
        internal int Count;
        internal long TotalBytes;
        internal string OldestUtc;
    }

    internal sealed partial class QuarantineStore {
        const int ManifestLimit=64*1024*1024;
        internal const long CrossVolumeSafetyMarginBytes=64L*1024*1024;
        internal const long CrossVolumeWarnThresholdBytes=512L*1024*1024;
        internal const long QuarantineSizeHintThresholdBytes=5L*1024*1024*1024;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        static readonly LegacyJson Json=new LegacyJson {MaxJsonLength=ManifestLimit};

        internal readonly string RootDirectory;
        internal readonly string ItemsDirectory;
        internal readonly string ManifestPath;

        internal static string DefaultRoot {
            get {
                return Path.Combine(
                    AppSettings.AppDataDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                    "Quarantine");
            }
        }

        internal static QuarantineStore Default() {
            return new QuarantineStore(DefaultRoot);
        }

        internal QuarantineStore(string rootDirectory) {
            if(String.IsNullOrWhiteSpace(rootDirectory))throw new ArgumentException("Пустой путь корзины приложения.");
            RootDirectory=Path.GetFullPath(rootDirectory);
            ItemsDirectory=Path.Combine(RootDirectory,"items");
            ManifestPath=Path.Combine(RootDirectory,"manifest.json");
        }

        void EnsureStoreLocked() {
            string parent=Path.GetDirectoryName(RootDirectory);
            if(String.IsNullOrEmpty(parent))throw new IOException("Некорректный каталог корзины приложения: "+RootDirectory);
            if(!Directory.Exists(parent))FileGuard.CreateSettingsDirectory(parent);
            using(FileGuard.HoldDirectory(parent,reportPathErrors:true)) {
                FileGuard.CreateSettingsDirectory(RootDirectory);
                FileGuard.ValidateSettingsDirectory(RootDirectory);
                using(FileGuard.HoldDirectory(RootDirectory,reportPathErrors:true)) {
                    FileGuard.CreateSettingsDirectory(ItemsDirectory);
                    FileGuard.ValidateSettingsDirectory(ItemsDirectory);
                }
            }
        }

        internal static bool IsSafeEntryId(string id) {
            if(String.IsNullOrWhiteSpace(id) || id.Length>64)return false;
            for(int i=0;i<id.Length;i++) {
                char c=id[i];
                bool ok=(c>='0' && c<='9') || (c>='a' && c<='z') || (c>='A' && c<='Z') || c=='-' || c=='_';
                if(!ok)return false;
            }
            return true;
        }

        List<QuarantineEntry> LoadManifestLocked(out FileGuard.VerifiedRead existing) {
            existing=null;
            try {
                existing=FileGuard.OpenRegularRead(ManifestPath,true);
            } catch(Win32Exception error) {
                if(error.NativeErrorCode==2 || error.NativeErrorCode==3)return new List<QuarantineEntry>();
                throw;
            }
            try {
                FileGuard.ValidateSettingsFile(existing);
                if(existing.Stream.Length>ManifestLimit)throw new IOException("Манифест корзины приложения превышает допустимый размер.");
                using(var reader=new StreamReader(existing.Stream,Utf8,false,4096,true)) {
                    string text=reader.ReadToEnd().TrimStart('\uFEFF');
                    if(String.IsNullOrWhiteSpace(text))throw new InvalidDataException();
                    var manifest=Json.Deserialize<QuarantineManifest>(text);
                    if(manifest==null || manifest.Version!=1 || manifest.Entries==null)
                        throw new IOException("Некорректный формат манифеста корзины приложения.");
                    var result=new List<QuarantineEntry>();
                    foreach(var e in manifest.Entries) {
                        if(e==null || !IsSafeEntryId(e.Id))throw new IOException("Некорректный идентификатор записи в манифесте корзины приложения.");
                        result.Add(e);
                    }
                    return result;
                }
            } catch {
                existing.Dispose();
                existing=null;
                throw;
            }
        }

        void SaveManifestLocked(List<QuarantineEntry> entries,FileGuard.VerifiedRead existing) {
            var manifest=new QuarantineManifest {Version=1,Entries=entries.ToArray()};
            string json=Json.Serialize(manifest);
            if(Utf8.GetByteCount(json)>ManifestLimit)throw new IOException("Манифест корзины приложения превышает допустимый размер.");
            using(FileGuard.HoldDirectory(RootDirectory,reportPathErrors:true)) {
                string temp=Path.Combine(RootDirectory,"manifest."+Guid.NewGuid().ToString("N")+".tmp");
                try {
                    using(var stream=new FileStream(FileGuard.CreateExclusiveNewFile(temp),FileAccess.Write))
                    using(var writer=new StreamWriter(stream,Utf8,4096,true)) {
                        writer.Write(json);
                        writer.Flush();
                        stream.Flush(true);
                    }
                    FileGuard.PublishSettingsFile(temp,ManifestPath,existing);
                } finally {
                    if(File.Exists(temp)) {
                        try {FileGuard.RemoveFileSafe(temp);} catch {}
                    }
                }
            }
        }

        void SaveManifestStepLocked(List<QuarantineEntry> entries,ref FileGuard.VerifiedRead existing) {
            SaveManifestLocked(entries,existing);
            existing?.Dispose();
            existing=OpenManifestForReplaceLocked();
        }

        FileGuard.VerifiedRead OpenManifestForReplaceLocked() {
            var verified=FileGuard.OpenRegularRead(ManifestPath,true);
            try {FileGuard.ValidateSettingsFile(verified);return verified;}
            catch {verified.Dispose();throw;}
        }

        internal QuarantineEntry[] ListEntries(bool presentOnly=false) {
            if(!Directory.Exists(RootDirectory))return new QuarantineEntry[0];
            using(FileGuard.LockSettings(RootDirectory)) {
                if(!Directory.Exists(RootDirectory))return new QuarantineEntry[0];
                FileGuard.ValidateSettingsDirectory(RootDirectory);
                FileGuard.VerifiedRead existing;
                var list=ReadManifestLocked(out existing);
                using(existing) {
                    if(presentOnly && list.Count!=0) {
                        if(!FileGuard.PathExists(ItemsDirectory))return Array.Empty<QuarantineEntry>();
                        using var lease=FileGuard.HoldDirectory(ItemsDirectory,reportPathErrors:true);
                        // Keep only entries whose payload still exists; the manifest is never
                        // rewritten here, so partial groups remain recoverable.
                        list=list.Where(e=>FileGuard.PathExists(Path.Combine(ItemsDirectory,e.Id))).ToList();
                    }
                    return list.OrderByDescending(e=>e.QuarantinedAtUtc,StringComparer.Ordinal).ToArray();
                }
            }
        }

        internal QuarantineSummary GetSummary() {
            return Summarize(ListEntries());
        }

        internal static QuarantineSummary Summarize(QuarantineEntry[] entries) {
            long total=0;
            foreach(var e in entries)total+=e.SizeBytes;
            return new QuarantineSummary {Count=entries.Length,TotalBytes=total,OldestUtc=entries.Select(e=>e.QuarantinedAtUtc).OrderBy(d=>d,StringComparer.Ordinal).FirstOrDefault()};
        }

        internal QuarantineEntry[] GetExpiredEntries(int ttlDays,DateTime utcNow) {
            return GetExpiredEntries(ListEntries(),ttlDays,utcNow);
        }

        internal static QuarantineEntry[] GetExpiredEntries(IEnumerable<QuarantineEntry> entries,int ttlDays,DateTime utcNow) {
            if(entries==null || ttlDays<=0)return new QuarantineEntry[0];
            DateTime now=utcNow.Kind==DateTimeKind.Utc?utcNow:utcNow.ToUniversalTime();
            DateTime cutoff=now.AddDays(-ttlDays);
            var expired=new List<QuarantineEntry>();
            foreach(var entry in entries) {
                if(entry==null || String.IsNullOrWhiteSpace(entry.QuarantinedAtUtc))continue;
                DateTime parsed;
                if(DateTime.TryParse(entry.QuarantinedAtUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out parsed)) {
                    DateTime entryUtc=parsed.Kind==DateTimeKind.Utc?parsed:parsed.ToUniversalTime();
                    if(entryUtc<cutoff)expired.Add(entry);
                }
            }
            return expired.ToArray();
        }

        internal static bool IsDifferentVolume(string pathA,string pathB) {
            if(String.IsNullOrWhiteSpace(pathA) || String.IsNullOrWhiteSpace(pathB))return false;
            try {
                string rootA=Path.GetPathRoot(FileGuard.StripExtendedPrefix(pathA));
                string rootB=Path.GetPathRoot(FileGuard.StripExtendedPrefix(pathB));
                if(String.IsNullOrEmpty(rootA) || String.IsNullOrEmpty(rootB))return false;
                return !String.Equals(rootA,rootB,StringComparison.OrdinalIgnoreCase);
            } catch(ArgumentException) {return false;}
        }

        internal static void CheckCrossVolumeFreeSpace(long requiredBytes,long availableFreeBytes,string targetDriveLabel) {
            long safeRequired=Math.Max(0L,requiredBytes);
            long needed=safeRequired>Int64.MaxValue-CrossVolumeSafetyMarginBytes
                ?Int64.MaxValue
                :safeRequired+CrossVolumeSafetyMarginBytes;
            if(availableFreeBytes<needed) {
                string drive=String.IsNullOrWhiteSpace(targetDriveLabel)?"целевом диске":"диске "+targetDriveLabel;
                throw new IOException("Недостаточно свободного места на "+drive+" для переноса между томами: требуется "+
                    Engine.Size(needed)+" (с запасом 64 МиБ), свободно "+Engine.Size(Math.Max(0L,availableFreeBytes))+".");
            }
        }

        internal static void EnsureCrossVolumeFreeSpace(string targetDirectory,long requiredBytes) {
            if(String.IsNullOrWhiteSpace(targetDirectory))return;
            string root=Path.GetPathRoot(FileGuard.StripExtendedPrefix(targetDirectory));
            if(String.IsNullOrEmpty(root))return;
            long availableFree=-1;
            string driveLabel=null;
            try {
                var drive=new DriveInfo(root);
                if(drive.IsReady) {
                    availableFree=drive.AvailableFreeSpace;
                    driveLabel=drive.Name.TrimEnd('\\');
                }
            } catch(ArgumentException) {return;}
            catch(UnauthorizedAccessException) {return;}
            catch(DriveNotFoundException) {return;}
            catch(IOException) {return;}
            if(availableFree>=0) {
                CheckCrossVolumeFreeSpace(requiredBytes,availableFree,driveLabel);
            }
        }

        internal static bool IsSystemRestoreTarget(string normalizedDir) {
            string clean=FileGuard.StripExtendedPrefix(normalizedDir).TrimEnd('\\');
            if(clean.Length<=2)return true;
            string[] forbidden={
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            };
            foreach(string f in forbidden) {
                if(String.IsNullOrWhiteSpace(f))continue;
                string fClean=f.TrimEnd('\\');
                if(String.Equals(clean,fClean,StringComparison.OrdinalIgnoreCase) ||
                    clean.StartsWith(fClean+"\\",StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if(clean.IndexOf("\\System Volume Information",StringComparison.OrdinalIgnoreCase)>=0)return true;
            return false;
        }

        static byte[] HashStream(Stream stream,CancellationToken cancel) {
            using(var sha=SHA256.Create()) {
                var buffer=new byte[65536];
                int count;
                while((count=stream.Read(buffer,0,buffer.Length))>0) {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer,0,count,buffer,0);
                }
                sha.TransformFinalBlock(buffer,0,0);
                cancel.ThrowIfCancellationRequested();
                return sha.Hash;
            }
        }

        static string ToHex(byte[] hash) {
            return BitConverter.ToString(hash).Replace("-","").ToLowerInvariant();
        }

        static void MoveOpenFileToDestination(FileGuard.QuarantinableFile source,string destination,
            string expectedBase64Hash,bool forceCrossVolume,CancellationToken cancel,out string sha256Hex,
            Action<long,long> onBytesProgress=null,Action<string> prepare=null,Action verifyReferences=null) {
            using(var stream=new FileStream(source.Handle,FileAccess.Read,65536)) {
                byte[] sourceDigest=HashStream(stream,cancel);
                if(expectedBase64Hash!=null) {
                    if(Convert.ToBase64String(sourceDigest)!=expectedBase64Hash)
                        throw new IOException("Содержимое файла изменилось после проверки: "+source.NormalizedPath);
                    if(NamedStreams.Inspect(source.Handle)!=StreamState.DefaultOnly)
                        throw new IOException("Обнаружены дополнительные потоки данных (ADS): "+source.NormalizedPath);
                }
                sha256Hex=ToHex(sourceDigest);
                prepare?.Invoke(sha256Hex);
                string targetDir=Path.GetDirectoryName(destination);
                using(var targetLease=FileGuard.HoldDirectory(targetDir,reportPathErrors:true)) {
                    if(!forceCrossVolume && source.Volume==targetLease.Volume) {
                        verifyReferences?.Invoke();
                        if(FileGuard.RenameOpenHandle(source.Handle,destination,false))return;
                    }
                    EnsureCrossVolumeFreeSpace(targetDir,source.Length);
                    CopyAndDeleteCrossVolume(source,stream,sourceDigest,destination,cancel,onBytesProgress,verifyReferences);
                }
            }
        }

        static void CopyAndDeleteCrossVolume(FileGuard.QuarantinableFile source,FileStream sourceStream,
            byte[] expectedDigest,string destination,CancellationToken cancel,Action<long,long> onBytesProgress=null,Action verifyReferences=null) {
            sourceStream.Seek(0,SeekOrigin.Begin);
            long copied=0;
            using(var destHandle=FileGuard.CreateExclusiveNewFile(destination)) {
                bool committed=false;
                try {
                    using(var dest=new FileStream(destHandle,FileAccess.ReadWrite,65536)) {
                        var buffer=new byte[65536];
                        int count;
                        while((count=sourceStream.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            dest.Write(buffer,0,count);
                            copied+=count;
                            if(onBytesProgress!=null)onBytesProgress(copied,source.Length);
                        }
                        dest.Flush(true);
                        if(copied!=source.Length || dest.Length!=source.Length)
                            throw new IOException("Размер скопированного файла не совпадает с исходным: "+source.NormalizedPath);
                        dest.Seek(0,SeekOrigin.Begin);
                        byte[] writtenDigest=HashStream(dest,cancel);
                        if(!writtenDigest.SequenceEqual(expectedDigest))
                            throw new IOException("Контрольная сумма SHA-256 не совпала при переносе между томами.");
                        verifyReferences?.Invoke();
                        FileGuard.ClearReadOnlyOnHandle(source.Handle,source.Attributes,source.NormalizedPath);
                        FileGuard.DeleteOpenHandle(source.Handle);
                        committed=true;
                    }
                } catch {
                    if(!committed) {
                        try {
                            if(!destHandle.IsClosed && !destHandle.IsInvalid)FileGuard.DeleteOpenHandle(destHandle);
                            else if(FileGuard.PathExists(destination))FileGuard.RemoveFileSafe(destination);
                        } catch {}
                    }
                    throw;
                }
            }
        }

        internal static Exception EnrichLockError(Exception error,string path,ref int lockLookups,int maxLockLookups) {
            if(error==null || !ProcessOwner.IsLockError(error) || lockLookups>=maxLockLookups)return error;
            lockLookups++;
            string reason=ProcessOwner.FormatLockReason(path);
            if(reason==null)return error;
            return new IOException(reason+" ("+FileGuard.StripExtendedPrefix(path)+")",error);
        }

        internal QuarantineEntry QuarantineFile(ScanEntry entry,string expectedHash,string kind,CancellationToken cancel,bool resolveLockOwner=true,Action<long,long> onBytesProgress=null,string groupId=null,bool isManifest=false,Action verifyReferences=null) {
            if(entry==null || entry.Directory)throw new ArgumentException("Ожидался файл.");
            return QuarantineFileCore(entry.Path,entry,expectedHash,kind,false,false,resolveLockOwner,cancel,onBytesProgress,groupId,isManifest,verifyReferences);
        }

        internal QuarantineEntry QuarantineFile(string path,string kind,CancellationToken cancel,bool forceCrossVolume=false,bool resolveLockOwner=true,Action<long,long> onBytesProgress=null) {
            return QuarantineFileCore(path,null,null,kind,false,forceCrossVolume,resolveLockOwner,cancel,onBytesProgress);
        }

        QuarantineEntry QuarantineFileCore(string path,ScanEntry expected,string expectedHash,string kind,
            bool allowReadOnly,bool forceCrossVolume,bool resolveLockOwner,CancellationToken cancel,Action<long,long> onBytesProgress=null,string groupId=null,bool isManifest=false,Action verifyReferences=null) {
            cancel.ThrowIfCancellationRequested();
            string normalized=FileGuard.NormalizePath(path);
            ProtectedPaths.EnsureFileAllowed(normalized);
            string id=Guid.NewGuid().ToString("N");
            string destination=Path.Combine(ItemsDirectory,id);
            string sha256Hex;
            QuarantineEntry record=null;

            using(FileGuard.LockSettings(RootDirectory)) {
                using var single=batch==null?BeginBatch():null;
                int lockLookups=0;
                try {
                    using(var source=FileGuard.OpenForQuarantine(normalized,expected,allowReadOnly)) {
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
                            batch.Prepare(record);
                        },verifyReferences);
                    }
                } catch(Exception error) {
                    if(resolveLockOwner && (error is Win32Exception || error is IOException)) {
                        var enriched=EnrichLockError(error,normalized,ref lockLookups,1);
                        if(!Object.ReferenceEquals(enriched,error))throw enriched;
                    }
                    throw;
                }
                batch.Moved(record);
                return record;
            }
        }

        internal QuarantineEntry QuarantineDirectory(ScanEntry rootEntry,Action<ScanEntry> validateItem,CancellationToken cancel,string kind=QuarantineKind.Leftover) {
            if(rootEntry==null || !rootEntry.Directory)throw new ArgumentException("Ожидался каталог.");
            cancel.ThrowIfCancellationRequested();
            string rootPath=FileGuard.NormalizePath(rootEntry.Path);
            string rootTrimmed=rootPath.TrimEnd('\\');
            string[] protectedRoots=ProtectedPaths.ProtectedVirtualDiskRoots();
            ProtectedPaths.EnsureDirectoryAllowed(rootTrimmed,protectedRoots);

            string id=Guid.NewGuid().ToString("N");
            string destRoot=Path.Combine(ItemsDirectory,id);
            var subDirs=new List<string>();
            var files=new List<ScanEntry>();
            var moved=new List<Tuple<string,string>>();
            QuarantineEntry record=null;

            using(FileGuard.LockSettings(RootDirectory)) {
                using var single=batch==null?BeginBatch():null;
                uint rootVolume,rootHigh,rootLow;
                var rootLease=FileGuard.HoldDirectory(rootPath,reportPathErrors:true);
                bool destCreated=false;
                try {
                    if(rootEntry.HasIdentity && (rootEntry.Volume!=rootLease.Volume ||
                        rootEntry.IndexHigh!=rootLease.High || rootEntry.IndexLow!=rootLease.Low || rootEntry.Written!=default && rootEntry.Written!=rootLease.Written))
                        throw new IOException("changedSinceScan");
                    rootVolume=rootLease.Volume;
                    rootHigh=rootLease.High;
                    rootLow=rootLease.Low;

                    var totals=new ScanTotals();
                    foreach(var item in FastScanner.Walk(rootPath,totals,cancel,false,false,DateTime.MinValue,true)) {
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
                        if(rootVolume!=itemsLease.Volume) {
                            long plannedBytes=files.Sum(f=>f.Length);
                            EnsureCrossVolumeFreeSpace(ItemsDirectory,plannedBytes);
                        }
                        record=new QuarantineEntry {
                            Id=id,Kind=kind??QuarantineKind.Leftover,OriginalPath=FileGuard.StripExtendedPrefix(rootTrimmed),
                            QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=files.Sum(f=>f.Length),
                            FileCount=files.Count,IsDirectory=true
                        };
                        batch.Prepare(record);
                        FileGuard.CreateDirectoryStrict(destRoot);
                        destCreated=true;
                    }
                    int lockLookups=0;
                    const int MaxDirectoryLockLookups=5;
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
                        string dummyHash;
                        try {
                            using(var open=FileGuard.OpenForQuarantine(file.Path,file,true)) {
                                MoveOpenFileToDestination(open,targetFile,null,false,cancel,out dummyHash);

                            }
                        } catch(Exception error) {
                            if(error is Win32Exception || error is IOException) {
                                var enriched=EnrichLockError(error,file.Path,ref lockLookups,MaxDirectoryLockLookups);
                                if(!Object.ReferenceEquals(enriched,error))throw enriched;
                            }
                            throw;
                        }
                        moved.Add(Tuple.Create(file.Path,targetFile));
                    }
                    foreach(string dir in subDirs.OrderByDescending(d=>d.Length)) {
                        FileGuard.RemoveEmptyDirectorySafe(dir);
                    }
                    rootLease.Dispose();
                    rootLease=null;
                    FileGuard.RemoveEmptyDirectorySafe(rootPath,rootVolume,rootHigh,rootLow);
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

        internal QuarantineEntry RestoreEntry(string id,CancellationToken cancel) {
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
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var selected=entries[index];
                    var group=entries.Where(e=>e==selected||(!string.IsNullOrEmpty(selected.GroupId)&&e.GroupId==selected.GroupId))
                        .OrderBy(e=>e.IsManifest).ToArray();
                    foreach(var entry in group) {
                        cancel.ThrowIfCancellationRequested();
                        string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                        string targetPath=FileGuard.NormalizePath(entry.OriginalPath);
                        bool payloadExists=FileGuard.PathExists(payloadPath);
                        bool targetExists=FileGuard.PathExists(targetPath);

                        if(!payloadExists) {
                            if(targetExists&&IsRestoredContent(entry,targetPath)) {
                                if(entries.Remove(entry))SaveManifestStepLocked(entries,ref existing);
                                try {Log("Restored "+entry.Id);} catch {}
                                continue;
                            }
                            if(targetExists)throw new IOException("restoreConflict");
                            throw new IOException("missingQuarantinePayload");
                        }
                        if(targetExists)
                            throw new IOException("restoreConflict");
                        Log("Prepared "+Json.Serialize(entry));
                        string targetParent=Path.GetDirectoryName(targetPath);
                        EnsureSafeTargetDirectory(targetParent);
                        using(FileGuard.HoldDirectory(targetParent,reportPathErrors:true)) {
                            if(FileGuard.PathExists(targetPath))
                                throw new IOException("restoreConflict");
                            if(!entry.IsDirectory) {
                                string restoredHash;
                                using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                    MoveOpenFileToDestination(open,targetPath,entry.Sha256==null?null:Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash);
                                }
                            } else {
                                RestoreDirectoryTree(payloadPath,targetPath,cancel);
                            }
                        }
                        entries.Remove(entry);
                        SaveManifestStepLocked(entries,ref existing);
                        try {Log("Restored "+entry.Id);} catch {}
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

        internal QuarantineEntry RestoreEntryTo(string id,string targetParentDir,CancellationToken cancel) {
            if(!IsSafeEntryId(id))throw new ArgumentException("Некорректный идентификатор записи корзины приложения.");
            if(String.IsNullOrWhiteSpace(targetParentDir) || !FileGuard.IsAbsoluteDrivePath(targetParentDir))
                throw new ArgumentException("Укажите корректную локальную папку назначения.");
            cancel.ThrowIfCancellationRequested();

            string normalizedParent=FileGuard.NormalizePath(targetParentDir).TrimEnd('\\');
            if(IsSystemRestoreTarget(normalizedParent))
                throw new IOException("Восстановление в системный каталог запрещено: "+FileGuard.StripExtendedPrefix(normalizedParent));

            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var entry=entries[index];
                    if(!string.IsNullOrEmpty(entry.GroupId))throw new IOException("groupRequiresOriginalLocation");
                    string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                    string itemName=Path.GetFileName((entry.OriginalPath??"").TrimEnd('\\','/'));
                    if(String.IsNullOrWhiteSpace(itemName))
                        throw new IOException("Не удалось определить имя восстанавливаемого объекта.");

                    using(var parentLease=FileGuard.HoldDirectory(normalizedParent,reportPathErrors:true)) {
                        string targetPath=Path.Combine(normalizedParent,itemName);
                        if(FileGuard.PathExists(targetPath))
                            throw new IOException("Невозможно восстановить: в выбранной папке уже существует объект «"+itemName+"».");

                        if(IsDifferentVolume(payloadPath,normalizedParent)) {
                            EnsureCrossVolumeFreeSpace(normalizedParent,entry.SizeBytes);
                        }

                        if(!entry.IsDirectory) {
                            string restoredHash;
                            using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                MoveOpenFileToDestination(open,targetPath,entry.Sha256==null?null:Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash);
                            }
                        } else {
                            RestoreDirectoryTree(payloadPath,targetPath,cancel);
                        }
                    }

                    entries.RemoveAt(index);
                    SaveManifestLocked(entries,existing);
                    return entry;
                }
            }
        }

        internal void PurgeEntry(string id,CancellationToken cancel,QuarantineEntry[] expected=null,int days=0) {
            if(!IsSafeEntryId(id))throw new ArgumentException("Некорректный идентификатор записи корзины приложения.");
            cancel.ThrowIfCancellationRequested();
            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    int index=entries.FindIndex(e=>String.Equals(e.Id,id,StringComparison.OrdinalIgnoreCase));
                    if(index<0)throw new IOException("Запись корзины приложения не найдена: "+id);
                    var entry=entries[index];
                    var group=entries.Where(x=>x==entry||(!string.IsNullOrEmpty(entry.GroupId)&&entry.GroupId==x.GroupId)).ToArray();
                    if(expected!=null && (expected.Length!=group.Length || group.Any(m=>!expected.Any(e=>
                        e.Id==m.Id && e.SizeBytes==m.SizeBytes && e.FileCount==m.FileCount &&
                        e.QuarantinedAtUtc==m.QuarantinedAtUtc && e.OriginalPath==m.OriginalPath))))
                        throw new IOException("Quarantine selection changed");
                    if(days>0 && GetExpiredEntries(group,days,DateTime.UtcNow).Length!=group.Length)
                        throw new IOException("Quarantine selection is too recent");
                    var removed=new HashSet<string>();
                    try {
                        foreach(var member in group){
                            PurgePayloadSafe(Path.Combine(ItemsDirectory,member.Id),member.IsDirectory,cancel);
                            removed.Add(member.Id);
                        }
                    } finally {
                        entries.RemoveAll(x=>removed.Contains(x.Id));
                        if(removed.Count>0)SaveManifestLocked(entries,existing);
                    }
                }
            }
        }

        internal int PurgeAll(CancellationToken cancel) {
            if(!Directory.Exists(RootDirectory))return 0;
            using(FileGuard.LockSettings(RootDirectory)) {
                EnsureStoreLocked();
                FileGuard.VerifiedRead existing;
                var entries=ReadManifestLocked(out existing);
                using(existing) {
                    if(entries.Count==0)return 0;
                    var remaining=new List<QuarantineEntry>();
                    int purged=0;
                    Exception firstError=null;
                    foreach(var entry in entries) {
                        if(cancel.IsCancellationRequested) {
                            remaining.Add(entry);
                            continue;
                        }
                        try {
                            string payloadPath=Path.Combine(ItemsDirectory,entry.Id);
                            PurgePayloadSafe(payloadPath,entry.IsDirectory,cancel);
                            purged++;
                        } catch(Exception error) {
                            if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                            if(firstError==null)firstError=error;
                            remaining.Add(entry);
                        }
                    }
                    SaveManifestLocked(remaining,existing);
                    if(firstError!=null)throw firstError;
                    return purged;
                }
            }
        }

        static void RestoreDirectoryTree(string payloadRoot,string targetRoot,CancellationToken cancel) {
            string payloadTrimmed=FileGuard.NormalizePath(payloadRoot).TrimEnd('\\');
            var totals=new ScanTotals();
            var subDirs=new List<string>();
            var files=new List<ScanEntry>();
            foreach(var item in FastScanner.Walk(payloadTrimmed,totals,cancel,false,false,DateTime.MinValue,true)) {
                if(totals.FirstError!=null)throw totals.FirstError;
                if(totals.Skipped!=0)throw new IOException("Обнаружен недопустимый объект внутри корзины приложения.");
                if(item.Directory)subDirs.Add(item.Path);
                else files.Add(item);
            }
            if(totals.FirstError!=null)throw totals.FirstError;
            if(totals.Errors!=0 || totals.Skipped!=0)throw new IOException("Не удалось прочитать содержимое каталога в корзине приложения.");

            var moved=new List<Tuple<string,string>>();
            var createdDirs=new List<string>();
            FileGuard.CreateDirectoryStrict(targetRoot);
            createdDirs.Add(targetRoot);
            try {
                using(FileGuard.HoldDirectory(targetRoot,reportPathErrors:true)) {
                    foreach(string dir in subDirs.OrderBy(d=>d.Length)) {
                        cancel.ThrowIfCancellationRequested();
                        string rel=RelativePath(payloadTrimmed,dir);
                        string targetSub=Path.Combine(targetRoot,rel);
                        EnsureParentChain(targetSub);
                        if(!FileGuard.DirectoryExists(targetSub)) {
                            FileGuard.CreateDirectoryStrict(targetSub);
                            createdDirs.Add(targetSub);
                        }
                    }
                    foreach(var file in files) {
                        cancel.ThrowIfCancellationRequested();
                        string rel=RelativePath(payloadTrimmed,file.Path);
                        string targetFile=Path.Combine(targetRoot,rel);
                        EnsureParentChain(targetFile);
                        string dummy;
                        using(var open=FileGuard.OpenForQuarantine(file.Path,file,true)) {
                            MoveOpenFileToDestination(open,targetFile,null,false,cancel,out dummy);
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
                        } catch {}
                    }
                }
                throw;
            }
            foreach(string dir in subDirs.OrderByDescending(d=>d.Length)) {
                FileGuard.RemoveEmptyDirectorySafe(dir);
            }
            FileGuard.RemoveEmptyDirectorySafe(payloadTrimmed);
        }

        static void PurgePayloadSafe(string payloadPath,bool isDirectory,CancellationToken cancel) {
            if(!FileGuard.PathExists(payloadPath))return;
            if(!isDirectory) {
                FileGuard.RemoveFileSafe(payloadPath);
                return;
            }
            PurgeDirectoryTreeSafe(payloadPath,cancel);
        }

        static void PurgeDirectoryTreeSafe(string directoryPath,CancellationToken cancel) {
            if(!FileGuard.PathExists(directoryPath))return;
            string trimmed=FileGuard.NormalizePath(directoryPath).TrimEnd('\\');
            var totals=new ScanTotals();
            var subDirs=new List<string>();
            var files=new List<string>();
            foreach(var item in FastScanner.Walk(trimmed,totals,cancel,false,false,DateTime.MinValue,true)) {
                if(totals.FirstError!=null)throw totals.FirstError;
                if(totals.Skipped!=0)throw new IOException("Обнаружен недопустимый объект внутри корзины приложения: "+trimmed);
                if(item.Directory)subDirs.Add(item.Path);
                else files.Add(item.Path);
            }
            if(totals.FirstError!=null)throw totals.FirstError;
            if(totals.Errors!=0 || totals.Skipped!=0)throw new IOException("Не удалось очистить каталог в корзине приложения: "+trimmed);
            foreach(string file in files) {
                cancel.ThrowIfCancellationRequested();
                FileGuard.RemoveFileSafe(file);
            }
            foreach(string dir in subDirs.OrderByDescending(d=>d.Length)) {
                cancel.ThrowIfCancellationRequested();
                FileGuard.RemoveEmptyDirectorySafe(dir);
            }
            FileGuard.RemoveEmptyDirectorySafe(trimmed);
        }

        static void EnsureSafeTargetDirectory(string directory) {
            string normalized=FileGuard.NormalizePath(directory);
            var missing=new Stack<string>();
            string current=normalized;
            while(!String.IsNullOrEmpty(current) && !FileGuard.DirectoryExists(current)) {
                if(FileGuard.PathExists(current))
                    throw new IOException("На пути восстановления находится файл вместо каталога: "+current);
                missing.Push(current);
                string parent=Path.GetDirectoryName(current);
                if(String.Equals(parent,current,StringComparison.OrdinalIgnoreCase))break;
                current=parent;
            }
            if(String.IsNullOrEmpty(current))throw new IOException("Некорректный путь восстановления: "+directory);
            var leases=new List<FileGuard.DirectoryLease>();
            try {
                leases.Add(FileGuard.HoldDirectory(current,reportPathErrors:true));
                while(missing.Count>0) {
                    string create=missing.Pop();
                    FileGuard.CreateDirectoryStrict(create);
                    leases.Add(FileGuard.HoldDirectory(create,reportPathErrors:true));
                }
            } finally {
                for(int i=leases.Count-1;i>=0;i--)leases[i].Dispose();
            }
        }

        static void EnsureParentChain(string filePath) {
            string parent=Path.GetDirectoryName(filePath);
            if(!String.IsNullOrEmpty(parent) && !FileGuard.DirectoryExists(parent))
                EnsureSafeTargetDirectory(parent);
        }

        static string RelativePath(string rootTrimmed,string fullPath) {
            string norm=FileGuard.NormalizePath(fullPath);
            if(norm.Length<=rootTrimmed.Length+1 || !norm.StartsWith(rootTrimmed+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Путь выходит за пределы каталога: "+fullPath);
            return norm.Substring(rootTrimmed.Length+1);
        }

        static void RollbackMovedFile(string sourceInQuarantine,string originalPath) {
            if(!FileGuard.PathExists(sourceInQuarantine))return;
            string dummy;
            using(var open=FileGuard.OpenForQuarantine(sourceInQuarantine,null,true)) {
                MoveOpenFileToDestination(open,originalPath,null,false,CancellationToken.None,out dummy);
            }
        }

        static void RollbackDirectoryMove(string rootTrimmed,List<string> subDirs,List<Tuple<string,string>> moved,string destRoot) {
            try {
                if(!FileGuard.DirectoryExists(rootTrimmed))EnsureSafeTargetDirectory(rootTrimmed);
                foreach(string dir in subDirs.OrderBy(d=>d.Length)) {
                    if(!FileGuard.DirectoryExists(dir)) {
                        try {EnsureSafeTargetDirectory(dir);} catch {}
                    }
                }
                bool allRestored=true;
                for(int i=moved.Count-1;i>=0;i--) {
                    try {RollbackMovedFile(moved[i].Item2,moved[i].Item1);}
                    catch {allRestored=false;}
                }
                if(allRestored) {
                    try {PurgeDirectoryTreeSafe(destRoot,CancellationToken.None);} catch {}
                }
            } catch {}
        }
    }
}
