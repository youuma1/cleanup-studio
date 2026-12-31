using System;
using System.Buffers;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    public sealed class ScanTotals {
        public long Files, Bytes, Visited, Skipped, Errors;
        public long Directories, AccessDenied, ReparseSkipped, CloudOnly, CloudLogical, CloudPhysical;
        public long SparseCompressedCount, SparseCompressedLogical, SparseCompressedPhysical;
        public long HardlinkDuplicates, HardlinkSavedBytes;
        internal object Breakdown=>new Dictionary<string,object> {
            ["accessDenied"]=AccessDenied,["reparseSkipped"]=ReparseSkipped,["cloudOnly"]=CloudOnly,
            ["cloudLogical"]=CloudLogical,["cloudPhysical"]=CloudPhysical,
            ["sparseCompressed"]=SparseCompressedCount,["sparseLogical"]=SparseCompressedLogical,["sparsePhysical"]=SparseCompressedPhysical,
            ["hardlinkDuplicates"]=HardlinkDuplicates,["hardlinkSavedBytes"]=HardlinkSavedBytes
        };
        public bool RootUnavailable;
        public readonly List<string> Details=new List<string>();
        internal Exception FirstError;
        internal void Error(string path,Exception error) {
            Interlocked.Increment(ref Errors);
            if(error is UnauthorizedAccessException or Win32Exception {NativeErrorCode:5} || error.HResult==unchecked((int)0x80070005))
                Interlocked.Increment(ref AccessDenied);
            lock(Details) {
                if(FirstError==null)FirstError=error;
                if(Details.Count<20)Details.Add(path+" · "+error.Message);
            }
        }
    }
    public sealed class ScanEntry {
        public long LogicalBytes;
        public long AllocatedBytes;
        public bool CloudOnly=>FileGuard.IsCloud(Attributes);
        public bool IsSparseOrCompressed=>(Attributes&0xA00u)!=0;
        public long PhysicalBytes=>CloudOnly?Length:(IsSparseOrCompressed&&AllocatedBytes<Length?AllocatedBytes:Length);
        public string Path, Name;
        public string Root;
        public long Length;
        public uint Attributes;
        public DateTime Written, Created;
        public DateTime LastWriteUtc;
        public long SizeBytes;
        public int FileCount;
        public bool SizeTruncated;
        public bool Directory;
        public StreamState Streams;
        internal FileGuard.FileKey Id;
        internal uint Links;
        internal bool HasIdentity, Probed;
    }
    public sealed class FolderSize {
        public string Path;
        public long Files, Bytes;
    }
    public sealed class FolderScan {
        public ScanTotals Totals;
        public List<FolderSize> Folders;
    }
    internal ref struct ScanFileView {
        internal ReadOnlySpan<char> Name;
        internal string DirPrefix;
        internal long LocalBytes, LogicalBytes, AllocatedBytes;
        internal DateTime Created, Written;
        internal FileGuard.FileKey Id;
        internal uint Attributes;
        internal bool Directory, CloudOnly;
        internal ScanEntry Materialize(ref ScanEntry cached) {
            if(cached!=null)return cached;
            string name=Name.ToString();
            return cached=new ScanEntry {
                Path=string.Concat(DirPrefix,name),Name=name,Directory=Directory,
                Length=LocalBytes,LogicalBytes=LogicalBytes,AllocatedBytes=AllocatedBytes,
                Created=Created,Written=Written,LastWriteUtc=Written,
                Id=Id,HasIdentity=Id.Valid,Attributes=Attributes
            };
        }
    }
    internal delegate void ScanFileVisitor(ref ScanFileView view);

    public static class FastScanner {
        internal static readonly System.Threading.AsyncLocal<Action<long>> Meter=new();
        const uint Excluded = 0x441400;
        const long MaxFileTime = 2650467743999999999L;
        static readonly DateTime InvalidFileTimeFallback = new DateTime(DateTime.MaxValue.Ticks,DateTimeKind.Utc);
        internal static DateTime SafeFileTimeUtc(long fileTime) {
            if(fileTime<0 || fileTime>MaxFileTime)return InvalidFileTimeFallback;
            return DateTime.FromFileTimeUtc(fileTime);
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,IntPtr buffer,uint size);
        public static bool SafeDirectory(string path) {return FileGuard.SafeDirectory(path);}
        public static IEnumerable<ScanEntry> Walk(string root,ScanTotals stats,CancellationToken cancel,bool flat,bool oldFolders,DateTime cutoff,bool includeDirectories=false,bool includeCloud=false) {
            cancel.ThrowIfCancellationRequested();
            return WalkCore(Path.GetFullPath(root),stats,cancel,flat,oldFolders,cutoff,includeDirectories,includeCloud);
        }
        sealed class WalkDirItem {
            internal string Path;
            internal FileGuard.FileKey Id;
            internal bool HasIdentity, Probed;
        }
        static void ProbeSiblings<T>(List<T> batch,FileGuard.DirectoryLease parent,CancellationToken cancel,
            Func<T,string> getPath,Func<T,bool> hasId,Func<T,FileGuard.FileKey> getId,Action<T,bool> setProbed) {
            const int probeCapacity=4096;
            Parallel.ForEach(batch,new ParallelOptions {CancellationToken=cancel,MaxDegreeOfParallelism=6},
                ()=>Marshal.AllocHGlobal(probeCapacity),
                (item,_,buffer)=>{
                    setProbed(item,true);
                    try {
                        string p=getPath(item);
                        using var child=FileGuard.HoldDirectory(p,pinnedParent:parent);
                        if(hasId(item) && getId(item)!=child.Id)return buffer;
                        var probe=new ScanTotals();
                        setProbed(item,HasAnyEntry(p,child,probe,cancel,buffer,probeCapacity) || probe.Errors!=0);
                    } catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception) {
                        // Retry through the ordinary traversal for consistent error reporting.
                    }
                    return buffer;
                },
                buffer=>Marshal.FreeHGlobal(buffer));
        }
        internal static bool TryWalkSingleDirectory(string path,FileGuard.FileKey expectedId,bool hasIdentity,
            FileGuard.DirectoryLease pinnedParent,bool isRoot,ScanTotals stats,CancellationToken cancel,bool includeCloud,
            IntPtr sharedBuffer,char[] nameBuffer,out FileGuard.DirectoryLease lease,ScanFileVisitor onItem) {
            lease=null;
            try {
                lease=FileGuard.HoldDirectory(path,pinnedParent:pinnedParent);
            } catch(Exception error) {
                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                if(isRoot)stats.RootUnavailable=true;
                stats.Error(path,error);
                return false;
            }
            if(hasIdentity && expectedId!=lease.Id) {
                lease.Dispose();
                lease=null;
                stats.Error(path,new IOException("Идентичность каталога изменилась."));
                return false;
            }
            try {
                ReadDirectoryRaw(path,lease,stats,cancel,includeCloud,sharedBuffer,nameBuffer,(ref ScanFileView view)=>{
                    if(view.Directory)Interlocked.Increment(ref stats.Directories);
                    else {
                        Interlocked.Increment(ref stats.Files);
                        Interlocked.Add(ref stats.Bytes,view.LocalBytes);
                    }
                    onItem(ref view);
                });
            } catch {
                lease.Dispose();
                lease=null;
                throw;
            }
            return true;
        }
        internal static void WalkSubtreeDirect(string path,FileGuard.FileKey expectedId,bool hasIdentity,
            FileGuard.DirectoryLease pinnedParent,ScanTotals stats,CancellationToken cancel,bool includeCloud,
            IntPtr sharedBuffer,char[] nameBuffer,Action<string> onEnterDirectory,Action<string,string> onDirectory,ScanFileVisitor onEntry) {
            var pending=new Stack<(WalkDirItem entry,int depth)>();
            pending.Push((new WalkDirItem{Path=path,Id=expectedId,HasIdentity=hasIdentity},0));
            var ancestors=new Stack<FileGuard.DirectoryLease>();
            try {
                while(pending.Count>0) {
                    cancel.ThrowIfCancellationRequested();
                    var (expected,depth)=pending.Pop();
                    while(ancestors.Count>depth)ancestors.Pop().Dispose();
                    if(includeCloud && depth>0 && !expected.Probed && pending.Count>=128 &&
                       pending.Peek().depth==depth && Meter.Value==null) {
                        var batch=new List<WalkDirItem>(128){expected};
                        while(batch.Count<128 && pending.TryPeek(out var sibling) && sibling.depth==depth)
                            batch.Add(pending.Pop().entry);
                        ProbeSiblings(batch,ancestors.Peek(),cancel,x=>x.Path,x=>x.HasIdentity,x=>x.Id,(x,v)=>x.Probed=v);
                        for(int i=batch.Count-1;i>=0;i--)
                            if(batch[i].Probed)pending.Push((batch[i],depth));
                        continue;
                    }
                    FileGuard.DirectoryLease lease;
                    try {
                        lease=FileGuard.HoldDirectory(expected.Path,pinnedParent:ancestors.Count==0?pinnedParent:ancestors.Peek());
                    } catch(Exception error) {
                        if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                        stats.Error(expected.Path,error);
                        continue;
                    }
                    ancestors.Push(lease);
                    if(expected.HasIdentity && expected.Id!=lease.Id) {
                        stats.Error(expected.Path,new IOException("Идентичность каталога изменилась."));
                        continue;
                    }
                    onEnterDirectory(expected.Path);
                    ReadDirectoryRaw(expected.Path,lease,stats,cancel,includeCloud,sharedBuffer,nameBuffer,(ref ScanFileView view)=>{
                        if(view.Directory) {
                            Interlocked.Increment(ref stats.Directories);
                            string dirName=view.Name.ToString();
                            string dirPath=string.Concat(view.DirPrefix,dirName);
                            onDirectory(dirName,dirPath);
                            pending.Push((new WalkDirItem{Path=dirPath,Id=view.Id,HasIdentity=view.Id.Valid},depth+1));
                        } else {
                            Interlocked.Increment(ref stats.Files);
                            Interlocked.Add(ref stats.Bytes,view.LocalBytes);
                            onEntry(ref view);
                        }
                    });
                }
            } finally {
                while(ancestors.Count>0)ancestors.Pop().Dispose();
            }
        }
        internal static void WalkDirect(string root,ScanTotals stats,CancellationToken cancel,bool includeCloud,
            Action<string> onEnterDirectory,Action<string,string> onDirectory,ScanFileVisitor onEntry) {
            cancel.ThrowIfCancellationRequested();
            string fullRoot=Path.GetFullPath(root);
            var pending=new Stack<(WalkDirItem entry,int depth)>();
            pending.Push((new WalkDirItem {Path=fullRoot},0));
            var ancestors=new Stack<FileGuard.DirectoryLease>();
            IntPtr sharedBuffer=Marshal.AllocHGlobal(65536);
            char[] nameBuffer=ArrayPool<char>.Shared.Rent(32768);
            try {
                while(pending.Count>0) {
                    cancel.ThrowIfCancellationRequested();
                    var (expected,depth)=pending.Pop();
                    while(ancestors.Count>depth)ancestors.Pop().Dispose();
                    if(includeCloud && depth>0 && !expected.Probed && pending.Count>=128 &&
                       pending.Peek().depth==depth && Meter.Value==null) {
                        var batch=new List<WalkDirItem>(128){expected};
                        while(batch.Count<128 && pending.TryPeek(out var sibling) && sibling.depth==depth)
                            batch.Add(pending.Pop().entry);
                        ProbeSiblings(batch,ancestors.Peek(),cancel,x=>x.Path,x=>x.HasIdentity,x=>x.Id,(x,v)=>x.Probed=v);
                        for(int i=batch.Count-1;i>=0;i--)
                            if(batch[i].Probed)pending.Push((batch[i],depth));
                        continue;
                    }
                    FileGuard.DirectoryLease lease;
                    try {
                        lease=FileGuard.HoldDirectory(expected.Path,pinnedParent:ancestors.Count==0?null:ancestors.Peek());
                    } catch(Exception error) { if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                        if(expected.Path==fullRoot)stats.RootUnavailable=true;
                        stats.Error(expected.Path,error);
                        continue;
                    }
                    ancestors.Push(lease);
                    if(expected.HasIdentity && expected.Id!=lease.Id) {
                        stats.Error(expected.Path,new IOException("Идентичность каталога изменилась."));
                        continue;
                    }
                    onEnterDirectory(expected.Path);
                    ReadDirectoryRaw(expected.Path,lease,stats,cancel,includeCloud,sharedBuffer,nameBuffer,(ref ScanFileView view)=>{
                        if(view.Directory) {
                            Interlocked.Increment(ref stats.Directories);
                            string dirName=view.Name.ToString();
                            string dirPath=string.Concat(view.DirPrefix,dirName);
                            onDirectory(dirName,dirPath);
                            pending.Push((new WalkDirItem{Path=dirPath,Id=view.Id,HasIdentity=view.Id.Valid},depth+1));
                        } else {
                            Interlocked.Increment(ref stats.Files);
                            Interlocked.Add(ref stats.Bytes,view.LocalBytes);
                            onEntry(ref view);
                        }
                    });
                }
            } finally {
                ArrayPool<char>.Shared.Return(nameBuffer);
                Marshal.FreeHGlobal(sharedBuffer);
                while(ancestors.Count>0)ancestors.Pop().Dispose();
            }
            cancel.ThrowIfCancellationRequested();
        }
        static IEnumerable<ScanEntry> WalkCore(string root,ScanTotals stats,CancellationToken cancel,bool flat,bool oldFolders,DateTime cutoff,bool includeDirectories,bool includeCloud) {
            var pending=new Stack<(ScanEntry entry,int depth)>();
            pending.Push((new ScanEntry {Path=root},0));
            var ancestors=new Stack<FileGuard.DirectoryLease>();
            IntPtr sharedBuffer=Marshal.AllocHGlobal(65536);
            char[] nameBuffer=ArrayPool<char>.Shared.Rent(32768);
            var dirEntries=new List<ScanEntry>(64);
            try {
                while(pending.Count>0) {
                    cancel.ThrowIfCancellationRequested();
                    var (expected,depth)=pending.Pop();
                    while(ancestors.Count>depth)ancestors.Pop().Dispose();
                    // Wide X-Ray trees (servicing staging directories) often contain thousands
                    // of empty siblings. Keep their parent pinned until every probe has joined.
                    if(includeDirectories && includeCloud && depth>0 && !expected.Probed && pending.Count>=128 &&
                       pending.Peek().depth==depth && Meter.Value==null) {
                        var batch=new List<ScanEntry>(128){expected};
                        while(batch.Count<128 && pending.TryPeek(out var sibling) && sibling.depth==depth)
                            batch.Add(pending.Pop().entry);
                        ProbeSiblings(batch,ancestors.Peek(),cancel,x=>x.Path,x=>x.HasIdentity,x=>x.Id,(x,v)=>x.Probed=v);
                        for(int i=batch.Count-1;i>=0;i--)
                            if(batch[i].Probed)pending.Push((batch[i],depth));
                        continue;
                    }
                    FileGuard.DirectoryLease lease;
                    try {
                        lease=FileGuard.HoldDirectory(expected.Path,pinnedParent:ancestors.Count==0?null:ancestors.Peek());
                    } catch(Exception error) { if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                        if(expected.Path==root)stats.RootUnavailable=true;
                        stats.Error(expected.Path,error);
                        continue;
                    }
                    ancestors.Push(lease);
                    if(expected.HasIdentity && expected.Id!=lease.Id) {
                        stats.Error(expected.Path,new IOException("Идентичность каталога изменилась."));
                        continue;
                    }
                    dirEntries.Clear();
                    ReadDirectoryRaw(expected.Path,lease,stats,cancel,includeCloud,sharedBuffer,nameBuffer,(ref ScanFileView view)=>{
                        ScanEntry materialized=null;
                        dirEntries.Add(view.Materialize(ref materialized));
                    });
                    for(int i=0;i<dirEntries.Count;i++) {
                        var entry=dirEntries[i];
                        if(entry.Directory) {
                            Interlocked.Increment(ref stats.Directories);
                            if(oldFolders && (entry.Written>=cutoff || entry.Created>=cutoff))continue;
                            if(!flat)pending.Push((entry,depth+1));
                            if(!oldFolders && !includeDirectories)continue;
                        } else {
                            Interlocked.Increment(ref stats.Files);
                            Interlocked.Add(ref stats.Bytes,entry.Length);
                        }
                        yield return entry;
                    }
                }
            } finally {
                ArrayPool<char>.Shared.Return(nameBuffer);
                Marshal.FreeHGlobal(sharedBuffer);
                while(ancestors.Count>0)ancestors.Pop().Dispose();
            }
            cancel.ThrowIfCancellationRequested();
        }
        static bool HasAnyEntry(string path,FileGuard.DirectoryLease directory,ScanTotals stats,CancellationToken cancel,IntPtr buffer,int capacity) {
            int nameOffset=directory.Extended?88:104;
            int kind=directory.Extended?20:11;
            while(true) {
                cancel.ThrowIfCancellationRequested();
                if(!GetFileInformationByHandleEx(directory.Last,kind,buffer,(uint)capacity))break;
                kind=directory.Extended?19:10;
                for(int offset=0;offset<=capacity-nameOffset;) {
                    cancel.ThrowIfCancellationRequested();
                    int next=Marshal.ReadInt32(buffer,offset), bytes=Marshal.ReadInt32(buffer,offset+60);
                    if(bytes<=0 || (bytes&1)!=0 || bytes>capacity-offset-nameOffset ||
                        (next!=0 && (next<nameOffset+bytes || next>capacity-offset-nameOffset))) {
                        stats.Error(path,new IOException("Некорректная запись каталога."));
                        return false;
                    }
                    bool isDot=(bytes==2 && Marshal.ReadInt16(buffer,offset+nameOffset)=='.') ||
                        (bytes==4 && Marshal.ReadInt32(buffer,offset+nameOffset)==('.' | ('.'<<16)));
                    if(!isDot)return true;
                    if(next==0)break;
                    offset+=next;
                }
            }
            int error=Marshal.GetLastWin32Error();
            cancel.ThrowIfCancellationRequested();
            if(error!=18 && error!=2)stats.Error(path,new Win32Exception(error));
            return false;
        }
        static void ReadDirectoryRaw(string path,FileGuard.DirectoryLease directory,ScanTotals stats,CancellationToken cancel,
            bool includeCloud,IntPtr buffer,char[] nameBuffer,ScanFileVisitor visit) {
            const int capacity=65536;
            int nameOffset=directory.Extended?88:104;
            long localVisited=0;
            try {
                string prefix=path.EndsWith('\\')?path:path+"\\";
                // FILE_ID_EXTD_DIR_INFO carries the full ID in the enumeration buffer.
                int kind=directory.Extended?20:11;
                while(true) {
                    cancel.ThrowIfCancellationRequested();
                    if(!GetFileInformationByHandleEx(directory.Last,kind,buffer,(uint)capacity))break;
                    kind=directory.Extended?19:10;
                    for(int offset=0;offset<=capacity-nameOffset;) {
                        cancel.ThrowIfCancellationRequested();
                        int next=Marshal.ReadInt32(buffer,offset), bytes=Marshal.ReadInt32(buffer,offset+60);
                        if(bytes<=0 || (bytes&1)!=0 || bytes>capacity-offset-nameOffset ||
                            (next!=0 && (next<nameOffset+bytes || next>capacity-offset-nameOffset))) {
                            stats.Error(path,new IOException("Некорректная запись каталога."));
                            return;
                        }
                        bool isDot=(bytes==2 && Marshal.ReadInt16(buffer,offset+nameOffset)=='.') ||
                            (bytes==4 && Marshal.ReadInt32(buffer,offset+nameOffset)==('.' | ('.'<<16)));
                        if(!isDot) {
                            int charLen=bytes/2;
                            if(charLen>nameBuffer.Length) {
                                stats.Error(path,new IOException("Некорректная длина имени файла."));
                                return;
                            }
                            Marshal.Copy(IntPtr.Add(buffer,offset+nameOffset),nameBuffer,0,charLen);
                            ReadOnlySpan<char> nameSpan=nameBuffer.AsSpan(0,charLen);
                            localVisited++;
                            uint attributes=(uint)Marshal.ReadInt32(buffer,offset+56);
                            bool cloud=includeCloud && (attributes&16)==0 && FileGuard.IsCloud(attributes)
                                && ((attributes&1024)==0 || (Marshal.ReadInt32(buffer,offset+(directory.Extended?68:64))&0xffff0fff)==0x9000001a);
                            char lastChar=nameSpan[charLen-1];
                            if((!cloud && (attributes&Excluded)!=0) || lastChar=='.' || lastChar==' ') {
                                Interlocked.Increment(ref stats.Skipped);
                                if((attributes&1024)!=0)Interlocked.Increment(ref stats.ReparseSkipped);
                            } else {
                                var id=new FileGuard.FileKey(directory.Id.Volume,
                                    (ulong)Marshal.ReadInt64(buffer,offset+(directory.Extended?72:96)),
                                    directory.Extended?(ulong)Marshal.ReadInt64(buffer,offset+80):0);
                                bool isDirectory=(attributes&16)!=0;
                                long logical=isDirectory?0:Marshal.ReadInt64(buffer,offset+40);
                                // FILE_ID_BOTH_DIR_INFO.AllocationSize is already in the directory buffer.
                                long allocated=isDirectory?0:Math.Max(0,Marshal.ReadInt64(buffer,offset+48));
                                long local=cloud?allocated:logical;
                                if(cloud) {
                                    Interlocked.Increment(ref stats.CloudOnly);
                                    Interlocked.Add(ref stats.CloudLogical,logical);
                                    Interlocked.Add(ref stats.CloudPhysical,local);
                                } else if(!isDirectory && (attributes&0xA00u)!=0 && allocated<logical) {
                                    Interlocked.Increment(ref stats.SparseCompressedCount);
                                    Interlocked.Add(ref stats.SparseCompressedLogical,logical);
                                    Interlocked.Add(ref stats.SparseCompressedPhysical,allocated);
                                }
                                if(!isDirectory)Meter.Value?.Invoke(local);
                                var written=SafeFileTimeUtc(Marshal.ReadInt64(buffer,offset+24));
                                var view=new ScanFileView {
                                    Name=nameSpan,DirPrefix=prefix,Directory=isDirectory,CloudOnly=cloud,
                                    LocalBytes=local,LogicalBytes=logical,AllocatedBytes=allocated,
                                    Created=SafeFileTimeUtc(Marshal.ReadInt64(buffer,offset+8)),
                                    Written=written,Id=id,Attributes=attributes
                                };
                                visit(ref view);
                            }
                        }
                        if(next==0)break;
                        offset+=next;
                    }
                    if(localVisited>0){Interlocked.Add(ref stats.Visited,localVisited);localVisited=0;}
                }
                int error=Marshal.GetLastWin32Error();
                cancel.ThrowIfCancellationRequested();
                if(error!=18 && error!=2)stats.Error(path,new Win32Exception(error));
            } finally {
                if(localVisited>0)Interlocked.Add(ref stats.Visited,localVisited);
            }
        }
        public static FolderScan Analyze(string path,CancellationToken token,IProgress<string> progress) {
            return Analyze(path,token,progress,new ScanTotals());
        }
        internal static FolderScan Analyze(string path,CancellationToken token,IProgress<string> progress,ScanTotals totals) {
            var folders=new Dictionary<string,FolderSize>(StringComparer.OrdinalIgnoreCase);
            bool reported=false;
            var timer=Stopwatch.StartNew();
            int prefix=Path.GetFullPath(path).TrimEnd('\\').Length+1;
            foreach(var entry in Walk(path,totals,token,false,false,DateTime.MinValue,true)) {
                if(progress!=null && timer.ElapsedMilliseconds>=150) {
                    progress.Report(L.T("Files")+": "+totals.Files.ToString("N0",System.Globalization.CultureInfo.CurrentCulture)+" · "+Engine.Size(totals.Bytes));
                    reported=true;
                    timer.Restart();
                }
                int boundary=entry.Path.IndexOf('\\',prefix);
                if(entry.Directory && boundary>=0)continue;
                string key=entry.Directory?entry.Path:boundary<0?"":entry.Path.Substring(0,boundary);
                FolderSize group;
                if(!folders.TryGetValue(key,out group))folders.Add(key,group=new FolderSize{Path=key});
                if(!entry.Directory){group.Files++;group.Bytes+=entry.Length;}
            }
            if(progress!=null&&(!reported||timer.ElapsedMilliseconds>=100))progress.Report(L.T("Files")+": "+totals.Files.ToString("N0",System.Globalization.CultureInfo.CurrentCulture)+" · "+Engine.Size(totals.Bytes));
            return new FolderScan {Totals=totals,Folders=folders.Values.OrderByDescending(g=>g.Bytes).ToList()};
        }
    }

    internal sealed class DuplicateSet {
        public string Hash;
        public ScanEntry[] Files;
    }
    internal sealed class DuplicateScan {
        public int PartialHashes, FullHashes, HardLinkAliasesSkipped, CacheHits;
        public long HashedBytes;
        public readonly List<DuplicateSet> Groups=new List<DuplicateSet>();
        public readonly ScanTotals Totals=new ScanTotals();
    }
    internal static class DuplicateFinder {
        const int Slice=65536;
        internal static int HashParallelism(string rootPath,bool? seekPenaltyOverride=null) {
            // Only parallelize multi-file hashing on confirmed non-seeking media (SSD/NVMe).
            // HDDs, USB drives, and unknown volumes stay strictly sequential to avoid seek thrashing.
            bool? seekPenalty=seekPenaltyOverride ?? FileGuard.QueryVolumeSeekPenalty(rootPath);
            return seekPenalty==false ? Math.Min(4,Math.Max(1,Environment.ProcessorCount)) : 1;
        }
        public static DuplicateScan Find(string path,CancellationToken token,IProgress<string> progress) {
            return Find(path,token,progress,null,null);
        }
        internal static DuplicateScan Find(string path,CancellationToken token,IProgress<string> progress,Action<long,long> onHashProgress,DuplicateHashCache cache=null) {
            token.ThrowIfCancellationRequested();
            var scan=new DuplicateScan();
            var firstBySize=new Dictionary<long,ScanEntry>();
            var repeated=new Dictionary<long,List<ScanEntry>>();
            var reporter=new DuplicateProgress(progress,onHashProgress);
            reporter.Begin(L.T("Scanning"), DuplicateProgress.FileCount(0));
            foreach(var item in FastScanner.Walk(path,scan.Totals,token,false,false,DateTime.MinValue)) {
                if(item.Length>1048576) {
                    List<ScanEntry> group;
                    if(repeated.TryGetValue(item.Length,out group))group.Add(item);
                    else {
                        ScanEntry first;
                        if(firstBySize.TryGetValue(item.Length,out first)) {
                            firstBySize.Remove(item.Length);
                            repeated.Add(item.Length,new List<ScanEntry>{first,item});
                        } else firstBySize.Add(item.Length,item);
                    }
                }
                reporter.Files(scan.Totals.Files);
            }
            reporter.Files(scan.Totals.Files,true);
            if(repeated.Count==0)return scan;
            reporter.Begin(L.T("Size"), DuplicateProgress.FileCount(scan.Totals.Files));
            var repeatedSizes=new List<List<ScanEntry>>();
            foreach(var group in repeated.Values) {
                token.ThrowIfCancellationRequested();
                var distinct=DeduplicateHardlinks(group,false,out int skippedLinks);
                scan.HardLinkAliasesSkipped+=skippedLinks;
                if(distinct.Count>1)repeatedSizes.Add(distinct);
            }
            if(repeatedSizes.Count==0)return scan;
            int parallelism=HashParallelism(path);
            reporter.Begin(L.T("Duplicates"), Engine.Size(0));
            var candidates=repeatedSizes.SelectMany(group=>group).ToList();
            reporter.SetCandidateCount(candidates.Count);
            var fullCandidates=new List<ScanEntry>();
            foreach(var quick in HashGroup(candidates,true,parallelism,token,scan,reporter,null).Values) {
                token.ThrowIfCancellationRequested();
                if(quick.Count<2)continue;
                for(int i=0;i<quick.Count;i++)fullCandidates.Add(quick[i].Item1);
            }
            if(fullCandidates.Count>=2) {
                foreach(var full in HashGroup(fullCandidates,false,parallelism,token,scan,reporter,cache).Values) {
                    token.ThrowIfCancellationRequested();
                    var distinctFull=DeduplicateHardlinks(full.Select(x=>x.Item1),true,out int skippedFull);
                    scan.HardLinkAliasesSkipped+=skippedFull;
                    if(distinctFull.Count<2)continue;
                    scan.Groups.Add(new DuplicateSet {Hash=full[0].Item2,Files=distinctFull.ToArray()});
                }
            }
            cache?.Save();
            token.ThrowIfCancellationRequested();
            scan.HashedBytes=reporter.Bytes;
            return scan;
        }
        static List<ScanEntry> DeduplicateHardlinks(IEnumerable<ScanEntry> items,bool requireMultipleLinks,out int skipped) {
            var result=new List<ScanEntry>();
            var seen=new HashSet<FileGuard.FileKey>();
            skipped=0;
            foreach(var item in items) {
                if(item.HasIdentity && (!requireMultipleLinks || item.Links>1)) {
                    if(!seen.Add(item.Id)){skipped++;continue;}
                }
                result.Add(item);
            }
            return result;
        }
        sealed class DuplicateProgress {
            readonly IProgress<string> output;
            readonly Action<long,long> onHash;
            readonly Stopwatch clock=Stopwatch.StartNew();
            long processed, last=-101, candidateCount;
            string stage;
            internal DuplicateProgress(IProgress<string> output,Action<long,long> onHash=null) {this.output=output;this.onHash=onHash;}
            internal long Bytes {get{return Interlocked.Read(ref processed);}}
            internal void SetCandidateCount(long count) {Interlocked.Exchange(ref candidateCount,count);}
            internal void Begin(string name,string initial) {
                stage=name;
                Interlocked.Exchange(ref last,clock.ElapsedMilliseconds);
                output?.Report(stage+": "+initial);
            }
            bool CanReport() {
                if(output==null && onHash==null)return false;
                long now=clock.ElapsedMilliseconds, previous=Interlocked.Read(ref last);
                return now-previous>=100 && Interlocked.CompareExchange(ref last,now,previous)==previous;
            }
            internal static string FileCount(long count) {return count.ToString("N0",System.Globalization.CultureInfo.CurrentCulture)+" "+L.T("Files");}
            internal void Files(long count,bool force=false) {
                if(output==null)return;
                if(force) {
                    Interlocked.Exchange(ref last,clock.ElapsedMilliseconds);
                    output.Report(stage+": "+FileCount(count));
                } else if(CanReport()) {
                    output.Report(stage+": "+FileCount(count));
                }
            }
            internal void Advance(int count) {
                long total=Interlocked.Add(ref processed,count);
                if(CanReport()) {
                    output?.Report(stage+": "+Engine.Size(total));
                    onHash?.Invoke(Interlocked.Read(ref candidateCount),total);
                }
            }
        }
        const int FullBufferSize=1048576;
        static Dictionary<string,List<(ScanEntry Item1,string Item2)>> HashGroup(IEnumerable<ScanEntry> files,bool partial,int parallelism,
            CancellationToken token,DuplicateScan scan,DuplicateProgress progress,DuplicateHashCache cache) {
            var list=files as IList<ScanEntry> ?? files.ToList();
            var matches=new List<(ScanEntry Item1,string Item2)>(list.Count);
            void ProcessOne(ScanEntry file) {
                token.ThrowIfCancellationRequested();
                try {
                    string hash=null;
                    if(!partial && cache!=null && cache.TryGet(file,out string cached)) {
                        // Verify path, length, timestamps, identity, and populate Links with zero payload bytes read.
                        using(FileGuard.OpenVerifiedRead(file,true,sequentialScan:false)) { }
                        hash=cached;
                        Interlocked.Increment(ref scan.CacheHits);
                    } else {
                        hash=Hash(file,partial,token,progress.Advance);
                        if(!partial)cache?.Put(file,hash);
                    }
                    lock(matches)matches.Add((file,hash));
                    if(partial)Interlocked.Increment(ref scan.PartialHashes);
                    else Interlocked.Increment(ref scan.FullHashes);
                } catch(Exception error) {
                    if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                    lock(scan.Totals)scan.Totals.Error(file.Path,error);
                }
            }
            if(parallelism>1 && list.Count>=2) {
                Parallel.ForEach(list,new ParallelOptions {
                    CancellationToken=token,
                    MaxDegreeOfParallelism=parallelism
                },ProcessOne);
            } else {
                foreach(var file in list)ProcessOne(file);
            }
            matches.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Item1.Path,b.Item1.Path));
            var groups=new Dictionary<string,List<(ScanEntry Item1,string Item2)>>(StringComparer.Ordinal);
            foreach(var match in matches) {
                token.ThrowIfCancellationRequested();
                string key=match.Item1.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+":"+match.Item2;
                if(!groups.TryGetValue(key,out var group))groups.Add(key,group=new List<(ScanEntry,string)>());
                group.Add(match);
            }
            token.ThrowIfCancellationRequested();
            return groups;
        }
        internal static string Hash(ScanEntry entry,bool partial,CancellationToken token,Action<int> onBytes=null) {
            token.ThrowIfCancellationRequested();
            using(var read=FileGuard.OpenVerifiedRead(entry,true,sequentialScan:!partial))
                return HashStream(read.Stream,partial,token,onBytes);
        }
        internal static string HashStream(Stream file,bool partial,CancellationToken token,Action<int> onBytes=null) {
            token.ThrowIfCancellationRequested();
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if(partial && file.CanSeek && file.Length>=Slice*3L) {
                var buffer=ArrayPool<byte>.Shared.Rent(Slice);
                try {
                    long middle=(file.Length-Slice)/2;
                    long end=file.Length-Slice;
                    ReadExactly(file,buffer,0,Slice,token);
                    sha.AppendData(buffer,0,Slice);
                    onBytes?.Invoke(Slice);
                    file.Seek(middle,SeekOrigin.Begin);
                    ReadExactly(file,buffer,0,Slice,token);
                    sha.AppendData(buffer,0,Slice);
                    onBytes?.Invoke(Slice);
                    file.Seek(end,SeekOrigin.Begin);
                    ReadExactly(file,buffer,0,Slice,token);
                    sha.AppendData(buffer,0,Slice);
                    onBytes?.Invoke(Slice);
                    token.ThrowIfCancellationRequested();
                    return Convert.ToBase64String(sha.GetHashAndReset());
                } finally {ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
            }
            var fullBuffer=ArrayPool<byte>.Shared.Rent(FullBufferSize);
            try {
                while(true) {
                    token.ThrowIfCancellationRequested();
                    int read=file.Read(fullBuffer,0,FullBufferSize);
                    token.ThrowIfCancellationRequested();
                    if(read==0)break;
                    sha.AppendData(fullBuffer,0,read);
                    onBytes?.Invoke(read);
                }
                token.ThrowIfCancellationRequested();
                return Convert.ToBase64String(sha.GetHashAndReset());
            } finally {ArrayPool<byte>.Shared.Return(fullBuffer,clearArray:true);}
        }
        static void ReadExactly(Stream stream,byte[] buffer,int offset,int size,CancellationToken token) {
            while(size>0) {
                token.ThrowIfCancellationRequested();
                int read=stream.Read(buffer,offset,size);
                token.ThrowIfCancellationRequested();
                if(read<=0)throw new EndOfStreamException();
                offset+=read;size-=read;
            }
        }
    }
}
