using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio {
    internal sealed class DismStoreAnalysis {
        public bool Available;
        public bool RequiresAdmin;
        public bool TimedOut;
        public long ActualSizeBytes;
        public long BackupsBytes;
        public long CacheBytes;
        public long ReclaimableBytes;
        public bool CleanupRecommended;
        public string RawSummary;
        public string Error;
    }

    internal sealed class DismCleanupResult {
        public bool Success;
        public int ExitCode;
        public bool TimedOut;
        public string Summary;
    }

    internal sealed class VssDriveShadowInfo {
        public string Volume;
        public long UsedBytes;
        public long AllocatedBytes;
        public long MaxBytes;
        public bool MaxUnbounded;
    }

    internal sealed class VssShadowAnalysis {
        public bool Available;
        public bool RequiresAdmin;
        public bool TimedOut;
        public readonly List<VssDriveShadowInfo> Volumes=new List<VssDriveShadowInfo>();
        public long TotalUsedBytes;
        public string Error;
    }

    internal sealed class SystemReserveItem {
        public string Id;
        public string Name;
        public long SizeBytes;
        public string SizeText;
        public string Status;
        public string Note;
        public string ActionKind;
        public string ActionArg;
        public bool ActionEnabled;
    }

    internal sealed class SystemStorageSnapshot {
        public bool IsElevated;
        public string SystemDrive;
        public long HiberfilBytes=-1;
        public long PagefileBytes=-1;
        public long SwapfileBytes=-1;
        public bool WindowsOldExists;
        public long WindowsOldBytes=-1;
        public bool WindowsOldTruncated;
        public bool WindowsOldAccessDenied;
        public long WerBytes;
        public long WerFiles;
        public DismStoreAnalysis WinSxS;
        public VssShadowAnalysis Vss;
        public List<DriveRecycleInfo> RecycleByDrive=new List<DriveRecycleInfo>();
        public List<SystemReserveItem> Items=new List<SystemReserveItem>();
    }

    internal static class SystemStorageAnalyzer {
        internal sealed record Reserve(string label,string hint,string status,long? bytes=null,string drive="");
        internal static Reserve Measure(string path,string label,string hint,bool directory,CancellationToken token){
            long bytes=0;
            bool started=false;
            try{
                token.ThrowIfCancellationRequested();
                string normalized=FileGuard.IsAbsoluteDrivePath(path)?FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)):path;
                string nativePath=FileGuard.IsAbsoluteDrivePath(normalized)?FileGuard.NativePath(normalized):normalized;
                for(var parent=Directory.GetParent(normalized);parent!=null;parent=parent.Parent){
                    string parentNative=FileGuard.IsAbsoluteDrivePath(parent.FullName)?FileGuard.NativePath(parent.FullName):parent.FullName;
                    var pAttr=File.GetAttributes(parentNative);
                    if(pAttr.HasFlag(FileAttributes.ReparsePoint)||FileGuard.IsCloud((uint)pAttr))return new(label,hint,"Unavailable");
                }
                var attr=File.GetAttributes(nativePath);
                if(attr.HasFlag(FileAttributes.ReparsePoint)||FileGuard.IsCloud((uint)attr)||directory!=attr.HasFlag(FileAttributes.Directory))
                    return new(label,hint,"Unavailable");
                if(!directory)return new(label,hint,"Measured",new FileInfo(nativePath).Length);
                var totals=new ScanTotals();
                int budget=200000;
                foreach(var entry in FastScanner.Walk(normalized,totals,token,false,false,DateTime.MinValue,false,includeCloud:false)){
                    token.ThrowIfCancellationRequested();
                    if(--budget==0)return new(label,hint,"Incomplete",bytes);
                    started=true;
                    if(!entry.Directory)bytes+=entry.Length;
                }
                if(totals.RootUnavailable){
                    if(totals.AccessDenied>0)return new(label,hint,"Access denied");
                    if(totals.FirstError is FileNotFoundException or DirectoryNotFoundException or Win32Exception {NativeErrorCode:2 or 3})
                        return new(label,hint,"Not found");
                    return new(label,hint,"Unavailable");
                }
                bool partial=totals.Skipped>0||totals.Errors>0;
                return new(label,hint,partial?"Incomplete":"Measured",bytes);
            }catch(OperationCanceledException){throw;}
            catch(Exception e){
                if(started)return new(label,hint,"Incomplete",bytes);
                return new(label,hint,e switch {
                    FileNotFoundException or DirectoryNotFoundException or Win32Exception {NativeErrorCode:2 or 3}=>"Not found",
                    UnauthorizedAccessException or System.Security.SecurityException or Win32Exception {NativeErrorCode:5}=>"Access denied",
                    _=>"Unavailable"
                });
            }
        }
        internal static List<Reserve> Explain(CancellationToken token){
            var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var root=Path.GetPathRoot(windows);
            var rows=new List<Reserve>();
            foreach(var file in new[]{"hiberfil.sys","pagefile.sys","swapfile.sys"})
                rows.Add(Measure(Path.Combine(root,file),file,file=="hiberfil.sys"?"Sleep image":"Paging space",false,token));
            rows.Add(Measure(Path.Combine(root,"Windows.old"),"Windows.old","Rollback files",true,token));
            rows.Add(Measure(Path.Combine(windows,@"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
                "Delivery Optimization","Update cache",true,token));
            void Admin(string label,string hint,Func<long?> query){
                if(!IsElevated()){rows.Add(new(label,hint,"Requires administrator"));return;}
                try{
                    var bytes=query();
                    rows.Add(new(label,hint,bytes.HasValue?"Measured":"Unavailable",bytes));
                }catch(Exception e) when(e is not OperationCanceledException){rows.Add(new(label,hint,"Unavailable"));}
            }
            Admin("WinSxS","Shared components",()=>QueryWinSxS(token,RunSystemCommand) is {Available:true,ActualSizeBytes:>0} store?store.ActualSizeBytes:null);
            Admin("System Restore","Shadow copies",()=>QueryVss(token,RunSystemCommand) is {Available:true} vss?vss.TotalUsedBytes:null);
            int before=rows.Count;
            try{
                foreach(var bin in RecycleBin.QueryByDrive(token))
                    rows.Add(new("Recycle Bin","Deleted files",bin.Error==null?"Measured":"Unavailable",bin.Error==null?bin.Bytes:null,bin.RootPath));
            }catch(Exception e) when(e is not OperationCanceledException){
                Debug.WriteLine("SystemStorage.RecycleBin: "+e.GetType().Name);
            }
            if(rows.Count==before)rows.Add(new("Recycle Bin","Deleted files","Unavailable"));
            return rows;
        }

        static readonly TimeSpan DismAnalyzeTimeout=TimeSpan.FromSeconds(90);
        static readonly TimeSpan DismCleanupTimeout=TimeSpan.FromMinutes(15);
        static readonly TimeSpan VssTimeout=TimeSpan.FromSeconds(20);

        static readonly Regex SizePattern=new Regex(
            @"(?<num>\d+(?:[.,]\d+)?)\s*(?<unit>ТБ|ГБ|МБ|КБ|ТиБ|ГиБ|МиБ|КиБ|Б|TB|GB|MB|KB|TiB|GiB|MiB|KiB|B|байт(?:а|ов)?|bytes?)\b",
            RegexOptions.IgnoreCase|RegexOptions.Compiled);
        static readonly Regex PercentPattern=new Regex(
            @"(?<pct>\d+(?:[.,]\d+)?)\s*%",
            RegexOptions.Compiled);
        static readonly Regex DriveParenPattern=new Regex(
            @"\((?<drive>[A-Za-z]:)\)",
            RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct WIN32_FIND_DATA {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr FindFirstFileW(string lpFileName,out WIN32_FIND_DATA lpFindFileData);

        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern uint GetOEMCP();

        [DllImport("kernel32.dll",SetLastError=true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool FindClose(IntPtr hFindFile);

        static readonly IntPtr InvalidHandle=new IntPtr(-1);

        internal static bool CheckElevation() {
            using(var identity=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        internal static bool IsElevated() {
            try {return CheckElevation();}
            catch {return false;}
        }

        internal static bool TryGetSystemFileSize(string path,out long sizeBytes) {
            sizeBytes=-1;
            if(String.IsNullOrWhiteSpace(path))return false;
            try {
                WIN32_FIND_DATA data;
                string probe=FileGuard.IsAbsoluteDrivePath(path)?FileGuard.NativePath(path):FileGuard.StripExtendedPrefix(path);
                IntPtr handle=FindFirstFileW(probe,out data);
                if(handle==InvalidHandle)return false;
                try {
                    if((data.dwFileAttributes & 0x10)!=0)return false; // directory
                    sizeBytes=((long)data.nFileSizeHigh<<32)|(long)data.nFileSizeLow;
                    return true;
                } finally {
                    FindClose(handle);
                }
            } catch {
                return false;
            }
        }

        internal static bool TryParseHumanSize(string text,out long bytes) {
            bytes=0;
            if(String.IsNullOrWhiteSpace(text))return false;
            string cleaned=text.Replace('\u00A0',' ').Trim();
            var match=SizePattern.Match(cleaned);
            if(!match.Success)return false;
            string numText=match.Groups["num"].Value.Replace(',','.');
            double value;
            if(!Double.TryParse(numText,NumberStyles.Float,CultureInfo.InvariantCulture,out value) || value<0)
                return false;
            string unit=match.Groups["unit"].Value.ToLowerInvariant();
            double factor=1.0;
            if(unit=="тб" || unit=="тиб" || unit=="tb" || unit=="tib")factor=1024.0*1024.0*1024.0*1024.0;
            else if(unit=="гб" || unit=="гиб" || unit=="gb" || unit=="gib")factor=1024.0*1024.0*1024.0;
            else if(unit=="мб" || unit=="миб" || unit=="mb" || unit=="mib")factor=1024.0*1024.0;
            else if(unit=="кб" || unit=="киб" || unit=="kb" || unit=="kib")factor=1024.0;
            double scaled=value*factor;
            if(scaled>=long.MaxValue)bytes=long.MaxValue;
            else bytes=(long)Math.Round(scaled);
            return true;
        }

        internal static DismStoreAnalysis ParseDismAnalysis(string output) {
            var result=new DismStoreAnalysis();
            if(String.IsNullOrWhiteSpace(output)) {
                result.Error="Пустой ответ DISM.";
                return result;
            }

            bool sawMetric=false;
            string[] lines=output.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<lines.Length;i++) {
                string line=lines[i].Trim();
                int colon=line.IndexOf(':');
                if(colon<=0 || colon>=line.Length-1)continue;
                string key=line.Substring(0,colon).Trim();
                string val=line.Substring(colon+1).Trim();
                string keyLow=key.ToLowerInvariant();

                long parsedBytes;
                if(keyLow.Contains("actual size") || keyLow.Contains("фактический размер")) {
                    if(TryParseHumanSize(val,out parsedBytes)) {
                        result.ActualSizeBytes=parsedBytes;
                        sawMetric=true;
                    }
                } else if(keyLow.Contains("backups and disabled") || keyLow.Contains("резервные копии")) {
                    if(TryParseHumanSize(val,out parsedBytes)) {
                        result.BackupsBytes=parsedBytes;
                        sawMetric=true;
                    }
                } else if(keyLow.Contains("cache and temporary") || keyLow.Contains("кэш и временные")) {
                    if(TryParseHumanSize(val,out parsedBytes)) {
                        result.CacheBytes=parsedBytes;
                        sawMetric=true;
                    }
                } else if(keyLow.Contains("cleanup recommended") || keyLow.Contains("рекомендуется очистка")) {
                    string valLow=val.ToLowerInvariant();
                    result.CleanupRecommended=valLow.StartsWith("yes",StringComparison.Ordinal) ||
                        valLow.StartsWith("да",StringComparison.Ordinal);
                    sawMetric=true;
                }
            }

            result.ReclaimableBytes=Math.Max(0L,result.BackupsBytes)+Math.Max(0L,result.CacheBytes);
            result.Available=sawMetric;
            if(sawMetric) {
                result.RawSummary="Фактический размер: "+Engine.Size(result.ActualSizeBytes)+
                    (result.ReclaimableBytes>0?" · можно освободить ~"+Engine.Size(result.ReclaimableBytes):"")+
                    (result.CleanupRecommended?" · очистка рекомендуется":" · очистка не требуется");
            } else {
                result.Error="Не удалось разобрать отчёт DISM.";
            }
            return result;
        }

        static readonly char[] LineBreaks=['\r','\n'];
        internal static VssShadowAnalysis ParseVssShadowStorage(string output) {
            var result=new VssShadowAnalysis();
            if(String.IsNullOrWhiteSpace(output)) {
                result.Error="Пустой ответ vssadmin.";
                return result;
            }
            string lowAll=output.ToLowerInvariant();
            if(lowAll.Contains("no items found") || lowAll.Contains("отсутствуют элементы") ||
                lowAll.Contains("не найдены элементы")) {
                result.Available=true;
                return result;
            }

            VssDriveShadowInfo current=null;
            bool sawAny=false;
            string[] lines=output.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<lines.Length;i++) {
                string line=lines[i].Trim();
                int colon=line.IndexOf(':');
                if(colon<=0 || colon>=line.Length-1)continue;
                string key=line.Substring(0,colon).Trim();
                string val=line.Substring(colon+1).Trim();
                string keyLow=key.ToLowerInvariant();

                if(keyLow=="for volume" || keyLow=="для тома") {
                    current=new VssDriveShadowInfo();
                    var m=DriveParenPattern.Match(val);
                    current.Volume=m.Success?m.Groups["drive"].Value.ToUpperInvariant()+"\\":val;
                    result.Volumes.Add(current);
                    sawAny=true;
                    continue;
                }
                if(current==null)continue;

                if(keyLow.Contains("used shadow copy") || keyLow.Contains("использовано")) {
                    long bytes;
                    if(TryParseHumanSize(StripParenSuffix(val),out bytes)) {
                        current.UsedBytes=bytes;
                        sawAny=true;
                    }
                } else if(keyLow.Contains("allocated shadow copy") || keyLow.Contains("выделено")) {
                    long bytes;
                    if(TryParseHumanSize(StripParenSuffix(val),out bytes)) {
                        current.AllocatedBytes=bytes;
                        sawAny=true;
                    }
                } else if(keyLow.Contains("maximum shadow copy") || keyLow.Contains("максимальн")) {
                    string valLow=val.ToLowerInvariant();
                    if(valLow.Contains("unbounded") || valLow.Contains("не огранич") || valLow.Contains("без огранич")) {
                        current.MaxUnbounded=true;
                        sawAny=true;
                    } else {
                        long bytes;
                        if(TryParseHumanSize(StripParenSuffix(val),out bytes)) {
                            current.MaxBytes=bytes;
                            sawAny=true;
                        }
                    }
                }
            }

            long totalUsed=0;
            for(int i=0;i<result.Volumes.Count;i++)totalUsed+=result.Volumes[i].UsedBytes;
            result.TotalUsedBytes=totalUsed;
            result.Available=sawAny;
            if(!sawAny)result.Error="Не удалось разобрать вывод vssadmin.";
            return result;
        }

        static string StripParenSuffix(string text) {
            if(String.IsNullOrEmpty(text))return "";
            int idx=text.IndexOf('(');
            return idx>0?text.Substring(0,idx).Trim():text.Trim();
        }

        internal static SystemStorageSnapshot Analyze(CancellationToken token,bool includeSlowDism=true,
            Func<string,string,TimeSpan,CancellationToken,Action<string>,CommandRunResult> runner=null) {
            token.ThrowIfCancellationRequested();
            bool elevated=IsElevated();
            string systemDrive=Path.GetPathRoot(Environment.SystemDirectory);
            if(String.IsNullOrEmpty(systemDrive))systemDrive="C:\\";

            var snapshot=new SystemStorageSnapshot {
                IsElevated=elevated,
                SystemDrive=systemDrive
            };

            long size;
            if(TryGetSystemFileSize(Path.Combine(systemDrive,"hiberfil.sys"),out size))snapshot.HiberfilBytes=size;
            if(TryGetSystemFileSize(Path.Combine(systemDrive,"pagefile.sys"),out size))snapshot.PagefileBytes=size;
            if(TryGetSystemFileSize(Path.Combine(systemDrive,"swapfile.sys"),out size))snapshot.SwapfileBytes=size;

            token.ThrowIfCancellationRequested();
            InspectWindowsOld(Path.Combine(systemDrive,"Windows.old"),snapshot,token);

            token.ThrowIfCancellationRequested();
            InspectWer(snapshot,token);

            token.ThrowIfCancellationRequested();
            snapshot.RecycleByDrive=RecycleBin.QueryByDrive(token);

            var exec=runner??RunSystemCommand;

            token.ThrowIfCancellationRequested();
            if(!elevated) {
                snapshot.WinSxS=new DismStoreAnalysis {
                    Available=false,
                    RequiresAdmin=true,
                    Error="Требуются права администратора"
                };
            } else if(includeSlowDism) {
                snapshot.WinSxS=QueryWinSxS(token,exec);
            } else {
                snapshot.WinSxS=new DismStoreAnalysis {
                    Available=false,
                    RequiresAdmin=false,
                    Error="Анализ DISM пропущен"
                };
            }

            token.ThrowIfCancellationRequested();
            if(!elevated) {
                snapshot.Vss=new VssShadowAnalysis {
                    Available=false,
                    RequiresAdmin=true,
                    Error="Требуются права администратора"
                };
            } else {
                snapshot.Vss=QueryVss(token,exec);
            }

            snapshot.Items=BuildReserveItems(snapshot);
            return snapshot;
        }

        static void InspectWindowsOld(string path,SystemStorageSnapshot snapshot,CancellationToken token) {
            try {
                if(!FileGuard.DirectoryExists(path)) {
                    snapshot.WindowsOldExists=false;
                    return;
                }
                snapshot.WindowsOldExists=true;
                var totals=new ScanTotals();
                long bytes=0;
                int count=0;
                const int MaxEntries=40000;
                var clock=Stopwatch.StartNew();
                foreach(var entry in FastScanner.Walk(path,totals,token,false,false,DateTime.MinValue,false)) {
                    bytes+=entry.Length;
                    count++;
                    if(count>=MaxEntries || clock.ElapsedMilliseconds>=2000) {
                        snapshot.WindowsOldTruncated=true;
                        break;
                    }
                }
                if(totals.RootUnavailable) {
                    snapshot.WindowsOldAccessDenied=true;
                    snapshot.WindowsOldBytes=-1;
                } else {
                    snapshot.WindowsOldBytes=bytes;
                }
            } catch(OperationCanceledException) {throw;}
            catch {
                snapshot.WindowsOldAccessDenied=true;
                snapshot.WindowsOldBytes=-1;
            }
        }

        static void InspectWer(SystemStorageSnapshot snapshot,CancellationToken token) {
            string programData=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if(String.IsNullOrEmpty(programData))return;
            string[] werDirs=new[] {
                Path.Combine(programData,@"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(programData,@"Microsoft\Windows\WER\ReportQueue")
            };
            long totalBytes=0;
            long totalFiles=0;
            for(int i=0;i<werDirs.Length;i++) {
                token.ThrowIfCancellationRequested();
                string dir=werDirs[i];
                if(!FileGuard.DirectoryExists(dir))continue;
                try {
                    var totals=new ScanTotals();
                    int seen=0;
                    foreach(var entry in FastScanner.Walk(dir,totals,token,false,false,DateTime.MinValue,false)) {
                        totalBytes+=entry.Length;
                        totalFiles++;
                        if(++seen>=20000)break;
                    }
                } catch(OperationCanceledException) {throw;}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException) {
                    Debug.WriteLine("SystemStorage.Wer: "+ex.GetType().Name);
                }
            }
            snapshot.WerBytes=totalBytes;
            snapshot.WerFiles=totalFiles;
        }

        internal static DismStoreAnalysis QueryWinSxS(CancellationToken token,
            Func<string,string,TimeSpan,CancellationToken,Action<string>,CommandRunResult> exec) {
            string dismPath=Path.Combine(Environment.SystemDirectory,"dism.exe");
            var run=exec(dismPath,"/Online /English /Cleanup-Image /AnalyzeComponentStore",DismAnalyzeTimeout,token,null);
            if(run.TimedOut) {
                return new DismStoreAnalysis {
                    Available=false,
                    TimedOut=true,
                    Error="Истекло время ожидания dism.exe."
                };
            }
            if(run.ExitCode!=0 && String.IsNullOrWhiteSpace(run.StdOut)) {
                return new DismStoreAnalysis {
                    Available=false,
                    Error="dism.exe вернул код "+run.ExitCode
                };
            }
            var parsed=ParseDismAnalysis(run.StdOut);
            if(!parsed.Available && run.ExitCode!=0)
                parsed.Error="dism.exe вернул код "+run.ExitCode;
            return parsed;
        }

        internal static VssShadowAnalysis QueryVss(CancellationToken token,
            Func<string,string,TimeSpan,CancellationToken,Action<string>,CommandRunResult> exec) {
            string vssPath=Path.Combine(Environment.SystemDirectory,"vssadmin.exe");
            var run=exec(vssPath,"list shadowstorage",VssTimeout,token,null);
            if(run.TimedOut) {
                return new VssShadowAnalysis {
                    Available=false,
                    TimedOut=true,
                    Error="Истекло время ожидания vssadmin.exe."
                };
            }
            var parsed=ParseVssShadowStorage(run.StdOut);
            if(!parsed.Available && !String.IsNullOrWhiteSpace(run.StdErr))
                parsed.Error=run.StdErr.Trim();
            return parsed;
        }

        internal static DismCleanupResult RunWinSxSCleanup(CancellationToken token,Action<int,int> onProgress=null,
            Func<string,string,TimeSpan,CancellationToken,Action<string>,CommandRunResult> runner=null) {
            if(!IsElevated() && runner==null)
                throw new UnauthorizedAccessException("Для очистки хранилища компонентов WinSxS требуются права администратора.");
            string dismPath=Path.Combine(Environment.SystemDirectory,"dism.exe");
            const string dismArgs="/Online /English /Cleanup-Image /StartComponentCleanup";
            int lastPercent=0;
            if(onProgress!=null)onProgress(0,100);
            Action<string> onLine=line=>{
                if(onProgress==null || String.IsNullOrEmpty(line))return;
                var match=PercentPattern.Match(line);
                if(match.Success) {
                    double pct;
                    if(Double.TryParse(match.Groups["pct"].Value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out pct)) {
                        int val=Math.Max(0,Math.Min(100,(int)Math.Round(pct)));
                        if(val>lastPercent) {
                            lastPercent=val;
                            onProgress(val,100);
                        }
                    }
                }
            };
            var run=runner!=null
                ?runner(dismPath,dismArgs,DismCleanupTimeout,token,onLine)
                :RunSystemCommand(dismPath,dismArgs,DismCleanupTimeout,token,onLine,mutating:true);
            if(onProgress!=null)onProgress(100,100);
            if(run.TimedOut) {
                return new DismCleanupResult {
                    Success=false,
                    ExitCode=-1,
                    TimedOut=true,
                    Summary="Очистка WinSxS превысила лимит времени ожидания и может продолжаться в фоне. Проверьте состояние позже."
                };
            }
            if(run.ExitCode==0) {
                return new DismCleanupResult {
                    Success=true,
                    ExitCode=0,
                    Summary="Очистка хранилища компонентов WinSxS (DISM) успешно завершена."
                };
            }
            string detail=!String.IsNullOrWhiteSpace(run.StdErr)?run.StdErr.Trim():
                !String.IsNullOrWhiteSpace(run.StdOut)?LastNonEmptyLine(run.StdOut):
                "код возврата "+run.ExitCode;
            return new DismCleanupResult {
                Success=false,
                ExitCode=run.ExitCode,
                Summary="DISM завершился с ошибкой ("+run.ExitCode+"): "+detail
            };
        }

        static string LastNonEmptyLine(string text) {
            if(String.IsNullOrWhiteSpace(text))return "";
            string[] lines=text.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            return lines.Length>0?lines[lines.Length-1].Trim():"";
        }

        internal static List<SystemReserveItem> BuildReserveItems(SystemStorageSnapshot snap) {
            var items=new List<SystemReserveItem>();
            if(snap==null)return items;

            // 1. WinSxS Component Store
            if(snap.WinSxS!=null) {
                if(snap.WinSxS.RequiresAdmin) {
                    items.Add(new SystemReserveItem {
                        Id="winsxs",
                        Name="Хранилище компонентов Windows (WinSxS)",
                        SizeBytes=-1,
                        SizeText="—",
                        Status="Требуются права администратора",
                        Note="Запустите Cleanup Studio от имени администратора для безопасного анализа и очистки через DISM.",
                        ActionKind="winsxs-clean",
                        ActionEnabled=false
                    });
                } else if(snap.WinSxS.Available) {
                    string sizeText=Engine.Size(snap.WinSxS.ActualSizeBytes);
                    string status=snap.WinSxS.CleanupRecommended
                        ?"Рекомендуется очистка (резерв ~"+Engine.Size(snap.WinSxS.ReclaimableBytes)+")"
                        :"Очистка не требуется";
                    items.Add(new SystemReserveItem {
                        Id="winsxs",
                        Name="Хранилище компонентов Windows (WinSxS)",
                        SizeBytes=snap.WinSxS.ActualSizeBytes,
                        SizeText=sizeText,
                        Status=status,
                        Note="Официальная очистка DISM (/StartComponentCleanup). После очистки откат ранее установленных обновлений Windows станет невозможен.",
                        ActionKind="winsxs-clean",
                        ActionEnabled=snap.IsElevated
                    });
                } else {
                    items.Add(new SystemReserveItem {
                        Id="winsxs",
                        Name="Хранилище компонентов Windows (WinSxS)",
                        SizeBytes=-1,
                        SizeText="—",
                        Status=snap.WinSxS.Error??"Недоступно",
                        Note="Безопасная диагностика хранилища компонентов через dism.exe.",
                        ActionKind="winsxs-clean",
                        ActionEnabled=snap.IsElevated
                    });
                }
            }

            // 2. Recycle Bin per drive
            if(snap.RecycleByDrive!=null) {
                for(int i=0;i<snap.RecycleByDrive.Count;i++) {
                    var drv=snap.RecycleByDrive[i];
                    bool hasErr=!String.IsNullOrEmpty(drv.Error);
                    items.Add(new SystemReserveItem {
                        Id="bin-"+drv.RootPath,
                        Name="Корзина ("+drv.RootPath+")",
                        SizeBytes=hasErr?-1:drv.Bytes,
                        SizeText=hasErr?"—":Engine.Size(drv.Bytes),
                        Status=hasErr?drv.Error:(drv.ItemCount==0?"Пусто":"Объектов: "+drv.ItemCount.ToString("N0",System.Globalization.CultureInfo.CurrentCulture)),
                        Note="Выборочная очистка Корзины только для локального тома "+drv.RootPath+" через Shell API.",
                        ActionKind="empty-bin-drive",
                        ActionArg=drv.RootPath,
                        ActionEnabled=!hasErr && drv.ItemCount>0
                    });
                }
            }

            // 3. System files (hiberfil / pagefile / swapfile)
            items.Add(new SystemReserveItem {
                Id="hiberfil",
                Name="Файл гибернации (hiberfil.sys)",
                SizeBytes=snap.HiberfilBytes,
                SizeText=snap.HiberfilBytes>=0?Engine.Size(snap.HiberfilBytes):"Отсутствует",
                Status=snap.HiberfilBytes>=0?"Управляется Windows (powercfg)":"Не используется",
                Note="Используется для быстрого запуска и гибернации. Только диагностика; напрямую не удаляется.",
                ActionKind="none",
                ActionEnabled=false
            });
            items.Add(new SystemReserveItem {
                Id="pagefile",
                Name="Файл подкачки (pagefile.sys)",
                SizeBytes=snap.PagefileBytes,
                SizeText=snap.PagefileBytes>=0?Engine.Size(snap.PagefileBytes):"Отсутствует",
                Status=snap.PagefileBytes>=0?"Системная виртуальная память":"Не обнаружен на системном томе",
                Note="Управляется подсистемой памяти Windows. Напрямую не удаляется.",
                ActionKind="none",
                ActionEnabled=false
            });
            if(snap.SwapfileBytes>=0) {
                items.Add(new SystemReserveItem {
                    Id="swapfile",
                    Name="Файл подкачки UWP (swapfile.sys)",
                    SizeBytes=snap.SwapfileBytes,
                    SizeText=Engine.Size(snap.SwapfileBytes),
                    Status="Управляется Windows",
                    Note="Системный файл приостановки современных приложений Windows. Напрямую не удаляется.",
                    ActionKind="none",
                    ActionEnabled=false
                });
            }

            // 4. Windows.old
            if(snap.WindowsOldExists) {
                string sizeText=snap.WindowsOldBytes>=0
                    ?(snap.WindowsOldTruncated?"≥ ":"")+Engine.Size(snap.WindowsOldBytes)
                    :"—";
                items.Add(new SystemReserveItem {
                    Id="windows-old",
                    Name="Предыдущая установка Windows (Windows.old)",
                    SizeBytes=snap.WindowsOldBytes,
                    SizeText=sizeText,
                    Status=snap.WindowsOldAccessDenied
                        ?"Найдена (очистка через Параметры Windows)"
                        :"Найдена (рекомендуется «Память устройства»)",
                    Note="Безопасно удаляется штатным экраном Windows «Память устройства» (ms-settings:storagesense).",
                    ActionKind="open-storage-sense",
                    ActionEnabled=true
                });
            } else {
                items.Add(new SystemReserveItem {
                    Id="windows-old",
                    Name="Предыдущая установка Windows (Windows.old)",
                    SizeBytes=0,
                    SizeText="0 Б",
                    Status="Не найдена",
                    Note="Папка предыдущей установки Windows отсутствует.",
                    ActionKind="open-storage-sense",
                    ActionEnabled=true
                });
            }

            // 5. VSS Shadow Storage
            if(snap.Vss!=null) {
                if(snap.Vss.RequiresAdmin) {
                    items.Add(new SystemReserveItem {
                        Id="vss",
                        Name="Точки восстановления (VSS)",
                        SizeBytes=-1,
                        SizeText="—",
                        Status="Требуются права администратора",
                        Note="Управление теневыми копиями доступно в штатном окне «Защита системы» (SystemPropertiesProtection.exe).",
                        ActionKind="open-vss",
                        ActionEnabled=true
                    });
                } else if(snap.Vss.Available) {
                    string volSummary=snap.Vss.Volumes.Count==0
                        ?"Теневые копии не используются"
                        :"Томов: "+snap.Vss.Volumes.Count+" · использовано "+Engine.Size(snap.Vss.TotalUsedBytes);
                    items.Add(new SystemReserveItem {
                        Id="vss",
                        Name="Точки восстановления (VSS)",
                        SizeBytes=snap.Vss.TotalUsedBytes,
                        SizeText=Engine.Size(snap.Vss.TotalUsedBytes),
                        Status=volSummary,
                        Note="Безопасная настройка лимитов и удаление старых точек восстановления через «Защита системы».",
                        ActionKind="open-vss",
                        ActionEnabled=true
                    });
                } else {
                    items.Add(new SystemReserveItem {
                        Id="vss",
                        Name="Точки восстановления (VSS)",
                        SizeBytes=-1,
                        SizeText="—",
                        Status=snap.Vss.Error??"Недоступно",
                        Note="Открыть штатное окно «Защита системы» (SystemPropertiesProtection.exe).",
                        ActionKind="open-vss",
                        ActionEnabled=true
                    });
                }
            }

            // 6. WER
            items.Add(new SystemReserveItem {
                Id="wer",
                Name="Отчёты об ошибках Windows (WER)",
                SizeBytes=snap.WerBytes,
                SizeText=Engine.Size(snap.WerBytes),
                Status=snap.WerFiles>0?"Файлов: "+snap.WerFiles.ToString("N0",System.Globalization.CultureInfo.CurrentCulture):"Пусто",
                Note="Оценка объёма %ProgramData%\\Microsoft\\Windows\\WER\\ReportArchive и ReportQueue (очистка через «Память устройства»).",
                ActionKind="open-storage-sense",
                ActionEnabled=true
            });

            return items;
        }

        internal sealed class CommandRunResult {
            public int ExitCode;
            public string StdOut;
            public string StdErr;
            public bool TimedOut;
        }

        internal static Encoding ResolveConsoleEncoding() {
            try {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                int cp=(int)GetOEMCP();
                if(cp>0)return Encoding.GetEncoding(cp);
            } catch(Exception ex) when(ex is ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException) {
                Debug.WriteLine("SystemStorage.OemCp: "+ex.GetType().Name);
            }
            try {
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            } catch {
                return Encoding.UTF8;
            }
        }

        internal static ProcessStartInfo BuildSystemCommandInfo(string exePath,string[] arguments,Encoding encoding=null) {
            var info=new ProcessStartInfo(exePath) {
                UseShellExecute=false,
                CreateNoWindow=true,
                WorkingDirectory=Environment.SystemDirectory,
                RedirectStandardOutput=true,
                RedirectStandardError=true,
                StandardOutputEncoding=encoding??ResolveConsoleEncoding(),
                StandardErrorEncoding=encoding??ResolveConsoleEncoding()
            };
            if(arguments!=null) {
                foreach(string arg in arguments) {
                    if(!String.IsNullOrEmpty(arg))info.ArgumentList.Add(arg);
                }
            }
            return info;
        }

        internal static CommandRunResult RunSystemCommand(string exePath,string arguments,TimeSpan timeout,
            CancellationToken cancel,Action<string> onOutputLine) {
            return RunSystemCommand(exePath,arguments,timeout,cancel,onOutputLine,mutating:false);
        }

        internal static CommandRunResult RunSystemCommand(string exePath,string arguments,TimeSpan timeout,
            CancellationToken cancel,Action<string> onOutputLine,bool mutating) {
            cancel.ThrowIfCancellationRequested();
            string[] tokens=String.IsNullOrWhiteSpace(arguments)
                ?Array.Empty<string>()
                :arguments.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var info=BuildSystemCommandInfo(exePath,tokens);
            using(var process=Process.Start(info)) {
                if(process==null)throw new IOException("Не удалось запустить "+Path.GetFileName(exePath)+".");
                using(var job=mutating?null:ChildProcessJob.Attach(process)) {
                    var stdoutTask=ReadLinesBounded(process.StandardOutput,256*1024,onOutputLine);
                    var stderrTask=ReadLinesBounded(process.StandardError,64*1024,null);
                    try {
                        var clock=Stopwatch.StartNew();
                        while(true) {
                            cancel.ThrowIfCancellationRequested();
                            if(clock.Elapsed>timeout) {
                                return new CommandRunResult {ExitCode=-1,TimedOut=true,StdOut="",StdErr=""};
                            }
                            if(process.WaitForExit(50))break;
                        }
                        var drain=Stopwatch.StartNew();
                        while(!(stdoutTask.IsCompleted && stderrTask.IsCompleted) && drain.ElapsedMilliseconds<500) {
                            cancel.ThrowIfCancellationRequested();
                            cancel.WaitHandle.WaitOne(20);
                        }
                        cancel.ThrowIfCancellationRequested();
                        return new CommandRunResult {
                            ExitCode=process.ExitCode,
                            StdOut=stdoutTask.IsCompleted?stdoutTask.GetAwaiter().GetResult():"",
                            StdErr=stderrTask.IsCompleted?stderrTask.GetAwaiter().GetResult():"",
                            TimedOut=false
                        };
                    } finally {
                        if(!mutating) {
                            try {
                                if(!process.HasExited) {
                                    process.Kill();
                                    process.WaitForExit(1000);
                                }
                            } catch(InvalidOperationException ex) { Debug.WriteLine(ex.GetType().Name); }
                            catch(Win32Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                        }
                    }
                }
            }
        }

        static async Task<string> ReadLinesBounded(StreamReader reader,int maxChars,Action<string> onLine) {
            var sb=new StringBuilder();
            try {
                string line;
                while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null) {
                    if(onLine!=null) {
                        try {onLine(line);} catch(Exception ex) when(ex is not OutOfMemoryException) { Debug.WriteLine(ex.GetType().Name); }
                    }
                    if(sb.Length<maxChars) {
                        int take=Math.Min(line.Length,maxChars-sb.Length);
                        sb.Append(line,0,take);
                        if(sb.Length<maxChars)sb.AppendLine();
                    }
                }
                return sb.ToString();
            } catch(IOException) {return sb.ToString();}
            catch(ObjectDisposedException) {return sb.ToString();}
        }
    }
}
