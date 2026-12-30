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
        const int EntryManifestLimit=256*1024*1024;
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
                if(existing.Stream.Length>EntryManifestLimit)throw new IOException("Манифест корзины приложения превышает допустимый размер.");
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
            using(FileGuard.HoldDirectory(RootDirectory,reportPathErrors:true)) {
                string temp=Path.Combine(RootDirectory,"manifest."+Guid.NewGuid().ToString("N")+".tmp");
                try {
                    using(var stream=new FileStream(FileGuard.CreateExclusiveNewFile(temp),FileAccess.Write))
                    {
                        JsonSerializer.Serialize(stream,manifest,LegacyJson.Options);
                        if(stream.Length>EntryManifestLimit)throw new IOException("manifestLimit");
                        stream.Flush(true);
                    }
                    FileGuard.PublishSettingsFile(temp,ManifestPath,existing);
                } finally {
                    if(File.Exists(temp)) {
                        try {FileGuard.RemoveFileSafe(temp);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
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
            if(!Directory.Exists(RootDirectory))return default;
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
                            try {FileGuard.RemoveFileSafe(temp);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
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
                    if(!forceCrossVolume && source.Links==1 && source.Volume==targetLease.Id.Volume) {
                        verifyReferences?.Invoke();
                        cancel.ThrowIfCancellationRequested();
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
                        cancel.ThrowIfCancellationRequested();
                        if(!FileGuard.RenameOpenHandle(destHandle,destination,false))
                            throw new IOException("Не удалось опубликовать файл после переноса между томами: "+destination);
                        try {
                            FileGuard.ClearReadOnlyOnHandle(source.Handle,source.Attributes,source.NormalizedPath);
                            FileGuard.DeleteOpenHandle(source.Handle);
                        } catch {
                            if(hasBasicInfo&&(source.Attributes&1u)!=0)FileGuard.TryApplyBasicInfo(source.Handle,basicInfo,true);
                            FileGuard.DeleteOpenHandle(destHandle);
                            throw;
                        }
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
                        } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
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

    }
}
