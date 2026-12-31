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
    public sealed class DiskNode {
        public string Name;
        string rootPath;
        public string FullPath {
            get {
                if(Parent==null)return rootPath;
                var parts=new Stack<string>();
                var node=this;
                while(node.Parent!=null){parts.Push(node.Name);node=node.Parent;}
                return Path.Join(node.rootPath,string.Join('\\',parts));
            }
            set=>rootPath=value;
        }

        public record Segment(string kind,long bytes,[property:System.Text.Json.Serialization.JsonIgnore] DiskNode Node);
        public IEnumerable<Segment> Treemap(int limit){
            long rest=TotalBytes-SelfBytes;
            foreach(var child in Children.Take(limit)){
                rest-=child.TotalBytes;
                if(child.TotalBytes>0)yield return new("folder",child.TotalBytes,child);
            }
            if(rest>0)yield return new("other",rest,null);
            if(SelfBytes>0)yield return new("self",SelfBytes,null);
        }
        public DiskNode Parent;
        public long SelfBytes;
        public long SelfFiles;
        public long TotalBytes;
        public long FileCount;
        public long DirectoryCount;
        public readonly List<DiskNode> Children=new List<DiskNode>();
        public long? DeltaBytes;
        public bool IsNew;
        internal int SelfStorageFlags,StorageFlags; // 1 hardlink, 2 offline/cloud, 4 sparse/compressed
        internal long SelfPhysical,SelfCloud,TotalPhysical,TotalCloud;
        // For single-category directories the existing totals are sufficient.
        internal int SingleCategory;
        internal void AddFile(int category,long bytes) {
            if(SelfFiles==0)SingleCategory=category;
            if(SelfCategoryBytes==null && category!=SingleCategory) {
                SelfCategoryBytes=new long[DiskAnalyzer.CategoryCount];
                SelfCategoryFiles=new long[DiskAnalyzer.CategoryCount];
                SelfCategoryBytes[SingleCategory]=SelfBytes;
                SelfCategoryFiles[SingleCategory]=SelfFiles;
            }
            if(SelfCategoryBytes!=null) {
                SelfCategoryBytes[category]+=bytes;
                SelfCategoryFiles[category]++;
            }
            SelfBytes+=bytes;
            SelfFiles++;
        }
        internal long[] SelfCategoryBytes;
        internal long[] SelfCategoryFiles;
    }

    public sealed class DiskFileItem {
        // Retain scanner identities only for entries that survive a bounded heap.
        internal ScanEntry Scanned;
        public string FullPath;
        public string Name;
        public long SizeBytes;
        public long PhysicalBytes;
        public DateTime LastWriteUtc;
    }

    public sealed record DiskExtensionStats(string Extension,long Bytes,long FileCount);

    public sealed class DiskCategoryStats {
        public string Id;
        public long TotalBytes;
        public long FileCount;
        public double SharePercent;
        public List<DiskFileItem> TopFiles=new List<DiskFileItem>();
        public List<DiskExtensionStats> TopExtensions=new List<DiskExtensionStats>();
    }

    public sealed class DiskScanResult {
        internal HashSet<FileGuard.FileKey> HardlinkIds;
        public string RootPath;
        public DiskNode Root;
        public List<ScanEntry> CloudFiles=new();
        public List<DiskFileItem> TopFiles;
        public List<DiskCategoryStats> CategoryBreakdown;
        public List<DiskFileItem> StaleLargeFiles;
        public List<DiskFileItem>[] RecentFiles=[];
        public List<DiskNode> GrowthNodes;
        public ScanTotals Totals;
        public TimeSpan Elapsed;
        public bool HasPreviousSnapshot;
        public DateTime? PreviousSnapshotUtc;
        internal Dictionary<(DiskNode,string),DiskNode> NodesByPath;

        internal sealed class NodeKeyComparer : IEqualityComparer<(DiskNode Parent,string Name)> {
            internal static readonly NodeKeyComparer Instance=new();
            public bool Equals((DiskNode Parent,string Name) x,(DiskNode Parent,string Name) y)=>
                ReferenceEquals(x.Parent,y.Parent)&&StringComparer.OrdinalIgnoreCase.Equals(x.Name,y.Name);
            public int GetHashCode((DiskNode Parent,string Name) obj)=>
                HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Parent),StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
        }

        public DiskNode FindNode(string path) {
            if(String.IsNullOrEmpty(path) || NodesByPath==null)return null;
            var node=Root;
            var full=DiskAnalyzer.NormalizeDirKey(path);
            if(full.Equals(node.FullPath,StringComparison.OrdinalIgnoreCase))return node;
            var prefix=node.FullPath.TrimEnd('\\')+"\\";
            if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
            foreach(var part in full[prefix.Length..].Split('\\'))
                if(!NodesByPath.TryGetValue((node,part),out node))return null;
            return node;
        }

        public bool RemoveFileFromTree(string filePath,long sizeBytes) {
            if(String.IsNullOrEmpty(filePath) || Root==null)return false;
            string normalized=DiskAnalyzer.NormalizeFilePath(filePath);
            long removedSize=sizeBytes>0?sizeBytes:0L;
            if(TopFiles!=null) {
                int idx=TopFiles.FindIndex(f=>String.Equals(f.FullPath,normalized,StringComparison.OrdinalIgnoreCase));
                if(idx>=0) {
                    if(removedSize<=0)removedSize=TopFiles[idx].SizeBytes;
                    TopFiles.RemoveAt(idx);
                }
            }
            if(StaleLargeFiles!=null) {
                int idx=StaleLargeFiles.FindIndex(f=>String.Equals(f.FullPath,normalized,StringComparison.OrdinalIgnoreCase));
                if(idx>=0) {
                    if(removedSize<=0)removedSize=StaleLargeFiles[idx].SizeBytes;
                    StaleLargeFiles.RemoveAt(idx);
                }
            }
            if(CategoryBreakdown!=null) {
                for(int c=0;c<CategoryBreakdown.Count;c++) {
                    var catTop=CategoryBreakdown[c].TopFiles;
                    if(catTop==null)continue;
                    int idx=catTop.FindIndex(f=>String.Equals(f.FullPath,normalized,StringComparison.OrdinalIgnoreCase));
                    if(idx>=0) {
                        if(removedSize<=0)removedSize=catTop[idx].SizeBytes;
                        catTop.RemoveAt(idx);
                    }
                }
            }
            string parentPath=DiskAnalyzer.ParentDirectoryOf(normalized);
            DiskNode node=FindNode(parentPath);
            if(node==null)return false;
            node.SelfBytes=Math.Max(0L,node.SelfBytes-removedSize);
            node.SelfFiles=Math.Max(0L,node.SelfFiles-1L);
            int catIndex=DiskAnalyzer.ClassifyCategoryIndex(normalized);
            if(node.SelfCategoryBytes!=null && catIndex>=0 && catIndex<node.SelfCategoryBytes.Length)
                node.SelfCategoryBytes[catIndex]=Math.Max(0L,node.SelfCategoryBytes[catIndex]-removedSize);
            if(node.SelfCategoryFiles!=null && catIndex>=0 && catIndex<node.SelfCategoryFiles.Length)
                node.SelfCategoryFiles[catIndex]=Math.Max(0L,node.SelfCategoryFiles[catIndex]-1L);
            for(var cur=node;cur!=null;cur=cur.Parent) {
                cur.TotalBytes=Math.Max(0L,cur.TotalBytes-removedSize);
                cur.FileCount=Math.Max(0L,cur.FileCount-1L);
                if(cur.DeltaBytes.HasValue)cur.DeltaBytes=cur.DeltaBytes.Value-removedSize;
                if(cur.Parent!=null)DiskAnalyzer.SortChildren(cur.Parent.Children);
            }
            if(CategoryBreakdown!=null) {
                string catId=DiskAnalyzer.CategoryIdAt(catIndex);
                for(int c=0;c<CategoryBreakdown.Count;c++) {
                    if(String.Equals(CategoryBreakdown[c].Id,catId,StringComparison.Ordinal)) {
                        CategoryBreakdown[c].TotalBytes=Math.Max(0L,CategoryBreakdown[c].TotalBytes-removedSize);
                        CategoryBreakdown[c].FileCount=Math.Max(0L,CategoryBreakdown[c].FileCount-1L);
                        if(catIndex==DiskAnalyzer.CategoryCount-1 && CategoryBreakdown[c].TopExtensions.Count>0) {
                            string ext=DiskAnalyzer.NormalizeOtherExtensionKey(Path.GetFileName(normalized).AsSpan());
                            for(int e=0;e<CategoryBreakdown[c].TopExtensions.Count;e++) {
                                var item=CategoryBreakdown[c].TopExtensions[e];
                                if(String.Equals(item.Extension,ext,StringComparison.OrdinalIgnoreCase)) {
                                    long nb=Math.Max(0L,item.Bytes-removedSize);
                                    long nf=Math.Max(0L,item.FileCount-1L);
                                    if(nf<=0 && nb<=0)CategoryBreakdown[c].TopExtensions.RemoveAt(e);
                                    else CategoryBreakdown[c].TopExtensions[e]=new DiskExtensionStats(item.Extension,nb,nf);
                                    break;
                                }
                            }
                        }
                        break;
                    }
                }
                RefreshCategoryBreakdown();
            }
            if(Totals!=null) {
                Totals.Files=Math.Max(0L,Totals.Files-1L);
                Totals.Bytes=Math.Max(0L,Totals.Bytes-removedSize);
            }
            RebuildGrowthNodes();
            return true;
        }

        public bool RemoveDirectoryFromTree(string directoryPath) {
            if(String.IsNullOrEmpty(directoryPath) || Root==null)return false;
            string key=DiskAnalyzer.NormalizeDirKey(directoryPath);
            DiskNode target=FindNode(key);
            if(target==null || target.Parent==null)return false;

            long removedBytes=target.TotalBytes;
            long removedFiles=target.FileCount;
            long removedDirs=target.DirectoryCount+1L;

            target.Parent.Children.Remove(target);
            for(var cur=target.Parent;cur!=null;cur=cur.Parent) {
                cur.TotalBytes=Math.Max(0L,cur.TotalBytes-removedBytes);
                cur.FileCount=Math.Max(0L,cur.FileCount-removedFiles);
                cur.DirectoryCount=Math.Max(0L,cur.DirectoryCount-removedDirs);
                if(cur.DeltaBytes.HasValue)cur.DeltaBytes=cur.DeltaBytes.Value-removedBytes;
                if(cur.Parent!=null)DiskAnalyzer.SortChildren(cur.Parent.Children);
            }
            DiskAnalyzer.SortChildren(target.Parent.Children);

            var removedCatBytes=new long[DiskAnalyzer.CategoryCount];
            var removedCatFiles=new long[DiskAnalyzer.CategoryCount];
            var stack=new Stack<DiskNode>();
            stack.Push(target);
            while(stack.Count>0) {
                var n=stack.Pop();
                if(NodesByPath!=null)NodesByPath.Remove((n.Parent,n.Name));
                if(n.SelfCategoryBytes==null) {
                    removedCatBytes[n.SingleCategory]+=n.SelfBytes;
                    removedCatFiles[n.SingleCategory]+=n.SelfFiles;
                } else {
                    for(int c=0;c<removedCatBytes.Length && c<n.SelfCategoryBytes.Length;c++)
                        removedCatBytes[c]+=n.SelfCategoryBytes[c];
                }
                if(n.SelfCategoryFiles!=null) {
                    for(int c=0;c<removedCatFiles.Length && c<n.SelfCategoryFiles.Length;c++)
                        removedCatFiles[c]+=n.SelfCategoryFiles[c];
                }
                for(int i=0;i<n.Children.Count;i++)stack.Push(n.Children[i]);
            }

            string prefix=key.EndsWith('\\')?key:key+"\\";
            if(TopFiles!=null) {
                TopFiles.RemoveAll(f=>f.FullPath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
            }
            if(StaleLargeFiles!=null) {
                StaleLargeFiles.RemoveAll(f=>f.FullPath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
            }
            if(CategoryBreakdown!=null) {
                for(int c=0;c<CategoryBreakdown.Count;c++) {
                    var cat=CategoryBreakdown[c];
                    int idx=DiskAnalyzer.CategoryIndexById(cat.Id);
                    if(idx>=0 && idx<removedCatBytes.Length) {
                        cat.TotalBytes=Math.Max(0L,cat.TotalBytes-removedCatBytes[idx]);
                        cat.FileCount=Math.Max(0L,cat.FileCount-removedCatFiles[idx]);
                    }
                    if(cat.TopFiles!=null)
                        cat.TopFiles.RemoveAll(f=>f.FullPath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
                }
                RefreshCategoryBreakdown();
            }
            if(Totals!=null) {
                Totals.Files=Math.Max(0L,Totals.Files-removedFiles);
                Totals.Bytes=Math.Max(0L,Totals.Bytes-removedBytes);
            }
            target.Parent=null;
            RebuildGrowthNodes();
            return true;
        }

        internal void RefreshCategoryBreakdown() {
            if(CategoryBreakdown==null)return;
            CategoryBreakdown.RemoveAll(c=>c.FileCount<=0 && c.TotalBytes<=0);
            long basis=Root!=null?Root.TotalBytes:0L;
            for(int i=0;i<CategoryBreakdown.Count;i++) {
                var cat=CategoryBreakdown[i];
                cat.SharePercent=basis>0?Math.Max(0.0,Math.Min(100.0,cat.TotalBytes*100.0/basis)):0.0;
            }
            CategoryBreakdown.Sort((a,b)=>{
                int cmp=b.TotalBytes.CompareTo(a.TotalBytes);
                if(cmp!=0)return cmp;
                cmp=b.FileCount.CompareTo(a.FileCount);
                return cmp!=0?cmp:DiskAnalyzer.CategoryIndexById(a.Id).CompareTo(DiskAnalyzer.CategoryIndexById(b.Id));
            });
        }

        // Evict the smallest growth first. For equal sizes the last path ranks lowest.
        static readonly IComparer<(DiskNode Node,string Path)> GrowthOrder=
            Comparer<(DiskNode Node,string Path)>.Create((a,b)=>{
                int cmp=Nullable.Compare(a.Node.DeltaBytes,b.Node.DeltaBytes);
                if(cmp!=0)return cmp;
                cmp=a.Node.TotalBytes.CompareTo(b.Node.TotalBytes);
                return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(b.Path??b.Node.FullPath,a.Path??a.Node.FullPath);
            });

        internal void RebuildGrowthNodes(Dictionary<string,DiskNode> scanned=null,CancellationToken token=default) {
            token.ThrowIfCancellationRequested();
            GrowthNodes??=new List<DiskNode>();
            if(NodesByPath==null || Root==null){GrowthNodes.Clear();return;}
            var best=new PriorityQueue<DiskNode,(DiskNode,string)>(GrowthOrder);
            void Consider(DiskNode node,string path){
                token.ThrowIfCancellationRequested();
                if(node==Root || node?.DeltaBytes is not >0)return;
                if(best.Count<DiskAnalyzer.DefaultGrowthNodesLimit)best.Enqueue(node,(node,path));
                else best.EnqueueDequeue(node,(node,path));
            }
            if(scanned!=null){
                foreach(var (path,node) in scanned)Consider(node,path);
            }else{
                foreach(var node in NodesByPath.Values)Consider(node,null);
            }
            token.ThrowIfCancellationRequested();
            GrowthNodes.Clear();
            while(best.TryDequeue(out var node,out _))GrowthNodes.Add(node);
            GrowthNodes.Reverse();
        }
    }

    public static class DiskAnalyzer {
        public const int DefaultTopFilesLimit=100;
        public const int DefaultCategoryTopFilesLimit=50;
        public const long DefaultStaleMinBytes=100L*1024L*1024L;
        public const int DefaultStaleMinAgeDays=180;
        public const int DefaultStaleFilesLimit=100;
        public const int DefaultGrowthNodesLimit=200;
        public const int DefaultSnapshotFolderLimit=200;
        public const long DefaultSnapshotMinBytes=10L*1024L*1024L;
        public const int DefaultMaxSnapshots=24;
        const int MaxTrackedOtherExtensions=2048;
        const int TopOtherExtensionsLimit=12;

        internal const int CategoryCount=8;
        static readonly string[] CategoryIds=new[] {
            "video","images","audio","archives","installers","documents","code","other"
        };
        static readonly string[] VideoExts=[".mp4",".mkv",".avi",".mov",".wmv",".flv",".webm",".m4v",".mpg",".mpeg",".ts",".m2ts",".3gp",".vob"];
        static readonly string[] ImageExts=[".jpg",".jpeg",".png",".gif",".bmp",".webp",".svg",".ico",".tif",".tiff",".heic",".heif",".avif",".psd",".raw",".cr2",".nef",".arw",".dng"];
        static readonly string[] AudioExts=[".mp3",".wav",".flac",".aac",".ogg",".opus",".m4a",".wma",".aiff",".aif",".alac",".mid",".midi"];
        static readonly string[] ArchiveExts=[".zip",".rar",".7z",".tar",".gz",".tgz",".bz2",".xz",".zst",".cab",".lz4",".jar",".war"];
        static readonly string[] InstallerExts=[".iso",".exe",".msi",".msix",".msixbundle",".appx",".appxbundle",".vhdx",".vhd",".img",".dmg",".wim",".esd",".vmdk",".vdi",".msp",".msm"];
        static readonly string[] DocumentExts=[".pdf",".doc",".docx",".xls",".xlsx",".ppt",".pptx",".odt",".ods",".odp",".rtf",".txt",".md",".csv",".epub",".fb2",".djvu",".one"];
        static readonly string[] CodeExts=[
            ".cs",".cpp",".cc",".cxx",".c",".h",".hpp",".py",".js",".jsx",".ts",".tsx",".java",".kt",".go",".rs",".rb",".php",".swift",".lua",".luau",
            ".ps1",".psm1",".sh",".bat",".cmd",".sql",".html",".htm",".css",".scss",".less",".json",".xml",".yaml",".yml",".toml",".ini",".cfg",
            ".sln",".csproj",".vcxproj",".props",".targets",".pdb",".obj",".lib",".dll",".so",".o",".class",".pyc",".map",".nupkg",".whl"
        ];
        static readonly Dictionary<string,int> ExtensionCategoryMap=BuildExtensionCategoryMap();
        static Dictionary<string,int> BuildExtensionCategoryMap() {
            var map=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            AddExtensions(map,0,VideoExts);
            AddExtensions(map,1,ImageExts);
            AddExtensions(map,2,AudioExts);
            AddExtensions(map,3,ArchiveExts);
            AddExtensions(map,4,InstallerExts);
            AddExtensions(map,5,DocumentExts);
            AddExtensions(map,6,CodeExts);
            return map;
        }

        static void AddExtensions(Dictionary<string,int> map,int categoryIndex,string[] extensions) {
            for(int i=0;i<extensions.Length;i++)map[extensions[i]]=categoryIndex;
        }

        internal static string CategoryIdAt(int index) {
            return index>=0 && index<CategoryIds.Length?CategoryIds[index]:CategoryIds[CategoryIds.Length-1];
        }

        internal static int CategoryIndexById(string id) {
            if(String.IsNullOrEmpty(id))return CategoryIds.Length-1;
            for(int i=0;i<CategoryIds.Length;i++)
                if(String.Equals(CategoryIds[i],id,StringComparison.Ordinal))return i;
            return CategoryIds.Length-1;
        }

        public static string ClassifyCategoryId(string fileNameOrPath) {
            return CategoryIdAt(ClassifyCategoryIndex(fileNameOrPath));
        }

        internal static int ClassifyCategoryIndex(string fileNameOrPath)=>
            String.IsNullOrEmpty(fileNameOrPath)?CategoryCount-1:ClassifyCategoryIndex(fileNameOrPath.AsSpan());

        internal static int ClassifyCategoryIndex(ReadOnlySpan<char> fileNameOrPath) {
            if(fileNameOrPath.IsEmpty)return CategoryCount-1;
            int slash=fileNameOrPath.LastIndexOf('\\');
            int dot=fileNameOrPath.LastIndexOf('.');
            if(dot<=slash || dot>=fileNameOrPath.Length-1)return CategoryCount-1;
            return ExtensionCategoryMap.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(fileNameOrPath[dot..],out int cat)?cat:CategoryCount-1;
        }

        const int SnapshotMaxJsonBytes=2*1024*1024;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);

        public sealed class SnapshotFolderEntry {
            public long? PreviousBytes {get;set;}
            public string Path {get;set;}
            public long Bytes {get;set;}
        }

        public sealed class DiskSnapshot {
            public int Version {get;set;}
            public string RootPath {get;set;}
            public string CapturedAtUtc {get;set;}
            public long TotalBytes {get;set;}
            public long? VolumeFreeBytes {get;set;}
            public long? VolumeTotalBytes {get;set;}
            public SnapshotFolderEntry[] Folders {get;set;}
        }

        public static string DefaultSnapshotDirectory {
            get {
                return Path.Combine(
                    AppSettings.AppDataDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                    "disk-snapshots");
            }
        }

        internal static string NormalizeFilePath(string path) {
            if(String.IsNullOrEmpty(path))return "";
            string plain=FileGuard.StripExtendedPrefix(path);
            if(plain.Length<248) {
                try {return FileGuard.StripExtendedPrefix(Path.GetFullPath(plain));}
                catch(PathTooLongException ex) { Debug.WriteLine(ex.GetType().Name); }
            }
            return plain.Replace('/','\\');
        }

        static bool IsCanonicalDirKey(string path) {
            if(path.Length<3 || !Char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\')return false;
            if(path.Length==3)return true;
            if(path[^1] is '\\' or '.' or ' ')return false;
            for(int i=3;i<path.Length;i++) {
                char c=path[i];
                if(c is '/' or '\0')return false;
                if(path[i-1]=='\\' && c is '\\' or '.')return false;
            }
            return true;
        }

        internal static string NormalizeDirKey(string path) {
            if(String.IsNullOrEmpty(path))return "";
            if(IsCanonicalDirKey(path))return path;
            string full=NormalizeFilePath(path);
            if(full.Length>3)full=full.TrimEnd('\\');
            else if(full.Length==2 && full[1]==':')full=full+"\\";
            return full;
        }

        internal static string ParentDirectoryOf(string normalizedPath) {
            if(String.IsNullOrEmpty(normalizedPath) || normalizedPath.Length<=3)return null;
            string trimmed=normalizedPath.TrimEnd('\\');
            int slash=trimmed.LastIndexOf('\\');
            if(slash<2)return null;
            if(slash==2 && trimmed[1]==':')return trimmed.Substring(0,3);
            return trimmed.Substring(0,slash);
        }

        static string DisplayName(string normalizedDir) {
            if(String.IsNullOrEmpty(normalizedDir))return "";
            if(normalizedDir.Length<=3 && normalizedDir.Length>=2 && normalizedDir[1]==':')return normalizedDir;
            int slash=normalizedDir.LastIndexOf('\\');
            if(slash>=0 && slash+1<normalizedDir.Length)return normalizedDir.Substring(slash+1);
            return normalizedDir;
        }

        internal static void SortChildren(List<DiskNode> children) {
            children.Sort((a,b)=>{
                int cmp=b.TotalBytes.CompareTo(a.TotalBytes);
                return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name);
            });
        }

        public static DiskScanResult Analyze(string root,CancellationToken token,IProgress<string> progress=null,ScanTotals totals=null) {
            return Analyze(root,token,progress,totals,DefaultSnapshotDirectory,DefaultSnapshotMinBytes,
                DefaultTopFilesLimit,DefaultSnapshotFolderLimit,DefaultMaxSnapshots,
                DefaultStaleMinBytes,DefaultStaleMinAgeDays,DefaultStaleFilesLimit,null);
        }

        public static DiskScanResult Analyze(string root,CancellationToken token,IProgress<string> progress,ScanTotals totals,
            string snapshotDirectory,long snapshotMinBytes,int topFilesLimit,int snapshotFolderLimit,int maxSnapshots) {
            return Analyze(root,token,progress,totals,snapshotDirectory,snapshotMinBytes,
                topFilesLimit,snapshotFolderLimit,maxSnapshots,
                DefaultStaleMinBytes,DefaultStaleMinAgeDays,DefaultStaleFilesLimit,null);
        }

        internal static string NormalizeOtherExtensionKey(ReadOnlySpan<char> fileName) {
            int dot=fileName.LastIndexOf('.');
            if(dot<=0 || dot>=fileName.Length-1 || fileName.Length-dot>16)return "";
            return fileName[dot..].ToString().ToLowerInvariant();
        }

        static void TrackOtherExtension(Dictionary<string,(long Bytes,long Files)> map,ReadOnlySpan<char> fileName,long bytes) {
            int dot=fileName.LastIndexOf('.');
            ReadOnlySpan<char> ext=(dot>0 && dot<fileName.Length-1 && fileName.Length-dot<=16) ? fileName[dot..] : default;
            if(ext.IsEmpty) {
                ref var slot=ref CollectionsMarshal.GetValueRefOrAddDefault(map,"",out _);
                slot.Bytes+=bytes;
                slot.Files++;
                return;
            }
            var lookup=map.GetAlternateLookup<ReadOnlySpan<char>>();
            if(lookup.TryGetValue(ext,out var cur)) {
                lookup[ext]=(cur.Bytes+bytes,cur.Files+1);
            } else if(map.Count<MaxTrackedOtherExtensions) {
                map[ext.ToString().ToLowerInvariant()]=(bytes,1);
            } else {
                ref var slot=ref CollectionsMarshal.GetValueRefOrAddDefault(map,"",out _);
                slot.Bytes+=bytes;
                slot.Files++;
            }
        }

        static List<DiskExtensionStats> BuildTopOtherExtensions(Dictionary<string,(long Bytes,long Files)> map) {
            if(map.Count==0)return new List<DiskExtensionStats>();
            var list=new List<DiskExtensionStats>(map.Count);
            foreach(var (ext,(bytes,files)) in map) {
                if(files<=0 && bytes<=0)continue;
                list.Add(new DiskExtensionStats(ext,bytes,files));
            }
            list.Sort((a,b)=>{
                int cmp=b.Bytes.CompareTo(a.Bytes);
                if(cmp!=0)return cmp;
                cmp=b.FileCount.CompareTo(a.FileCount);
                return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(a.Extension,b.Extension);
            });
            if(list.Count>TopOtherExtensionsLimit)list.RemoveRange(TopOtherExtensionsLimit,list.Count-TopOtherExtensionsLimit);
            return list;
        }

        public static DiskScanResult Analyze(string root,CancellationToken token,IProgress<string> progress,ScanTotals totals,
            string snapshotDirectory,long snapshotMinBytes,int topFilesLimit,int snapshotFolderLimit,int maxSnapshots,
            long staleMinBytes,int staleMinAgeDays,int staleFilesLimit,DateTime? referenceUtc,IProgress<object> meter=null,bool privacy=false) {
            return AnalyzeInternal(root,token,progress,totals,snapshotDirectory,snapshotMinBytes,
                topFilesLimit,snapshotFolderLimit,maxSnapshots,staleMinBytes,staleMinAgeDays,staleFilesLimit,
                referenceUtc,meter,privacy,null);
        }

        sealed class WorkerAccum {
            internal readonly Dictionary<string,DiskNode> Nodes=new(StringComparer.OrdinalIgnoreCase);
            internal readonly TopFileHeap TopHeap;
            internal readonly TopFileHeap StaleHeap;
            internal readonly TopFileHeap[] Recent;
            internal readonly TopFileHeap[] CatHeaps=new TopFileHeap[CategoryCount];
            internal readonly long[] CatBytes=new long[CategoryCount];
            internal readonly long[] CatFiles=new long[CategoryCount];
            internal readonly List<ScanEntry> CloudFiles=new();
            internal readonly Dictionary<string,(long Bytes,long Files)> OtherExts=new(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<FileGuard.FileKey,(long Bytes,DiskNode Node)> SeenIds=new();
            internal readonly HashSet<FileGuard.FileKey> HardlinkIds=new();

            internal WorkerAccum(int topLimit,int staleLimit,int recentWindows) {
                TopHeap=new TopFileHeap(topLimit);
                StaleHeap=new TopFileHeap(staleLimit);
                Recent=new TopFileHeap[recentWindows];
                for(int i=0;i<recentWindows;i++)Recent[i]=new TopFileHeap(20);
                for(int c=0;c<CategoryCount;c++)CatHeaps[c]=new TopFileHeap(DefaultCategoryTopFilesLimit);
            }
        }

        sealed class SubtreeWork(string dirPath,DiskNode node,FileGuard.FileKey id,bool hasIdentity,FileGuard.DirectoryLease pinnedParent,int depth) {
            internal readonly string DirPath=dirPath;
            internal readonly DiskNode Node=node;
            internal readonly FileGuard.FileKey Id=id;
            internal readonly bool HasIdentity=hasIdentity;
            internal readonly FileGuard.DirectoryLease PinnedParent=pinnedParent;
            internal readonly int Depth=depth;
        }

        sealed class LivePreviewTop3 {
            readonly object gate=new();
            readonly (string Name,long Bytes)[] items=new (string,long)[3];
            int count;
            long minBytes;
            internal void Consider(ReadOnlySpan<char> name,long bytes) {
                if(bytes<=0)return;
                if(count>=3 && bytes<=Volatile.Read(ref minBytes))return;
                string nameStr=name.ToString();
                lock(gate) {
                    if(count<3) {
                        items[count++]=(nameStr,bytes);
                    } else {
                        int minIdx=0;
                        for(int i=1;i<3;i++)if(items[i].Bytes<items[minIdx].Bytes)minIdx=i;
                        if(bytes<=items[minIdx].Bytes)return;
                        items[minIdx]=(nameStr,bytes);
                    }
                    if(count>=3) {
                        long m=items[0].Bytes;
                        if(items[1].Bytes<m)m=items[1].Bytes;
                        if(items[2].Bytes<m)m=items[2].Bytes;
                        Volatile.Write(ref minBytes,m);
                    }
                }
            }
            internal object Snapshot(bool privacy) {
                lock(gate) {
                    if(count==0)return Array.Empty<object>();
                    var copy=new (string Name,long Bytes)[count];
                    Array.Copy(items,copy,count);
                    Array.Sort(copy,(a,b)=>b.Bytes.CompareTo(a.Bytes));
                    var res=new PreviewFile[count];
                    for(int i=0;i<count;i++)res[i]=new(privacy?"••••":copy[i].Name,copy[i].Bytes);
                    return res;
                }
            }
        }

        internal static DiskScanResult AnalyzeInternal(string root,CancellationToken token,IProgress<string> progress,ScanTotals totals,
            string snapshotDirectory,long snapshotMinBytes,int topFilesLimit,int snapshotFolderLimit,int maxSnapshots,
            long staleMinBytes,int staleMinAgeDays,int staleFilesLimit,DateTime? referenceUtc,IProgress<object> meter,bool privacy,
            bool? parallelOverride) {
            if(String.IsNullOrWhiteSpace(root))throw new ArgumentException("Не указан каталог для анализа.");
            if(topFilesLimit<0)topFilesLimit=0;
            if(snapshotFolderLimit<1)snapshotFolderLimit=DefaultSnapshotFolderLimit;
            if(maxSnapshots<1)maxSnapshots=DefaultMaxSnapshots;
            if(snapshotMinBytes<0)snapshotMinBytes=0;
            if(staleMinBytes<0)staleMinBytes=0;
            if(staleMinAgeDays<0)staleMinAgeDays=0;
            if(staleFilesLimit<0)staleFilesLimit=0;
            token.ThrowIfCancellationRequested();

            DateTime nowUtc=referenceUtc.HasValue?referenceUtc.Value.ToUniversalTime():DateTime.UtcNow;
            DateTime staleCutoffUtc=nowUtc.AddDays(-staleMinAgeDays);

            var stats=totals??new ScanTotals();
            var elapsed=Stopwatch.StartNew();
            int reportedFlag=0;
            var reportClock=Stopwatch.StartNew();
            long lastReportMs=-200;

            string rootKey=NormalizeDirKey(root);
            var rootNode=new DiskNode {Name=DisplayName(rootKey),FullPath=rootKey};
            var nodes=new Dictionary<string,DiskNode>(StringComparer.OrdinalIgnoreCase);
            nodes[rootKey]=rootNode;
            var topHeap=new TopFileHeap(topFilesLimit);
            var staleHeap=new TopFileHeap(staleFilesLimit);
            var cutoffs=new[]{nowUtc.AddDays(-1),nowUtc.AddDays(-7),nowUtc.AddDays(-30)};
            var recent=cutoffs.Select(_=>new TopFileHeap(20)).ToArray();
            var catBytes=new long[CategoryCount];
            var catFiles=new long[CategoryCount];
            var cloudFiles=new List<ScanEntry>();
            var otherExts=new Dictionary<string,(long Bytes,long Files)>(StringComparer.OrdinalIgnoreCase);
            var catHeaps=new TopFileHeap[CategoryCount];
            for(int c=0;c<CategoryCount;c++)catHeaps[c]=new TopFileHeap(DefaultCategoryTopFilesLimit);
            var seenFileIds=new Dictionary<FileGuard.FileKey,(long Bytes,DiskNode Node)>();
            var hardlinkIds=new HashSet<FileGuard.FileKey>();

            void RecordFile(ref ScanFileView view,DiskNode node,TopFileHeap tHeap,TopFileHeap sHeap,
                TopFileHeap[] rHeaps,TopFileHeap[] cHeaps,long[] cBytes,long[] cFiles,
                List<ScanEntry> clouds,Dictionary<string,(long Bytes,long Files)> otherMap,LivePreviewTop3 preview,
                Dictionary<FileGuard.FileKey,(long Bytes,DiskNode Node)> idMap,HashSet<FileGuard.FileKey> links) {
                // Cloud placeholders contribute their logical length without opening the content.
                bool sparse=(view.Attributes&0xA00u)!=0;
                long physical=sparse&&!view.CloudOnly?Math.Min(view.AllocatedBytes,view.LocalBytes):view.LocalBytes;
                if(sparse)node.SelfStorageFlags|=4;
                if(view.CloudOnly){
                    Interlocked.Add(ref stats.Bytes,view.LogicalBytes-view.LocalBytes);
                    node.SelfStorageFlags|=2;
                    node.SelfCloud+=Math.Max(0,view.LogicalBytes-view.LocalBytes);
                }
                else if(view.Id.Valid && view.LocalBytes>0 && idMap.Count<2_000_000) {
                    if(!idMap.TryAdd(view.Id,(physical,node))) {
                        var first=idMap[view.Id].Node;
                        first.SelfStorageFlags|=1;
                        node.SelfStorageFlags|=1;
                        links.Add(view.Id);
                        Interlocked.Increment(ref stats.HardlinkDuplicates);
                        Interlocked.Add(ref stats.HardlinkSavedBytes,physical);
                        physical=0;
                    }
                }
                node.SelfPhysical+=physical;
                int catIdx=ClassifyCategoryIndex(view.Name);
                node.AddFile(catIdx,view.LogicalBytes);
                cBytes[catIdx]+=view.LogicalBytes;
                cFiles[catIdx]++;
                if(catIdx==CategoryCount-1)TrackOtherExtension(otherMap,view.Name,view.LogicalBytes);
                ScanEntry materialized=null;
                if(view.CloudOnly){
                    if(clouds.Count<100)clouds.Add(view.Materialize(ref materialized));
                    return;
                }
                preview?.Consider(view.Name,view.LocalBytes);
                if(cHeaps[catIdx].WouldAccept(view.LocalBytes,view.DirPrefix,view.Name))
                    cHeaps[catIdx].Offer(view.Materialize(ref materialized));

                // Walk supplies UTC file times. Windows overlap, each heap is independently bounded.
                if(view.Written>=cutoffs[2] && view.Written<=nowUtc) {
                    for(int i=2;i>=0 && view.Written>=cutoffs[i];i--)
                        if(rHeaps[i].WouldAccept(view.LocalBytes,view.DirPrefix,view.Name))
                            rHeaps[i].Offer(view.Materialize(ref materialized));
                }
                if(tHeap.WouldAccept(view.LocalBytes,view.DirPrefix,view.Name)) {
                    tHeap.Offer(view.Materialize(ref materialized));
                }
                if(sHeap.WouldAccept(view.LocalBytes,view.DirPrefix,view.Name) && view.LocalBytes>=staleMinBytes &&
                    view.Written!=DateTime.MinValue && view.Written.Year<9999 && view.Written<=staleCutoffUtc) {
                    sHeap.Offer(view.Materialize(ref materialized));
                }
            }

            void ReportMeter(string path,string phase="scan",object topPreview=null)=>meter?.Report(new Dictionary<string,object> {
                ["phase"]=phase,
                ["files"]=Interlocked.Read(ref stats.Files),
                ["directories"]=Interlocked.Read(ref stats.Directories),
                ["bytes"]=Interlocked.Read(ref stats.Bytes),
                ["item"]=privacy?"••••":path,
                ["top"]=topPreview??topHeap.Preview(privacy)
            });

            int workerCount=Math.Clamp(Environment.ProcessorCount/2,2,4);
            bool useParallel=parallelOverride ?? (workerCount>1 && FastScanner.Meter.Value==null && FileGuard.QueryVolumeSeekPenalty(rootKey)==false);

            if(useParallel) {
                var livePreview=(meter!=null)?new LivePreviewTop3():null;
                string liveCurrentDir=rootKey;
                void ReportParallelProgress() {
                    if(progress==null && meter==null)return;
                    long nowMs=reportClock.ElapsedMilliseconds;
                    long prev=Interlocked.Read(ref lastReportMs);
                    if(nowMs-prev<150 || Interlocked.CompareExchange(ref lastReportMs,nowMs,prev)!=prev)return;
                    Interlocked.Exchange(ref reportedFlag,1);
                    ReportMeter(Volatile.Read(ref liveCurrentDir),"scan",livePreview?.Snapshot(privacy));
                    progress?.Report(L.T("Files")+": "+Interlocked.Read(ref stats.Files).ToString("N0",CultureInfo.CurrentCulture)+" · "+Engine.Size(Interlocked.Read(ref stats.Bytes)));
                }

                // Breadth-first seed (up to depth 3, max 32 pinned ancestor leases) so every worker opens
                // subtrees with a pinned immediate parent (1 CreateFile per dir, zero ancestor re-walks).
                var seedLeases=new List<FileGuard.DirectoryLease>(32);
                var workList=new List<SubtreeWork>(64);
                var frontier=new Queue<SubtreeWork>();
                IntPtr rootBuf=Marshal.AllocHGlobal(65536);
                char[] rootNames=ArrayPool<char>.Shared.Rent(32768);
                try {
                    string fullRoot=Path.GetFullPath(rootKey);
                    if(FastScanner.TryWalkSingleDirectory(fullRoot,default,false,null,isRoot:true,stats,token,includeCloud:true,
                        rootBuf,rootNames,out var rootLease,(ref ScanFileView view)=>{
                            if(view.Directory) {
                                string dirName=view.Name.ToString();
                                string dirPath=string.Concat(view.DirPrefix,dirName);
                                if(!nodes.ContainsKey(dirPath)) {
                                    var child=new DiskNode{Name=dirName,Parent=rootNode};
                                    nodes.Add(dirPath,child);
                                    rootNode.Children.Add(child);
                                    frontier.Enqueue(new SubtreeWork(dirPath,child,view.Id,view.Id.Valid,null,1));
                                }
                            } else {
                                RecordFile(ref view,rootNode,topHeap,staleHeap,recent,catHeaps,catBytes,catFiles,cloudFiles,otherExts,livePreview,seenFileIds,hardlinkIds);
                            }
                        })) {
                        if(frontier.Count>0) {
                            seedLeases.Add(rootLease);
                            int d1Count=frontier.Count;
                            for(int i=0;i<d1Count;i++) {
                                var item=frontier.Dequeue();
                                frontier.Enqueue(new SubtreeWork(item.DirPath,item.Node,item.Id,item.HasIdentity,rootLease,1));
                            }
                            while(frontier.Count>0 && seedLeases.Count<32 && frontier.Count+workList.Count<workerCount*12) {
                                var item=frontier.Peek();
                                if(item.Depth>=3)break;
                                frontier.Dequeue();
                                int childAdded=0;
                                FileGuard.DirectoryLease itemLease=null;
                                bool opened=FastScanner.TryWalkSingleDirectory(item.DirPath,item.Id,item.HasIdentity,item.PinnedParent,
                                    isRoot:false,stats,token,includeCloud:true,rootBuf,rootNames,out itemLease,(ref ScanFileView view)=>{
                                        if(view.Directory) {
                                            string dirName=view.Name.ToString();
                                            string dirPath=string.Concat(view.DirPrefix,dirName);
                                            if(!nodes.ContainsKey(dirPath)) {
                                                var child=new DiskNode{Name=dirName,Parent=item.Node};
                                                nodes.Add(dirPath,child);
                                                item.Node.Children.Add(child);
                                                frontier.Enqueue(new SubtreeWork(dirPath,child,view.Id,view.Id.Valid,null,item.Depth+1));
                                                childAdded++;
                                            }
                                        } else {
                                            RecordFile(ref view,item.Node,topHeap,staleHeap,recent,catHeaps,catBytes,catFiles,cloudFiles,otherExts,livePreview,seenFileIds,hardlinkIds);
                                        }
                                    });
                                if(opened) {
                                    if(childAdded>0) {
                                        seedLeases.Add(itemLease);
                                        int total=frontier.Count;
                                        for(int i=0;i<total;i++) {
                                            var f=frontier.Dequeue();
                                            frontier.Enqueue(f.PinnedParent==null
                                                ?new SubtreeWork(f.DirPath,f.Node,f.Id,f.HasIdentity,itemLease,f.Depth)
                                                :f);
                                        }
                                    } else {
                                        itemLease.Dispose();
                                    }
                                }
                            }
                            while(frontier.Count>0)workList.Add(frontier.Dequeue());
                        } else {
                            rootLease.Dispose();
                        }
                    }

                    if(workList.Count==1) {
                        var work=workList[0];
                        DiskNode curNode=work.Node;
                        FastScanner.WalkSubtreeDirect(work.DirPath,work.Id,work.HasIdentity,work.PinnedParent,stats,token,includeCloud:true,
                            rootBuf,rootNames,
                            dirPath=>{
                                Volatile.Write(ref liveCurrentDir,dirPath);
                                if(String.Equals(dirPath,work.DirPath,StringComparison.OrdinalIgnoreCase))curNode=work.Node;
                                else if(!nodes.TryGetValue(dirPath,out curNode))curNode=EnsureNode(dirPath,work.DirPath,work.Node,nodes);
                            },
                            (dirName,dirPath)=>{
                                ReportParallelProgress();
                                if(nodes.ContainsKey(dirPath))return;
                                var child=new DiskNode{Name=dirName,Parent=curNode};
                                nodes.Add(dirPath,child);
                                curNode.Children.Add(child);
                            },
                            (ref ScanFileView view)=>{
                                ReportParallelProgress();
                                RecordFile(ref view,curNode,topHeap,staleHeap,recent,catHeaps,catBytes,catFiles,cloudFiles,otherExts,livePreview,seenFileIds,hardlinkIds);
                            });
                    } else if(workList.Count>1) {
                        ArrayPool<char>.Shared.Return(rootNames);rootNames=null;
                        Marshal.FreeHGlobal(rootBuf);rootBuf=IntPtr.Zero;
                        int actualWorkers=Math.Min(workerCount,workList.Count);
                        var accums=new WorkerAccum[actualWorkers];
                        int nextWork=-1;
                        Parallel.For(0,actualWorkers,new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=actualWorkers},w=>{
                            var accum=accums[w]=new WorkerAccum(topFilesLimit,staleFilesLimit,cutoffs.Length);
                            IntPtr wBuf=Marshal.AllocHGlobal(65536);
                            char[] wNames=ArrayPool<char>.Shared.Rent(32768);
                            try {
                                int idx;
                                while((idx=Interlocked.Increment(ref nextWork))<workList.Count) {
                                    token.ThrowIfCancellationRequested();
                                    var work=workList[idx];
                                    DiskNode curNode=work.Node;
                                    FastScanner.WalkSubtreeDirect(work.DirPath,work.Id,work.HasIdentity,work.PinnedParent,stats,token,includeCloud:true,
                                        wBuf,wNames,
                                        dirPath=>{
                                            Volatile.Write(ref liveCurrentDir,dirPath);
                                            if(String.Equals(dirPath,work.DirPath,StringComparison.OrdinalIgnoreCase))curNode=work.Node;
                                            else if(!accum.Nodes.TryGetValue(dirPath,out curNode))
                                                curNode=EnsureNode(dirPath,work.DirPath,work.Node,accum.Nodes);
                                        },
                                        (dirName,dirPath)=>{
                                            ReportParallelProgress();
                                            if(accum.Nodes.ContainsKey(dirPath))return;
                                            var child=new DiskNode{Name=dirName,Parent=curNode};
                                            accum.Nodes.Add(dirPath,child);
                                            curNode.Children.Add(child);
                                        },
                                        (ref ScanFileView view)=>{
                                            ReportParallelProgress();
                                            RecordFile(ref view,curNode,accum.TopHeap,accum.StaleHeap,accum.Recent,
                                                accum.CatHeaps,accum.CatBytes,accum.CatFiles,accum.CloudFiles,accum.OtherExts,livePreview,accum.SeenIds,accum.HardlinkIds);
                                        });
                                }
                            } finally {
                                ArrayPool<char>.Shared.Return(wNames);
                                Marshal.FreeHGlobal(wBuf);
                            }
                        });
                        token.ThrowIfCancellationRequested();

                        for(int w=0;w<actualWorkers;w++) {
                            var a=accums[w];
                            if(a==null)continue;
                            foreach(var kv in a.Nodes)nodes.TryAdd(kv.Key,kv.Value);
                            for(int c=0;c<CategoryCount;c++) {
                                catBytes[c]+=a.CatBytes[c];
                                catFiles[c]+=a.CatFiles[c];
                                catHeaps[c].MergeFrom(a.CatHeaps[c]);
                            }
                            topHeap.MergeFrom(a.TopHeap);
                            staleHeap.MergeFrom(a.StaleHeap);
                            for(int r=0;r<cutoffs.Length;r++)recent[r].MergeFrom(a.Recent[r]);
                            if(a.CloudFiles.Count>0)cloudFiles.AddRange(a.CloudFiles);
                            hardlinkIds.UnionWith(a.HardlinkIds);
                            foreach(var (fid,first) in a.SeenIds) {
                                if(seenFileIds.Count>=2_000_000)break;
                                if(!seenFileIds.TryAdd(fid,first)) {
                                    stats.HardlinkDuplicates++;
                                    stats.HardlinkSavedBytes+=first.Bytes;
                                    seenFileIds[fid].Node.SelfStorageFlags|=1;
                                    first.Node.SelfStorageFlags|=1;
                                    first.Node.SelfPhysical-=first.Bytes;
                                    hardlinkIds.Add(fid);
                                }
                            }
                            foreach(var (ext,(eb,ef)) in a.OtherExts) {
                                if(otherExts.TryGetValue(ext,out var cur))otherExts[ext]=(cur.Bytes+eb,cur.Files+ef);
                                else if(ext.Length==0 || otherExts.Count<MaxTrackedOtherExtensions)otherExts[ext]=(eb,ef);
                                else {
                                    ref var slot=ref CollectionsMarshal.GetValueRefOrAddDefault(otherExts,"",out _);
                                    slot.Bytes+=eb;
                                    slot.Files+=ef;
                                }
                            }
                        }
                        if(cloudFiles.Count>1) {
                            cloudFiles.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path));
                            if(cloudFiles.Count>100)cloudFiles.RemoveRange(100,cloudFiles.Count-100);
                        }
                    }
                } finally {
                    for(int i=seedLeases.Count-1;i>=0;i--)seedLeases[i]?.Dispose();
                    if(rootNames!=null)ArrayPool<char>.Shared.Return(rootNames);
                    if(rootBuf!=IntPtr.Zero)Marshal.FreeHGlobal(rootBuf);
                }
            } else {
                DiskNode currentNode=rootNode;
                string currentDir=rootKey;
                void ReportProgress() {
                    if((progress!=null||meter!=null) && reportClock.ElapsedMilliseconds>=150) {
                        ReportMeter(currentDir);
                        progress?.Report(L.T("Files")+": "+stats.Files.ToString("N0",CultureInfo.CurrentCulture)+" · "+Engine.Size(stats.Bytes));
                        reportedFlag=1;
                        reportClock.Restart();
                    }
                }
                FastScanner.WalkDirect(rootKey,stats,token,includeCloud:true,dirPath=>{
                    currentDir=dirPath;
                    if(!nodes.TryGetValue(dirPath,out currentNode))
                        currentNode=EnsureNode(dirPath,rootKey,rootNode,nodes);
                },(dirName,dirKey)=>{
                    ReportProgress();
                    if(nodes.ContainsKey(dirKey))return;
                    var child=new DiskNode {Name=dirName,Parent=currentNode};
                    nodes.Add(dirKey,child);
                    currentNode.Children.Add(child);
                },(ref ScanFileView view)=>{
                    ReportProgress();
                    RecordFile(ref view,currentNode,topHeap,staleHeap,recent,catHeaps,catBytes,catFiles,cloudFiles,otherExts,null,seenFileIds,hardlinkIds);
                });
                if(cloudFiles.Count>1)cloudFiles.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path));
            }
            token.ThrowIfCancellationRequested();

            ReportMeter(rootKey,"map");
            token.ThrowIfCancellationRequested();
            AggregateTree(rootNode,token);
            var topFiles=topHeap.ToSortedList();
            var staleFiles=staleHeap.ToSortedList();
            var categories=new List<DiskCategoryStats>(CategoryCount);
            for(int c=0;c<CategoryCount;c++) {
                if(catFiles[c]<=0 && catBytes[c]<=0)continue;
                categories.Add(new DiskCategoryStats {
                    Id=CategoryIds[c],
                    TotalBytes=catBytes[c],
                    FileCount=catFiles[c],
                    TopFiles=catHeaps[c].ToSortedList(),
                    TopExtensions=c==CategoryCount-1?BuildTopOtherExtensions(otherExts):new List<DiskExtensionStats>()
                });
            }

            var nodesByPath=new Dictionary<(DiskNode,string),DiskNode>(nodes.Count,DiskScanResult.NodeKeyComparer.Instance);
            foreach(var n in nodes.Values){
                token.ThrowIfCancellationRequested();
                nodesByPath[(n.Parent,n.Name)]=n;
            }
            var result=new DiskScanResult {
                RootPath=rootKey,
                Root=rootNode,
                CloudFiles=cloudFiles,TopFiles=topFiles,HardlinkIds=hardlinkIds,
                CategoryBreakdown=categories,
                StaleLargeFiles=staleFiles,
                RecentFiles=recent.Select(h=>h.ToSortedList()).ToArray(),
                GrowthNodes=new List<DiskNode>(),
                Totals=stats,
                Elapsed=elapsed.Elapsed,
                NodesByPath=nodesByPath
            };
            result.RefreshCategoryBreakdown();

            if(!stats.RootUnavailable && !String.IsNullOrWhiteSpace(snapshotDirectory)) {
                ReportMeter(rootKey,"snapshot");
                ApplyAndSaveSnapshot(result,nodes,snapshotDirectory,snapshotMinBytes,snapshotFolderLimit,maxSnapshots,token);
            }
            token.ThrowIfCancellationRequested();
            result.RebuildGrowthNodes(nodes,token);

            if(progress!=null && (reportedFlag==0||reportClock.ElapsedMilliseconds>=100)) {
                progress.Report(L.T("Files")+": "+stats.Files.ToString("N0",CultureInfo.CurrentCulture)+" · "+Engine.Size(stats.Bytes));
            }
            result.Elapsed=elapsed.Elapsed;
            return result;
        }

        static DiskNode EnsureNode(string dirPath,string rootKey,DiskNode rootNode,Dictionary<string,DiskNode> nodes) {
            if(String.IsNullOrEmpty(dirPath))return rootNode;
            string key=NormalizeDirKey(dirPath);
            DiskNode existing;
            if(nodes.TryGetValue(key,out existing))return existing;
            if(String.Equals(key,rootKey,StringComparison.OrdinalIgnoreCase))return rootNode;

            var chain=new Stack<string>();
            string cur=key;
            DiskNode anchor=rootNode;
            while(!String.IsNullOrEmpty(cur)) {
                if(nodes.TryGetValue(cur,out existing)) {anchor=existing;break;}
                if(cur.Length<=rootKey.Length) {anchor=rootNode;break;}
                chain.Push(cur);
                string up=ParentDirectoryOf(cur);
                if(String.IsNullOrEmpty(up))break;
                string upKey=NormalizeDirKey(up);
                if(String.Equals(upKey,cur,StringComparison.OrdinalIgnoreCase))break;
                cur=upKey;
            }
            while(chain.Count>0) {
                string nextKey=chain.Pop();
                var created=new DiskNode {Name=DisplayName(nextKey),Parent=anchor};
                nodes[nextKey]=created;
                anchor.Children.Add(created);
                anchor=created;
            }
            return anchor;
        }

        static void AggregateTree(DiskNode root,CancellationToken token) {
            var order=new List<DiskNode>();
            var stack=new Stack<DiskNode>();
            stack.Push(root);
            while(stack.Count>0) {
                token.ThrowIfCancellationRequested();
                var current=stack.Pop();
                order.Add(current);
                for(int i=0;i<current.Children.Count;i++)stack.Push(current.Children[i]);
            }
            for(int i=order.Count-1;i>=0;i--) {
                token.ThrowIfCancellationRequested();
                var node=order[i];
                long totalBytes=node.SelfBytes;
                long totalFiles=node.SelfFiles;
                long totalDirs=node.Children.Count;
                node.StorageFlags=node.SelfStorageFlags;
                node.TotalPhysical=node.SelfPhysical;
                node.TotalCloud=node.SelfCloud;
                for(int c=0;c<node.Children.Count;c++) {
                    var child=node.Children[c];
                    totalBytes+=child.TotalBytes;
                    totalFiles+=child.FileCount;
                    totalDirs+=child.DirectoryCount;
                    node.StorageFlags|=child.StorageFlags;
                    node.TotalPhysical+=child.TotalPhysical;
                    node.TotalCloud+=child.TotalCloud;
                }
                node.TotalBytes=totalBytes;
                node.FileCount=totalFiles;
                node.DirectoryCount=totalDirs;
                if(node.Children.Count>1)SortChildren(node.Children);
            }
        }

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

        readonly struct PreviewFile(string label,long length) {
            public string name=>label;
            public long bytes=>length;
        }

        sealed class TopFileHeap {
            readonly int limit;
            readonly List<DiskFileItem> items;

            internal object Preview(bool privacy)=>items.OrderByDescending(f=>f.SizeBytes).Take(3)
                .Select(f=>new PreviewFile(privacy?"••••":f.Name,f.SizeBytes)).ToArray();

            internal TopFileHeap(int limit) {
                this.limit=limit;
                items=new List<DiskFileItem>(0);
            }

            static int ComparePath(string prefix,ReadOnlySpan<char> name,string other) {
                var o=other.AsSpan();
                int pLen=Math.Min(prefix.Length,o.Length);
                int cmp=prefix.AsSpan(0,pLen).CompareTo(o[..pLen],StringComparison.OrdinalIgnoreCase);
                if(cmp!=0)return cmp;
                if(o.Length<prefix.Length)return 1;
                return name.CompareTo(o[prefix.Length..],StringComparison.OrdinalIgnoreCase);
            }

            static bool WorseThan(DiskFileItem a,DiskFileItem b) {
                int cmp=a.SizeBytes.CompareTo(b.SizeBytes);
                if(cmp!=0)return cmp<0;
                return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath,b.FullPath)>0;
            }

            internal bool WouldAccept(long size,string dirPrefix,ReadOnlySpan<char> name) {
                if(limit<=0)return false;
                if(items.Count<limit)return true;
                long min=items[0].SizeBytes;
                if(size!=min)return size>min;
                return ComparePath(dirPrefix,name,items[0].FullPath)<0;
            }

            internal void Offer(ScanEntry entry) {
                long size=entry.Length;
                if(limit<=0)return;
                if(items.Count<limit) {
                    items.Add(new DiskFileItem {Scanned=entry,FullPath=entry.Path,Name=entry.Name,SizeBytes=size,PhysicalBytes=entry.PhysicalBytes,LastWriteUtc=entry.Written});
                    SiftUp(items.Count-1);
                } else if(size>items[0].SizeBytes || (size==items[0].SizeBytes && StringComparer.OrdinalIgnoreCase.Compare(entry.Path,items[0].FullPath)<0)) {
                    var slot=items[0];
                    slot.Scanned=entry;
                    slot.FullPath=entry.Path;
                    slot.Name=entry.Name;
                    slot.SizeBytes=size;
                    slot.PhysicalBytes=entry.PhysicalBytes;
                    slot.LastWriteUtc=entry.Written;
                    SiftDown(0);
                }
            }

            internal void MergeFrom(TopFileHeap other) {
                if(limit<=0 || other==null || other.items.Count==0)return;
                for(int i=0;i<other.items.Count;i++) {
                    var candidate=other.items[i];
                    if(items.Count<limit) {
                        items.Add(candidate);
                        SiftUp(items.Count-1);
                    } else if(WorseThan(items[0],candidate)) {
                        items[0]=candidate;
                        SiftDown(0);
                    }
                }
            }

            void SiftUp(int index) {
                while(index>0) {
                    int parent=(index-1)/2;
                    if(!WorseThan(items[index],items[parent]))break;
                    var tmp=items[parent];items[parent]=items[index];items[index]=tmp;
                    index=parent;
                }
            }

            void SiftDown(int index) {
                int count=items.Count;
                while(true) {
                    int left=index*2+1;
                    if(left>=count)break;
                    int smallest=left;
                    int right=left+1;
                    if(right<count && WorseThan(items[right],items[left]))smallest=right;
                    if(!WorseThan(items[smallest],items[index]))break;
                    var tmp=items[index];items[index]=items[smallest];items[smallest]=tmp;
                    index=smallest;
                }
            }

            internal List<DiskFileItem> ToSortedList() {
                items.Sort((a,b)=>{
                    int cmp=b.SizeBytes.CompareTo(a.SizeBytes);
                    return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(a.FullPath,b.FullPath);
                });
                return items;
            }
        }
    }
}
