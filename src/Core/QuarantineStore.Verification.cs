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
                        try {EnsureSafeTargetDirectory(dir);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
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
                        try {FileGuard.RemoveEmptyDirectorySafe(Path.Combine(destRoot,RelativePath(rootTrimmed,dir)));} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                    }
                    try {FileGuard.RemoveEmptyDirectorySafe(destRoot);} catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                }
            } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        }
    }
}
