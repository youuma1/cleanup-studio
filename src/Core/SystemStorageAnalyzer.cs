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

        internal static Dictionary<string,long> ReportReserves(CancellationToken token){
            var root=Path.GetPathRoot(Environment.SystemDirectory)??@"C:\";
            long Measured(string path,bool dir)=>Measure(path,"","",dir,token).bytes??-1L;
            long wer=0;
            string programData=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if(!string.IsNullOrEmpty(programData)){
                foreach(string rel in new[]{@"Microsoft\Windows\WER\ReportArchive",@"Microsoft\Windows\WER\ReportQueue"}){
                    long part=Measured(Path.Combine(programData,rel),true);
                    if(part>0)wer+=part;
                }
            }
            return new Dictionary<string,long>{
                {"hiberfil.sys",Measured(Path.Combine(root,"hiberfil.sys"),false)},
                {"pagefile.sys",Measured(Path.Combine(root,"pagefile.sys"),false)},
                {"swapfile.sys",Measured(Path.Combine(root,"swapfile.sys"),false)},
                {"Windows.old",Measured(Path.Combine(root,"Windows.old"),true)},
                {"WER",wer}
            };
        }

        static readonly TimeSpan DismAnalyzeTimeout=TimeSpan.FromSeconds(90);
        static readonly TimeSpan DismCleanupTimeout=TimeSpan.FromMinutes(15);
        static readonly TimeSpan VssTimeout=TimeSpan.FromSeconds(20);

        static readonly Regex SizePattern=new Regex(
            @"(?<num>\d+(?:[ \u00A0\u202F.,]\d+)*)\s*(?<unit>ТБ|ГБ|МБ|КБ|ТиБ|ГиБ|МиБ|КиБ|Б|TB|GB|MB|KB|TiB|GiB|MiB|KiB|To|Go|Mo|Ko|B|octets?|байт(?:а|ов)?|bytes?)\b",
            RegexOptions.IgnoreCase|RegexOptions.Compiled);
        static readonly Regex PercentPattern=new Regex(
            @"(?<pct>\d+(?:[.,]\d+)?)\s*%",
            RegexOptions.Compiled);
        static readonly Regex DriveParenPattern=new Regex(
            @"\((?<drive>[A-Za-z]:)\)",
            RegexOptions.Compiled);

        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern uint GetOEMCP();

        internal static bool CheckElevation() {
            using(var identity=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        internal static bool IsElevated() {
            try {return CheckElevation();}
            catch {return false;}
        }

        static string NormalizeHumanNumber(string raw) {
            string s=raw.Replace(" ","").Replace("\u00A0","").Replace("\u202F","");
            int lastComma=s.LastIndexOf(','), lastDot=s.LastIndexOf('.');
            if(lastComma>=0 && lastDot>=0) {
                char dec=lastComma>lastDot?',':'.';
                char thou=dec==','?'.':',';
                return s.Replace(thou.ToString(),"").Replace(dec,'.');
            }
            if(lastComma>=0) {
                int firstComma=s.IndexOf(',');
                if(firstComma!=lastComma)return s.Replace(",","");
                string before=s.Substring(0,lastComma), after=s.Substring(lastComma+1);
                if(after.Length==3 && before!="0")return before+after;
                return before+"."+after;
            }
            if(lastDot>=0) {
                int firstDot=s.IndexOf('.');
                if(firstDot!=lastDot)return s.Replace(".","");
            }
            return s;
        }

        internal static bool TryParseHumanSize(string text,out long bytes) {
            bytes=0;
            if(String.IsNullOrWhiteSpace(text))return false;
            string cleaned=text.Replace('\u00A0',' ').Replace('\u202F',' ').Trim();
            var match=SizePattern.Match(cleaned);
            if(!match.Success)return false;
            string numText=NormalizeHumanNumber(match.Groups["num"].Value);
            double value;
            if(!Double.TryParse(numText,NumberStyles.Float,CultureInfo.InvariantCulture,out value) || value<0)
                return false;
            string unit=match.Groups["unit"].Value.ToLowerInvariant();
            double factor=1.0;
            if(unit=="тб" || unit=="тиб" || unit=="tb" || unit=="tib" || unit=="to")factor=1024.0*1024.0*1024.0*1024.0;
            else if(unit=="гб" || unit=="гиб" || unit=="gb" || unit=="gib" || unit=="go")factor=1024.0*1024.0*1024.0;
            else if(unit=="мб" || unit=="миб" || unit=="mb" || unit=="mib" || unit=="mo")factor=1024.0*1024.0;
            else if(unit=="кб" || unit=="киб" || unit=="kb" || unit=="kib" || unit=="ko")factor=1024.0;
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
                lowAll.Contains("не найдены элементы") || lowAll.Contains("keine elemente") ||
                lowAll.Contains("aucun \u00e9l\u00e9ment") || lowAll.Contains("no se encontraron elementos") ||
                lowAll.Contains("nenhum item encontrado") || lowAll.Contains("nebyly nalezeny") ||
                lowAll.Contains("項目が見つかりません") || lowAll.Contains("未找到")) {
                result.Available=true;
                return result;
            }

            VssDriveShadowInfo current=null;
            int metricsInBlock=0;
            bool sawAny=false;
            string[] lines=output.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<lines.Length;i++) {
                string line=lines[i].Trim();
                int colon=line.IndexOf(':');
                if(colon<=0 || colon>=line.Length-1)continue;
                string key=line.Substring(0,colon).Trim();
                string val=line.Substring(colon+1).Trim();
                string keyLow=key.ToLowerInvariant();
                bool isVolumeLine=val.Contains(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase) || DriveParenPattern.IsMatch(val);

                if(keyLow=="for volume" || keyLow=="для тома" || (isVolumeLine && (current==null || metricsInBlock>0))) {
                    current=new VssDriveShadowInfo();
                    metricsInBlock=0;
                    var m=DriveParenPattern.Match(val);
                    current.Volume=m.Success?m.Groups["drive"].Value.ToUpperInvariant()+"\\":val;
                    result.Volumes.Add(current);
                    sawAny=true;
                    continue;
                }
                if(current==null || isVolumeLine)continue;

                if(keyLow.Contains("used shadow copy") || keyLow.Contains("использовано")) {
                    if(TryParseHumanSize(StripParenSuffix(val),out long bytes)) {
                        current.UsedBytes=bytes;
                        metricsInBlock=Math.Max(metricsInBlock,1);
                        sawAny=true;
                    }
                } else if(keyLow.Contains("allocated shadow copy") || keyLow.Contains("выделено")) {
                    if(TryParseHumanSize(StripParenSuffix(val),out long bytes)) {
                        current.AllocatedBytes=bytes;
                        metricsInBlock=Math.Max(metricsInBlock,2);
                        sawAny=true;
                    }
                } else if(keyLow.Contains("maximum shadow copy") || keyLow.Contains("максимальн")) {
                    string valLow=val.ToLowerInvariant();
                    if(valLow.Contains("unbounded") || valLow.Contains("не огранич") || valLow.Contains("без огранич") ||
                       valLow.Contains("unbegrenzt") || valLow.Contains("illimit") || valLow.Contains("sin l\u00edmite") ||
                       valLow.Contains("ilimitad") || valLow.Contains("bez omezen") || valLow.Contains("無制限") || valLow.Contains("无限制")) {
                        current.MaxUnbounded=true;
                        metricsInBlock=3;
                        sawAny=true;
                    } else if(TryParseHumanSize(StripParenSuffix(val),out long bytes)) {
                        current.MaxBytes=bytes;
                        metricsInBlock=3;
                        sawAny=true;
                    }
                } else if(metricsInBlock<3) {
                    string stripped=StripParenSuffix(val);
                    if(TryParseHumanSize(stripped,out long bytes)) {
                        if(metricsInBlock==0)current.UsedBytes=bytes;
                        else if(metricsInBlock==1)current.AllocatedBytes=bytes;
                        else current.MaxBytes=bytes;
                        metricsInBlock++;
                        sawAny=true;
                    } else if(metricsInBlock==2) {
                        string valLow=val.ToLowerInvariant();
                        if(valLow.Contains("unbounded") || valLow.Contains("unbegrenzt") || valLow.Contains("illimit") ||
                           valLow.Contains("sin l\u00edmite") || valLow.Contains("ilimitad") || valLow.Contains("bez omezen") ||
                           valLow.Contains("無制限") || valLow.Contains("无限制")) {
                            current.MaxUnbounded=true;
                            metricsInBlock=3;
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
                    var stdoutBuf=new StringBuilder();
                    var stderrBuf=new StringBuilder();
                    var stdoutTask=ReadLinesBounded(process.StandardOutput,256*1024,onOutputLine,stdoutBuf);
                    var stderrTask=ReadLinesBounded(process.StandardError,64*1024,null,stderrBuf);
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
                        string stdOutText, stdErrText;
                        lock(stdoutBuf)stdOutText=stdoutBuf.ToString();
                        lock(stderrBuf)stdErrText=stderrBuf.ToString();
                        return new CommandRunResult {
                            ExitCode=process.ExitCode,
                            StdOut=stdOutText,
                            StdErr=stdErrText,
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

        static async Task ReadLinesBounded(StreamReader reader,int maxChars,Action<string> onLine,StringBuilder sb) {
            try {
                string line;
                while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null) {
                    if(onLine!=null) {
                        try {onLine(line);} catch(Exception ex) when(ex is not OutOfMemoryException) { Debug.WriteLine(ex.GetType().Name); }
                    }
                    lock(sb) {
                        if(sb.Length<maxChars) {
                            int take=Math.Min(line.Length,maxChars-sb.Length);
                            sb.Append(line,0,take);
                            if(sb.Length<maxChars)sb.AppendLine();
                        }
                    }
                }
            } catch(IOException ex) { Debug.WriteLine(ex.GetType().Name); }
            catch(ObjectDisposedException ex) { Debug.WriteLine(ex.GetType().Name); }
        }
    }
}
