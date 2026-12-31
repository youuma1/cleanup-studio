using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace CleanupStudio {
    public static partial class DiskAnalyzer {
        internal static string SnapshotFileName(string rootKey) {
            byte[] hash=SHA256.HashData(Utf8.GetBytes(NormalizeDirKey(rootKey).ToUpperInvariant()));
            return "snap-"+Convert.ToHexStringLower(hash,0,16)+".json";
        }

        internal static string SnapshotHistoryFileName(string rootKey) {
            return string.Concat("hist-",SnapshotFileName(rootKey).AsSpan(5));
        }

        internal static void EnsureSnapshotDirectoryLocked(string dir) {
            string parent=Path.GetDirectoryName(dir);
            if(String.IsNullOrEmpty(parent))throw new IOException("Некорректный каталог снимков: "+dir);
            if(!FileGuard.DirectoryExists(parent))FileGuard.CreateSettingsDirectory(parent);
            using(FileGuard.HoldDirectory(parent,reportPathErrors:true)) {
                if(!FileGuard.DirectoryExists(dir))FileGuard.CreateSettingsDirectory(dir);
                FileGuard.ValidateSettingsDirectory(dir);
            }
        }

        internal static bool ValidSnapshot(DiskSnapshot value)=>
            value is {Version:1,TotalBytes:>=0,Folders:not null} && FileGuard.IsAbsoluteDrivePath(value.RootPath) &&
            value.Folders.All(f=>f is {Bytes:>=0} && FileGuard.IsAbsoluteDrivePath(f.Path));

        static bool SnapshotError(Exception error){
            if(error is not (IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
                JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException))return false;
            Debug.WriteLine("Disk snapshot: "+error.GetType().Name);
            return true;
        }

        static void ApplyAndSaveSnapshot(DiskScanResult result,Dictionary<string,DiskNode> nodes,string snapshotDirectory,
            long snapshotMinBytes,int snapshotFolderLimit,int maxSnapshots,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            string dir;
            try {dir=Path.GetFullPath(snapshotDirectory);}
            catch(Exception error) when(SnapshotError(error)) {return;}
            string snapPath=Path.Combine(dir,SnapshotFileName(result.RootPath));

            DiskSnapshot previous=null;
            using(FileGuard.LockSettings(dir)) {
                token.ThrowIfCancellationRequested();
                try {
                    EnsureSnapshotDirectoryLocked(dir);
                } catch(Exception error) when(SnapshotError(error)) {
                    return;
                }
                using(FileGuard.HoldDirectory(dir,reportPathErrors:true)) {
                    FileGuard.VerifiedRead existing=null;
                    bool trustedTarget=true;
                    try {
                        if(FileGuard.PathExists(snapPath)) {
                            try {
                                existing=FileGuard.OpenRegularRead(snapPath,allowReplace:true);
                                FileGuard.ValidateSettingsFile(existing);
                            } catch(Exception error) when(SnapshotError(error)) {
                                trustedTarget=false;
                                if(existing!=null) {existing.Dispose();existing=null;}
                            }
                            if(existing!=null && existing.Stream.Length<=SnapshotMaxJsonBytes) {
                                try {
                                    previous=JsonSerializer.Deserialize<DiskSnapshot>(existing.Stream,LegacyJson.Options);
                                    if(!ValidSnapshot(previous))previous=null;
                                } catch(Exception error) when(SnapshotError(error)) {
                                    previous=null;
                                }
                            }
                        }

                        if(previous?.Folders!=null&&String.Equals(previous.RootPath,result.RootPath,StringComparison.OrdinalIgnoreCase)) {
                            result.HasPreviousSnapshot=true;
                            DateTime parsed;
                            if(!String.IsNullOrEmpty(previous.CapturedAtUtc) &&
                                DateTime.TryParse(previous.CapturedAtUtc,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out parsed)) {
                                result.PreviousSnapshotUtc=parsed;
                            }
                            var prevMap=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
                            foreach(var item in previous.Folders) {
                                if(item!=null && !String.IsNullOrEmpty(item.Path))
                                    prevMap[NormalizeDirKey(item.Path)]=item.Bytes;
                            }
                            foreach(var (path,node) in nodes) {
                                token.ThrowIfCancellationRequested();
                                long prevBytes;
                                if(prevMap.TryGetValue(path,out prevBytes)) {
                                    node.DeltaBytes=node.TotalBytes-prevBytes;
                                    node.IsNew=false;
                                } else if(node.TotalBytes>=snapshotMinBytes) {
                                    node.DeltaBytes=node.TotalBytes;
                                    node.IsNew=true;
                                }
                            }
                        }

                        if(!trustedTarget)return;

                        var snapOrder=Comparer<(long Bytes,string Path)>.Create((a,b)=>{
                            int cmp=a.Bytes.CompareTo(b.Bytes);
                            return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(b.Path,a.Path);
                        });
                        var snapQueue=new PriorityQueue<(string Path,DiskNode Node),(long Bytes,string Path)>(snapOrder);
                        foreach(var (path,node) in nodes) {
                            token.ThrowIfCancellationRequested();
                            if(node.TotalBytes<snapshotMinBytes)continue;
                            var key=(node.TotalBytes,path);
                            if(snapQueue.Count<snapshotFolderLimit)snapQueue.Enqueue((path,node),key);
                            else snapQueue.EnqueueDequeue((path,node),key);
                        }
                        var snapshotFolders=new SnapshotFolderEntry[snapQueue.Count];
                        for(int i=snapshotFolders.Length-1;i>=0;i--) {
                            var (path,node)=snapQueue.Dequeue();
                            snapshotFolders[i]=new SnapshotFolderEntry {
                                Path=path,Bytes=node.TotalBytes,
                                PreviousBytes=node.IsNew?null:node.TotalBytes-node.DeltaBytes
                            };
                        }

                        long? volFree=null,volTotal=null;
                        try {
                            string volRoot=Path.GetPathRoot(result.RootPath);
                            if(!String.IsNullOrEmpty(volRoot)) {
                                var di=new DriveInfo(volRoot);
                                if(di.IsReady){volFree=di.AvailableFreeSpace;volTotal=di.TotalSize;}
                            }
                        } catch(Exception error) when(SnapshotError(error)) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }

                        var current=new DiskSnapshot {
                            Version=1,
                            RootPath=result.RootPath,
                            CapturedAtUtc=DateTime.UtcNow.ToString("o"),
                            TotalBytes=result.Root.TotalBytes,
                            VolumeFreeBytes=volFree,
                            VolumeTotalBytes=volTotal,
                            Folders=snapshotFolders
                        };

                        string temp=Path.Combine(dir,"snap-"+Guid.NewGuid().ToString("N")+".tmp");
                        try {
                            byte[] payload=JsonSerializer.SerializeToUtf8Bytes(current);
                            if(payload.Length>SnapshotMaxJsonBytes)return;
                            using(var handle=FileGuard.CreateExclusiveNewFile(temp))
                            using(var stream=new FileStream(handle,FileAccess.Write,4096)) {
                                stream.Write(payload);
                                stream.Flush(true);
                            }
                            token.ThrowIfCancellationRequested();
                            FileGuard.PublishSettingsFile(temp,snapPath,existing,validateExistingAcl:existing!=null);
                        } finally {
                            if(FileGuard.PathExists(temp)) {
                                try {FileGuard.RemoveFileSafe(temp);} catch(Exception error) when(SnapshotError(error)) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
                            }
                        }
                        SaveSnapshotHistoryLocked(dir,result.RootPath,previous,current);
                    } finally {
                        if(existing!=null)existing.Dispose();
                    }

                    PruneOldSnapshots(dir,snapPath,maxSnapshots);
                }
            }
        }

        static void SaveSnapshotHistoryLocked(string dir,string rootPath,DiskSnapshot previous,DiskSnapshot current) {
            const int MaxHistorySnapshots=24;
            const int MaxHistoryBytes=6*1024*1024;
            string histPath=Path.Combine(dir,SnapshotHistoryFileName(rootPath));
            FileGuard.VerifiedRead existingHist=null;
            var list=new List<DiskSnapshot>();
            try {
                if(FileGuard.PathExists(histPath)) {
                    try {
                        existingHist=FileGuard.OpenRegularRead(histPath,allowReplace:true);
                        FileGuard.ValidateSettingsFile(existingHist);
                    } catch(Exception error) when(SnapshotError(error)) {
                        existingHist?.Dispose();
                        return;
                    }
                    if(existingHist.Stream.Length<=MaxHistoryBytes) {
                        try {
                            var loaded=JsonSerializer.Deserialize<DiskSnapshot[]>(existingHist.Stream,LegacyJson.Options);
                            if(loaded!=null)list.AddRange(loaded.Where(s=>ValidSnapshot(s)&&String.Equals(s.RootPath,rootPath,StringComparison.OrdinalIgnoreCase)));
                        } catch(Exception error) when(SnapshotError(error)) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
                    }
                }
                if(list.Count==0 && previous!=null && previous.Folders!=null)list.Add(previous);
                list.Add(current);
                if(list.Count>MaxHistorySnapshots) {
                    // Preserve recent snapshots plus older milestones for 7d/30d comparisons.
                    var kept=new List<DiskSnapshot>(MaxHistorySnapshots);
                    int tailCount=8;
                    int headBudget=MaxHistorySnapshots-tailCount;
                    int headEnd=list.Count-tailCount;
                    for(int i=0;i<headBudget;i++) {
                        int idx=(int)Math.Round(i*(headEnd-1)/(double)Math.Max(1,headBudget-1));
                        if(idx>=0 && idx<headEnd && !kept.Contains(list[idx]))kept.Add(list[idx]);
                    }
                    for(int i=headEnd;i<list.Count;i++)kept.Add(list[i]);
                    list=kept;
                }
                string temp=Path.Combine(dir,"hist-"+Guid.NewGuid().ToString("N")+".tmp");
                try {
                    // Keep the newest complete snapshots within the reader's byte limit.
                    var payloads=new Stack<byte[]>();
                    long bytes=2;
                    for(int i=list.Count-1;i>=0;i--){
                        var data=JsonSerializer.SerializeToUtf8Bytes(list[i]);
                        bytes+=data.Length+(payloads.Count==0?0:1);
                        if(bytes>MaxHistoryBytes)break;
                        payloads.Push(data);
                    }
                    if(payloads.Count==0)return;
                    using(var handle=FileGuard.CreateExclusiveNewFile(temp))
                    using(var stream=new FileStream(handle,FileAccess.Write,4096)) {
                        stream.WriteByte((byte)'[');
                        while(payloads.TryPop(out var data)){
                            stream.Write(data);
                            if(payloads.Count!=0)stream.WriteByte((byte)',');
                        }
                        stream.WriteByte((byte)']');
                        stream.Flush(true);
                    }
                    FileGuard.PublishSettingsFile(temp,histPath,existingHist,validateExistingAcl:existingHist!=null);
                } finally {
                    if(FileGuard.PathExists(temp)) {
                        try {FileGuard.RemoveFileSafe(temp);} catch(Exception error) when(SnapshotError(error)) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
                    }
                }
            } catch(Exception error) when(SnapshotError(error)) { System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
            finally {
                existingHist?.Dispose();
            }
        }

        static void PruneOldSnapshots(string dir,string keepPath,int maxSnapshots) {
            try {
                var files=Directory.GetFiles(dir,"snap-*.json");
                if(files.Length<=maxSnapshots)return;
                var ordered=files
                    .Where(f=>!String.Equals(f,keepPath,StringComparison.OrdinalIgnoreCase))
                    .Select(f=>new FileInfo(f))
                    .OrderBy(fi=>fi.LastWriteTimeUtc)
                    .ToList();
                int toDelete=files.Length-maxSnapshots;
                for(int i=0;i<toDelete && i<ordered.Count;i++) {
                    try {FileGuard.RemoveFileSafe(ordered[i].FullName);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        }
    }
}
