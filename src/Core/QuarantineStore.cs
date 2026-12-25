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
        internal long Files;
        internal DateTime NewestUtc=DateTime.MinValue;
        internal bool OlderThan(int days,DateTime utcNow)=>Count>0&&days>0&&NewestUtc<utcNow.AddDays(-days);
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
                try {
                    var manifest=JsonSerializer.Deserialize<QuarantineManifest>(existing.Stream,LegacyJson.Options);
                    if(manifest==null || manifest.Version!=1 || manifest.Entries==null)
                        throw new IOException("Некорректный формат манифеста корзины приложения.");
                    var result=new List<QuarantineEntry>(manifest.Entries.Length);
                    var ids=new HashSet<string>(manifest.Entries.Length,StringComparer.OrdinalIgnoreCase);
                    foreach(var e in manifest.Entries) {
                        if(e==null || !IsSafeEntryId(e.Id))throw new IOException("Некорректный идентификатор записи в манифесте корзины приложения.");
                        if(!ids.Add(e.Id)||e.SizeBytes<0||e.FileCount<0)throw new IOException("invalidManifestEntry");
                        result.Add(e);
                    }
                    return result;
                } catch(JsonException error){throw new InvalidDataException("invalidManifest",error);}
            } catch {
                existing.Dispose();
                existing=null;
                throw;
            }
        }

        void SaveManifestLocked(List<QuarantineEntry> entries,FileGuard.VerifiedRead existing) {
            var manifest=new QuarantineManifest {Version=1,Entries=entries.ToArray()};
            string json=LegacyJson.Serialize(manifest);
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

        internal QuarantineEntry[] ListEntries(bool presentOnly=false)=>ListEntries(out _,presentOnly,true);

        // Audit/report callers must not replay journals or rewrite the manifest.
        internal QuarantineEntry[] ListEntries(out bool pendingRecovery,bool presentOnly=false,bool recover=false) {
            pendingRecovery=false;
            if(!Directory.Exists(RootDirectory))return [];
            using(FileGuard.LockSettings(RootDirectory)) {
                if(!Directory.Exists(RootDirectory))return [];
                FileGuard.ValidateSettingsDirectory(RootDirectory);
                FileGuard.VerifiedRead existing;
                var list=recover?ReadManifestLocked(out existing):LoadManifestLocked(out existing);
                using(existing) {
                    pendingRecovery=HasUnresolvedJournal;
                    if(presentOnly && list.Count!=0) {
                        if(!FileGuard.ExistsForRecovery(ItemsDirectory))return Array.Empty<QuarantineEntry>();
                        using var lease=FileGuard.HoldDirectory(ItemsDirectory,reportPathErrors:true);
                        // Keep only entries whose payload still exists; the manifest is never
                        // rewritten here, so partial groups remain recoverable.
                        list=list.Where(e=>FileGuard.ExistsForRecovery(Path.Combine(ItemsDirectory,e.Id))).ToList();
                    }
                    return list.OrderByDescending(e=>e.QuarantinedAtUtc,StringComparer.Ordinal).ToArray();
                }
            }
        }

        // The dashboard never replays journals, orders entries or exposes individual paths.
        internal (long Count,long Bytes) ReadTotals(){
            if(!Directory.Exists(RootDirectory))return default;
            using var guard=FileGuard.LockSettings(RootDirectory);
            FileGuard.ValidateSettingsDirectory(RootDirectory);
            var entries=LoadManifestLocked(out var manifest);
            using(manifest){
                if(entries.Count==0||!FileGuard.ExistsForRecovery(ItemsDirectory))return default;
                using var lease=FileGuard.HoldDirectory(ItemsDirectory,reportPathErrors:true);
                long count=0,bytes=0;
                foreach(var entry in entries){
                    if(!FileGuard.ExistsForRecovery(Path.Combine(ItemsDirectory,entry.Id)))continue;
                    count++;
                    bytes=checked(bytes+entry.SizeBytes);
                }
                return (count,bytes);
            }
        }

        internal QuarantineSummary GetSummary() {
            return Summarize(ListEntries());
        }

        static bool TryReadDigits(ReadOnlySpan<char> value,int start,int count,out int result){
            result=0;
            for(int i=0;i<count;i++){
                uint d=(uint)(value[start+i]-'0');
                if(d>9u)return false;
                result=result*10+(int)d;
            }
            return true;
        }

        // Fast zero-allocation parser for canonical ISO 8601 UTC timestamps ("YYYY-MM-DDTHH:MM:SS(.f{1,7})Z").
        internal static bool TryParseIsoUtc(ReadOnlySpan<char> value,out DateTime utc){
            utc=default;
            if(value.Length<20||value.Length==21||value.Length>28)return false;
            if(value[4]!='-'||value[7]!='-'||value[10]!='T'||value[13]!=':'||value[16]!=':'||value[^1]!='Z')return false;
            if(!TryReadDigits(value,0,4,out int year)||year<1||year>9999)return false;
            if(!TryReadDigits(value,5,2,out int month)||month<1||month>12)return false;
            if(!TryReadDigits(value,8,2,out int day)||day<1||day>DateTime.DaysInMonth(year,month))return false;
            if(!TryReadDigits(value,11,2,out int hour)||hour>23)return false;
            if(!TryReadDigits(value,14,2,out int minute)||minute>59)return false;
            if(!TryReadDigits(value,17,2,out int second)||second>59)return false;
            long ticks=0;
            if(value.Length>20){
                if(value[19]!='.')return false;
                int fracDigits=value.Length-21;
                int frac=0;
                if(!TryReadDigits(value,20,fracDigits,out frac))return false;
                int scale=1;
                for(int i=fracDigits;i<7;i++)scale*=10;
                ticks=(long)frac*scale;
            }
            utc=new DateTime(year,month,day,hour,minute,second,DateTimeKind.Utc).AddTicks(ticks);
            return true;
        }

        internal static QuarantineSummary Summarize(QuarantineEntry[] entries) {
            var result=new QuarantineSummary{Count=entries.Length};
            foreach(var entry in entries){
                result.TotalBytes=checked(result.TotalBytes+entry.SizeBytes);
                result.Files=checked(result.Files+entry.FileCount);
                if(result.OldestUtc==null||String.CompareOrdinal(entry.QuarantinedAtUtc,result.OldestUtc)<0)
                    result.OldestUtc=entry.QuarantinedAtUtc;
                // An invalid timestamp excludes the entire group from age-based removal.
                DateTime stampUtc;
                if(entry.QuarantinedAtUtc!=null&&TryParseIsoUtc(entry.QuarantinedAtUtc.AsSpan(),out var fastUtc)){
                    stampUtc=fastUtc;
                }else if(DateTime.TryParseExact(entry.QuarantinedAtUtc,"O",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var stamp) ||
                         DateTime.TryParse(entry.QuarantinedAtUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out stamp)){
                    stampUtc=stamp.ToUniversalTime();
                }else{
                    result.NewestUtc=DateTime.MaxValue;
                    continue;
                }
                if(stampUtc>result.NewestUtc)result.NewestUtc=stampUtc;
            }
            return result;
        }

        internal QuarantineEntry[] GetExpiredEntries(int ttlDays,DateTime utcNow) {
            return GetExpiredEntries(ListEntries(),ttlDays,utcNow);
        }

        internal static QuarantineEntry[] GetExpiredEntries(IEnumerable<QuarantineEntry> entries,int ttlDays,DateTime utcNow) {
            if(entries==null || ttlDays<=0)return [];
            DateTime now=utcNow.Kind==DateTimeKind.Utc?utcNow:utcNow.ToUniversalTime();
            DateTime cutoff=now.AddDays(-ttlDays);
            var expired=new List<QuarantineEntry>();
            foreach(var entry in entries) {
                if(entry==null || String.IsNullOrWhiteSpace(entry.QuarantinedAtUtc))continue;
                if(TryParseIsoUtc(entry.QuarantinedAtUtc.AsSpan(),out var entryUtc)){
                    if(entryUtc<cutoff)expired.Add(entry);
                }else if(DateTime.TryParse(entry.QuarantinedAtUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var parsed)) {
                    entryUtc=parsed.Kind==DateTimeKind.Utc?parsed:parsed.ToUniversalTime();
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
            if(clean.Contains("\\System Volume Information",StringComparison.OrdinalIgnoreCase))return true;
            return false;
        }

        static byte[] HashStream(Stream stream,CancellationToken cancel) {
            const int BufferSize=262144;
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
            try {
                int count;
                while((count=stream.Read(buffer,0,BufferSize))>0){
                    cancel.ThrowIfCancellationRequested();
                    sha.AppendData(buffer,0,count);
                }
                cancel.ThrowIfCancellationRequested();
                return sha.GetHashAndReset();
            } finally {ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
        }

        static string ToHex(byte[] hash) {
            return Convert.ToHexStringLower(hash);
        }

        string PurgeJournalPath=>Path.Combine(RootDirectory,"purge.log");

        sealed class PurgeJournalRecord {
            public string Id {get;set;}
            public Dictionary<string,string> Files {get;set;}
            public string[] Directories {get;set;}
            public string LegacyDigest {get;set;}
        }

        Dictionary<string,PurgeJournalRecord> ReadPurgeJournalLocked() {
            var map=new Dictionary<string,PurgeJournalRecord>(StringComparer.OrdinalIgnoreCase);
            if(!FileGuard.ExistsForRecovery(PurgeJournalPath))return map;
            using var file=FileGuard.OpenRegularRead(PurgeJournalPath,true);
            FileGuard.ValidateSettingsFile(file);
            if(file.Stream.Length>ManifestLimit)throw new IOException("purgeLimit");
            var records=JsonSerializer.Deserialize<PurgeJournalRecord[]>(file.Stream,LegacyJson.Options);
            if(records==null)throw new InvalidDataException("invalidPurge");
            foreach(var rec in records) {
                if(rec==null||!IsSafeEntryId(rec.Id)||rec.Files==null||map.ContainsKey(rec.Id))
                    throw new InvalidDataException("invalidPurge");
                var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var (path,hash) in rec.Files){
                    if(string.IsNullOrWhiteSpace(path)||Path.IsPathRooted(path)||hash?.Length!=64||
                       !hash.All(char.IsAsciiHexDigit)||!files.TryAdd(path,hash))throw new InvalidDataException("invalidPurge");
                    FileGuard.NormalizePath(Path.Combine(ItemsDirectory,rec.Id,path));
                }
                map.Add(rec.Id,rec);
            }
            return map;
        }

        void SavePurgeJournalLocked(Dictionary<string,PurgeJournalRecord> map) {
            if(map.Count==0) {
                if(FileGuard.ExistsForRecovery(PurgeJournalPath))FileGuard.RemoveFileSafe(PurgeJournalPath);
                return;
            }
            var records=map.Values.ToArray();
            string json=JsonSerializer.Serialize(records);
            if(Utf8.GetByteCount(json)>ManifestLimit)throw new IOException("purgeLimit");
            FileGuard.VerifiedRead existing=null;
            try {
                try {
                    existing=FileGuard.OpenRegularRead(PurgeJournalPath,true);
                    FileGuard.ValidateSettingsFile(existing);
                } catch(Win32Exception error) when(error.NativeErrorCode is 2 or 3) {
                    existing=null;
                }
                using(FileGuard.HoldDirectory(RootDirectory,reportPathErrors:true)) {
                    string temp=Path.Combine(RootDirectory,"purge."+Guid.NewGuid().ToString("N")+".tmp");
                    try {
                        using(var stream=new FileStream(FileGuard.CreateExclusiveNewFile(temp),FileAccess.Write))
                        using(var writer=new StreamWriter(stream,Utf8,4096,true)) {
                            writer.Write(json);
                            writer.Flush();
                            stream.Flush(true);
                        }
                        FileGuard.PublishSettingsFile(temp,PurgeJournalPath,existing);
                    } finally {
                        if(File.Exists(temp)) {
                            try {FileGuard.RemoveFileSafe(temp);} catch {}
                        }
                    }
                }
            } finally {
                existing?.Dispose();
            }
        }

        static string RestoreStagingPath(string targetPath) {
            string parent=Path.GetDirectoryName(targetPath);
            string name=Path.GetFileName(targetPath);
            return Path.Combine(parent,"."+name+"."+Guid.NewGuid().ToString("N").Substring(0,8)+".partial");
        }

        static void MoveOpenFileToDestination(FileGuard.QuarantinableFile source,string destination,
            string expectedBase64Hash,bool forceCrossVolume,CancellationToken cancel,out string sha256Hex,
            Action<long,long> onBytesProgress=null,Action<string> prepare=null,Action verifyReferences=null,string stagingPath=null) {
            using(var stream=new FileStream(source.Handle,FileAccess.Read,65536)) {
                byte[] sourceDigest=HashStream(stream,cancel);
                if(expectedBase64Hash!=null&&Convert.ToBase64String(sourceDigest)!=expectedBase64Hash)
                    throw new IOException("Содержимое файла изменилось после проверки: "+source.NormalizedPath);
                if(!NamedStreams.IsSafe(NamedStreams.Inspect(source.Handle)))
                    throw new IOException("unexpectedStreams");
                sha256Hex=ToHex(sourceDigest);
                prepare?.Invoke(sha256Hex);
                string targetDir=Path.GetDirectoryName(destination);
                using(var targetLease=FileGuard.HoldDirectory(targetDir,reportPathErrors:true)) {
                    if(!forceCrossVolume && source.Volume==targetLease.Id.Volume) {
                        verifyReferences?.Invoke();
                        if(FileGuard.RenameOpenHandle(source.Handle,destination,false))return;
                    }
                    EnsureCrossVolumeFreeSpace(targetDir,source.Length);
                    CopyAndDeleteCrossVolume(source,stream,sourceDigest,destination,cancel,onBytesProgress,verifyReferences,stagingPath);
                }
            }
        }

        static void CopyAndDeleteCrossVolume(FileGuard.QuarantinableFile source,FileStream sourceStream,
            byte[] expectedDigest,string destination,CancellationToken cancel,Action<long,long> onBytesProgress=null,Action verifyReferences=null,string stagingPath=null) {
            sourceStream.Seek(0,SeekOrigin.Begin);
            bool hasBasicInfo=FileGuard.TryGetBasicInfo(source.Handle,out var basicInfo);
            byte[] zoneData=null;
            if(source.Streams==StreamState.ZoneIdentifierOnly) {
                if(!NamedStreams.TryReadZoneIdentifier(source.Handle,out zoneData))throw new IOException("unexpectedStreams");
                sourceStream.Seek(0,SeekOrigin.Begin);
            }
            string staging=stagingPath??(destination+".partial");
            long copied=0;
            using(var destHandle=FileGuard.CreateExclusiveNewFile(staging)) {
                bool committed=false;
                try {
                    using(var dest=new FileStream(destHandle,FileAccess.ReadWrite,262144)) {
                        if(source.Length>0)dest.SetLength(source.Length);
                        var buffer=ArrayPool<byte>.Shared.Rent(262144);
                        try {
                            int count;
                            while((count=sourceStream.Read(buffer,0,262144))>0) {
                                cancel.ThrowIfCancellationRequested();
                                dest.Write(buffer,0,count);
                                copied+=count;
                                if(onBytesProgress!=null)onBytesProgress(copied,source.Length);
                            }
                        } finally {ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
                        dest.Flush(true);
                        if(copied!=source.Length || dest.Length!=source.Length)
                            throw new IOException("Размер скопированного файла не совпадает с исходным: "+source.NormalizedPath);
                        dest.Seek(0,SeekOrigin.Begin);
                        byte[] writtenDigest=HashStream(dest,cancel);
                        if(!writtenDigest.SequenceEqual(expectedDigest))
                            throw new IOException("Контрольная сумма SHA-256 не совпала при переносе между томами.");
                        if(zoneData!=null) {
                            NamedStreams.WriteZoneIdentifier(destHandle,zoneData);
                        }
                        verifyReferences?.Invoke();
                        if(!FileGuard.RenameOpenHandle(destHandle,destination,false))
                            throw new IOException("Не удалось опубликовать файл после переноса между томами: "+destination);
                        FileGuard.ClearReadOnlyOnHandle(source.Handle,source.Attributes,source.NormalizedPath);
                        FileGuard.DeleteOpenHandle(source.Handle);
                        committed=true;
                        if(hasBasicInfo) {
                            FileGuard.TryApplyBasicInfo(destHandle,basicInfo,includeReadOnly:true);
                        }
                    }
                } catch {
                    if(!committed) {
                        try {
                            if(!destHandle.IsClosed && !destHandle.IsInvalid)FileGuard.DeleteOpenHandle(destHandle);
                            else if(FileGuard.PathExists(staging))FileGuard.RemoveFileSafe(staging);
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
                var activeBatch=batch??throw new InvalidOperationException("Quarantine batch unavailable.");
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
                var activeBatch=batch??throw new InvalidOperationException("Quarantine batch unavailable.");
                FileGuard.FileKey rootId;
                var rootLease=FileGuard.HoldDirectory(rootPath,reportPathErrors:true);
                bool destCreated=false;
                try {
                    if(rootEntry.HasIdentity && (rootEntry.Id!=rootLease.Id || rootEntry.Written!=default && rootEntry.Written!=rootLease.Written))
                        throw new IOException("changedSinceScan");
                    rootId=rootLease.Id;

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
                            using(var open=FileGuard.OpenForQuarantine(file.Path,file,true)) {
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
                                try {Log("Restored "+entry.Id);} catch {}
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
                                string restoredHash;
                                using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                    MoveOpenFileToDestination(open,targetPath,entry.Sha256==null?null:Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash,prepare:_=>PrepareRestore(),stagingPath:RestoreStagingPath(targetPath));
                                }
                            } else {
                                RestoreDirectoryTree(payloadPath,targetPath,entry,cancel,PrepareRestore);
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

        internal QuarantineEntry RestoreEntryTo(string id,string targetParentDir,CancellationToken cancel,QuarantineEntry[] expected=null) {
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
                            string restoredHash;
                            using(var open=FileGuard.OpenForQuarantine(payloadPath,null,true)) {
                                MoveOpenFileToDestination(open,targetPath,entry.Sha256==null?null:Convert.ToBase64String(Convert.FromHexString(entry.Sha256)),false,cancel,out restoredHash,prepare:_=>PrepareRestore(),stagingPath:RestoreStagingPath(targetPath));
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
                        } catch {}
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

        // Preview only. Take a short manifest snapshot, then release the mutex before hashing.
        // Every mutation independently revalidates the caller's selection under the store lock.
        internal string[] InspectSelection(QuarantineEntry[][] selected,CancellationToken cancel,Action<int> progress=null){
            cancel.ThrowIfCancellationRequested();
            ILookup<(bool,string),QuarantineEntry> current;
            using(FileGuard.LockSettings(RootDirectory)){
                FileGuard.ValidateSettingsDirectory(RootDirectory);
                var entries=LoadManifestLocked(out var manifest);
                using(manifest)current=entries.ToLookup(GroupKey);
            }
            var results=new string[selected.Length];
            int done=0;
            void InspectAt(int i){
                cancel.ThrowIfCancellationRequested();
                var expected=selected[i];
                var members=current[GroupKey(expected[0])].ToArray();
                try{
                    ValidateSelection(members,expected);
                    bool conflict=false,summaryOnly=false;
                    foreach(var entry in members){
                        cancel.ThrowIfCancellationRequested();
                        summaryOnly|=!VerifyStored(entry,cancel);
                        conflict|=FileGuard.PathExists(FileGuard.NormalizePath(entry.OriginalPath));
                    }
                    results[i]=conflict?"occupied":summaryOnly?"summary":"verified";
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or OverflowException){
                    results[i]="unverified";
                }
                progress?.Invoke(Interlocked.Increment(ref done));
            }
            int parallelism=DuplicateFinder.HashParallelism(RootDirectory);
            if(parallelism>1 && selected.Length>=2){
                Parallel.For(0,selected.Length,new ParallelOptions {
                    CancellationToken=cancel,
                    MaxDegreeOfParallelism=parallelism
                },InspectAt);
            }else{
                for(int i=0;i<selected.Length;i++)InspectAt(i);
            }
            return results;
        }

        bool VerifyStored(QuarantineEntry entry,CancellationToken cancel){
            string path=Path.Combine(ItemsDirectory,entry.Id);
            if(entry.IsDirectory){
                ReadTree(path,entry,cancel);
                return entry.Sha256!=null;
            }
            using var file=FileGuard.OpenRegularRead(path,sequentialScan:true);
            if(!NamedStreams.IsSafe(NamedStreams.Inspect(file.Stream.SafeFileHandle)))
                throw new IOException("unexpectedStreams");
            VerifyFile(file.Stream,entry,cancel);
            return true;
        }

        static void VerifyFile(Stream stream,QuarantineEntry entry,CancellationToken cancel){
            if(stream.Length!=entry.SizeBytes||string.IsNullOrEmpty(entry.Sha256)||
               !Convert.ToHexString(HashStream(stream,cancel)).Equals(entry.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("quarantineContentChanged");
        }

        void PurgePayloadSafe(string path,QuarantineEntry entry,CancellationToken cancel,Action<string> onFilePurged=null){
            cancel.ThrowIfCancellationRequested();
            var purgeLog=ReadPurgeJournalLocked();
            if(!FileGuard.ExistsForRecovery(path)) {
                if(purgeLog.Remove(entry.Id))SavePurgeJournalLocked(purgeLog);
                return;
            }
            if(!entry.IsDirectory){
                using var open=FileGuard.OpenForQuarantine(path,null,true);
                using var stream=new FileStream(open.Handle,FileAccess.Read,4096);
                if(!NamedStreams.IsSafe(NamedStreams.Inspect(open.Handle)))throw new IOException("unexpectedStreams");
                VerifyFile(stream,entry,cancel);
                cancel.ThrowIfCancellationRequested();
                FileGuard.ClearReadOnlyOnHandle(open.Handle,open.Attributes,path);
                FileGuard.DeleteOpenHandle(open.Handle);
                onFilePurged?.Invoke(path);
                if(purgeLog.Remove(entry.Id))SavePurgeJournalLocked(purgeLog);
                return;
            }
            string pathTrimmed=FileGuard.NormalizePath(path).TrimEnd('\\');
            var root=FileGuard.Capture(pathTrimmed,true);
            bool resume=purgeLog.TryGetValue(entry.Id,out var record);
            var (dirs,files,digests)=resume
                ?ReadPurgeRemainder(pathTrimmed,entry,record,cancel)
                :ReadTree(pathTrimmed,entry,cancel);
            if(!resume){
                var hashes=new Dictionary<string,string>(files.Count,StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<files.Count;i++)hashes.Add(RelativePath(pathTrimmed,files[i].Path),ToHex(digests[i]));
                record=new PurgeJournalRecord{
                    Id=entry.Id,Files=hashes,
                    Directories=dirs.Select(d=>RelativePath(pathTrimmed,d.Path)).ToArray()
                };
                if(entry.Sha256==null)record.LegacyDigest=JournalDigest(pathTrimmed,record,record.Directories);
                purgeLog[entry.Id]=record;
                SavePurgeJournalLocked(purgeLog);
            }
            for(int i=0;i<files.Count;i++){
                cancel.ThrowIfCancellationRequested();
                var file=files[i];
                using var open=FileGuard.OpenForQuarantine(file.Path,file,true);
                using var stream=new FileStream(open.Handle,FileAccess.Read,4096);
                if(!HashStream(stream,cancel).AsSpan().SequenceEqual(digests[i]))throw new IOException("quarantineContentChanged");
                cancel.ThrowIfCancellationRequested();
                FileGuard.ClearReadOnlyOnHandle(open.Handle,open.Attributes,file.Path);
                FileGuard.DeleteOpenHandle(open.Handle);
                onFilePurged?.Invoke(file.Path);
            }
            foreach(var dir in dirs.OrderByDescending(d=>d.Path.Length)){
                cancel.ThrowIfCancellationRequested();
                FileGuard.RemoveEmptyDirectorySafe(dir.Path,dir.Id);
            }
            cancel.ThrowIfCancellationRequested();
            FileGuard.RemoveEmptyDirectorySafe(pathTrimmed,root.Id);
            purgeLog.Remove(entry.Id);
            SavePurgeJournalLocked(purgeLog);
        }

        static string JournalDigest(string root,PurgeJournalRecord record,IEnumerable<string> directories){
            using var tree=StartTreeHash(root,directories.Select(d=>Path.Combine(root,d)),[]);
            foreach(var path in record.Files.Keys.Order(StringComparer.Ordinal))
                AppendTreeFile(tree,path,Convert.FromHexString(record.Files[path]));
            return ToHex(tree.GetHashAndReset());
        }

        // Reconstruct the original tree digest before trusting a partial deletion journal.
        // Old journals omitted directories. They can resume only if the remaining names still prove the digest.
        static (List<ScanEntry>,List<ScanEntry>,byte[][]) ReadPurgeRemainder(
            string root,QuarantineEntry entry,PurgeJournalRecord record,CancellationToken cancel){
            var totals=new ScanTotals();
            var dirs=new List<ScanEntry>();
            var files=new List<ScanEntry>();
            foreach(var item in FastScanner.Walk(root,totals,cancel,false,false,DateTime.MinValue,true)){
                if(!item.HasIdentity)throw new IOException("unsafeQuarantineTree");
                (item.Directory?dirs:files).Add(item);
            }
            if(totals.FirstError!=null)throw totals.FirstError;
            if(totals.Errors!=0||totals.Skipped!=0)throw new IOException("unsafeQuarantineTree");
            var names=record.Directories??dirs.Select(d=>RelativePath(root,d.Path)).ToArray();
            if(names.Any(n=>string.IsNullOrWhiteSpace(n)||Path.IsPathRooted(n))||
               record.Files.Count!=entry.FileCount||
               !JournalDigest(root,record,names).Equals(entry.Sha256??record.LegacyDigest,StringComparison.OrdinalIgnoreCase))
                throw new IOException("quarantineTreeChanged");
            var known=names.ToHashSet(StringComparer.Ordinal);
            if(known.Count!=names.Length||dirs.Any(d=>!known.Contains(RelativePath(root,d.Path))))
                throw new IOException("quarantineTreeChanged");
            var digests=new byte[files.Count][];
            for(int i=0;i<files.Count;i++){
                cancel.ThrowIfCancellationRequested();
                var file=files[i];
                if(!record.Files.TryGetValue(RelativePath(root,file.Path),out var expected))throw new IOException("quarantineTreeChanged");
                using var read=FileGuard.OpenVerifiedRead(file,true,sequentialScan:true);
                if(file.Links!=1||!NamedStreams.IsSafe(file.Streams))throw new IOException("unsafeQuarantineFile");
                digests[i]=HashStream(read.Stream,cancel);
                if(!ToHex(digests[i]).Equals(expected,StringComparison.OrdinalIgnoreCase))throw new IOException("quarantineContentChanged");
            }
            return (dirs,files,digests);
        }

        // A directory digest covers empty subdirectories and exact case-sensitive relative names.
        // NUL separates paths (not a legal Windows filename character). Content hashes are 32 bytes.
        static IncrementalHash StartTreeHash(string root,IEnumerable<string> directories,List<ScanEntry> files){
            files.Sort((a,b)=>String.CompareOrdinal(a.Path,b.Path));
            var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            try{
                hash.AppendData("CleanupStudio.Tree.v1\0"u8);
                foreach(var dir in directories.Order(StringComparer.Ordinal))
                    hash.AppendData(Utf8.GetBytes("D"+RelativePath(root,dir)+"\0"));
                return hash;
            }catch{hash.Dispose();throw;}
        }

        static void AppendTreeFile(IncrementalHash hash,string relative,byte[] content){
            hash.AppendData(Utf8.GetBytes("F"+relative+"\0"));
            hash.AppendData(content);
        }

        static (List<ScanEntry> Directories,List<ScanEntry> Files,byte[][] Digests) ReadTree(string path,QuarantineEntry entry,CancellationToken cancel){
            var totals=new ScanTotals();
            var dirs=new List<ScanEntry>();
            var files=new List<ScanEntry>();
            long bytes=0;
            foreach(var item in FastScanner.Walk(path,totals,cancel,false,false,DateTime.MinValue,true)){
                if(!item.HasIdentity||totals.Skipped!=0||totals.Errors!=0)throw new IOException("unsafeQuarantineTree");
                if(item.Directory)dirs.Add(item);
                else {files.Add(item);bytes=checked(bytes+item.Length);}
            }
            if(totals.FirstError!=null)throw totals.FirstError;
            if(totals.Errors!=0||totals.Skipped!=0||files.Count!=entry.FileCount||bytes!=entry.SizeBytes)
                throw new IOException("quarantineTreeChanged");
            using var tree=StartTreeHash(path,dirs.Select(d=>d.Path),files);
            var digests=new byte[files.Count][];
            for(int i=0;i<files.Count;i++){
                cancel.ThrowIfCancellationRequested();
                var file=files[i];
                using var open=FileGuard.OpenVerifiedRead(file,true,sequentialScan:true);
                if(file.Links!=1||!NamedStreams.IsSafe(file.Streams))throw new IOException("unsafeQuarantineFile");
                digests[i]=HashStream(open.Stream,cancel);
                AppendTreeFile(tree,RelativePath(path,file.Path),digests[i]);
            }
            if(entry.Sha256!=null&&!Convert.ToHexString(tree.GetHashAndReset()).Equals(entry.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new IOException("quarantineTreeChanged");
            return (dirs,files,digests);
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

        static void RollbackMovedFile(string sourceInQuarantine,string originalPath,ScanEntry expected=null,string digest=null) {
            if(!FileGuard.PathExists(sourceInQuarantine))return;
            string dummy;
            using(var open=FileGuard.OpenForQuarantine(sourceInQuarantine,expected,true)) {
                MoveOpenFileToDestination(open,originalPath,digest,false,CancellationToken.None,out dummy);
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
                    // A failed move never authorizes deleting files that appeared in the staging tree.
                    foreach(string dir in subDirs.OrderByDescending(d=>d.Length)){
                        try {FileGuard.RemoveEmptyDirectorySafe(Path.Combine(destRoot,RelativePath(rootTrimmed,dir)));} catch {}
                    }
                    try {FileGuard.RemoveEmptyDirectorySafe(destRoot);} catch {}
                }
            } catch {}
        }
    }
}
