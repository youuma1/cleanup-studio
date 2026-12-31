using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    internal sealed class Package {
        public string Name, Id, Installed, Available, Source, Scope;
        public string Environment, RiskTag;
        internal string Manager="WinGet";
        internal string Key=>string.IsNullOrEmpty(Environment)?Manager+"|"+Source+"|"+Id:Manager+"|"+Source+"|"+Environment+"|"+Id;
        public bool Pinned, PinsUnknown;
    }
    internal sealed class PinnedPackage {
        public string Name, Id, Version, Source, PinType;
    }
    internal sealed class PinListResult {
        public readonly List<PinnedPackage> Pins = new List<PinnedPackage>();
        public bool Supported = true;
        public bool Incomplete;
        public string Status;
    }
    internal sealed class PackageDetails {
        public string Id, Publisher, Version, Homepage, License, ReleaseNotesUrl, ReleaseNotes, Description, RawText, Error;
        public bool Success;
    }
    public sealed class WinGetHistoryEntry {
        public string Manager {get;set;}
        public string Utc {get;set;}
        public string SessionId {get;set;}
        public string Id {get;set;}
        public string Name {get;set;}
        public string FromVersion {get;set;}
        public string ToVersion {get;set;}
        public string Source {get;set;}
        public bool Success {get;set;}
        public string Message {get;set;}
    }
    public sealed class WinGetHistoryFile {
        public int Version {get;set;}
        public WinGetHistoryEntry[] Entries {get;set;}
    }
    internal sealed record ClippedWinGetRow(string Name,string PrefixId,string Installed,string Available,string Source,string Scope);
    internal sealed class PackageScan {
        public readonly List<Package> Packages = new List<Package>();
        public readonly List<ClippedWinGetRow> Clipped = new List<ClippedWinGetRow>();
        public string Status;
        public bool Failed;
        public bool Partial;
        public long ElapsedMs;
        public int ExitCode;
        public bool TimedOut;
        public string SafeError;
    }
    internal enum PackageUpdateState { Completed, Updated, Current, RebootRequired, Failed, TimedOut, Cancelled }
    internal sealed class PackageUpdate {
        public Package Package;
        public string Status;
        public string ReasonCode;
        public string SafeDetail;
        public bool Retryable;
        public bool StopQueue;
        public PackageUpdateState State;
        public int? ErrorCode;
    }
    internal sealed class UpdateQueueGate : IDisposable {
        readonly ManualResetEventSlim resume = new(true);
        volatile bool paused;
        internal bool Paused => paused;
        internal void Pause() { paused = true; resume.Reset(); }
        internal void Resume() { paused = false; resume.Set(); }
        internal void Wait(CancellationToken token) {
            if(paused)resume.Wait(token);
            else token.ThrowIfCancellationRequested();
        }
        public void Dispose() => resume.Dispose();
    }
    internal sealed class WinGetOutput {
        internal int ExitCode;
        internal string Output, Error;
        internal bool Truncated, TimedOut;
    }
    internal static partial class WinGet {
        const uint OpenReparsePoint=0x00200000;
        const uint FsctlGetReparsePoint=0x000900A8;
        const uint ReparseTagAppExecLink=0x8000001B;
        static readonly SecurityIdentifier TrustedInstallerSid=
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle device,uint code,IntPtr input,uint inputSize,
            byte[] output,uint outputSize,out uint bytesReturned,IntPtr overlapped);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeFileHandle handle,int type,uint information,out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        public static string PathToExe {
            get {
                var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
                return ValidateExecutable(path) ? path : null;
            }
        }
        internal static bool ValidateExecutable(string aliasPath,string programFilesRoot=null) {
            if(String.IsNullOrWhiteSpace(aliasPath))return false;
            try {
                using(var handle=CreateFile(FileGuard.NativePath(aliasPath),0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                    if(handle.IsInvalid)return false;
                    var buffer=new byte[16384];
                    uint returned;
                    if(!DeviceIoControl(handle,FsctlGetReparsePoint,IntPtr.Zero,0,buffer,(uint)buffer.Length,out returned,IntPtr.Zero))
                        return false;
                    string packageFamily,targetPath;
                    if(!ParseAppExecLink(buffer,(int)returned,out packageFamily,out targetPath))return false;
                    if(!IsTrustedAppExecTarget(packageFamily,targetPath,programFilesRoot))return false;
                    return ValidateTargetSecurity(targetPath);
                }
            } catch(Exception error) {
                if(error is IOException || error is UnauthorizedAccessException || error is Win32Exception || error is ArgumentException)
                    return false;
                throw;
            }
        }
        internal static bool ParseAppExecLink(byte[] buffer,int length,out string packageFamily,out string targetPath) {
            packageFamily=null;targetPath=null;
            if(buffer==null || length<12 || buffer.Length<length)return false;
            uint tag=BitConverter.ToUInt32(buffer,0);
            if(tag!=ReparseTagAppExecLink)return false;
            ushort dataLength=BitConverter.ToUInt16(buffer,4);
            int end=Math.Min(length,8+dataLength);
            if(end<12)return false;
            uint version=BitConverter.ToUInt32(buffer,8);
            if(version==0)return false;
            int pos=12;
            string[] strings=new string[3];
            for(int i=0;i<3;i++) {
                int start=pos;
                while(pos+1<end && (buffer[pos]!=0 || buffer[pos+1]!=0))pos+=2;
                if(pos+1>=end)return false;
                strings[i]=Encoding.Unicode.GetString(buffer,start,pos-start);
                pos+=2;
            }
            if(String.IsNullOrWhiteSpace(strings[0]) || String.IsNullOrWhiteSpace(strings[2]))return false;
            packageFamily=strings[0];
            targetPath=strings[2];
            return true;
        }
        internal static bool IsTrustedAppExecTarget(string packageFamily,string targetPath,string programFilesRoot=null) {
            if(String.IsNullOrWhiteSpace(packageFamily) || String.IsNullOrWhiteSpace(targetPath))return false;
            if(!packageFamily.StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase))return false;
            string cleanTarget=FileGuard.StripExtendedPrefix(targetPath);
            if(!FileGuard.IsAbsoluteDrivePath(cleanTarget))return false;
            string fullTarget;
            try { fullTarget=Path.GetFullPath(cleanTarget); }
            catch(ArgumentException) { return false; }
            catch(NotSupportedException) { return false; }
            catch(PathTooLongException) { return false; }
            if(!String.Equals(fullTarget,cleanTarget,StringComparison.OrdinalIgnoreCase))return false;
            string root=Path.Combine(programFilesRoot??Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps").TrimEnd('\\')+"\\";
            if(!fullTarget.StartsWith(root,StringComparison.OrdinalIgnoreCase))return false;
            string relative=fullTarget.Substring(root.Length);
            if(!relative.StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase))return false;
            return String.Equals(Path.GetFileName(fullTarget),"winget.exe",StringComparison.OrdinalIgnoreCase);
        }
        static bool TrustedSystemSid(SecurityIdentifier sid) {
            return sid!=null && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                sid.Equals(TrustedInstallerSid));
        }
        internal static bool ValidateTargetAcl(FileSystemSecurity acl) {
            if(acl==null)return false;
            var owner=acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if(!TrustedSystemSid(owner))return false;
            const FileSystemRights modify=(FileSystemRights)0x52000000 | FileSystemRights.WriteData | FileSystemRights.AppendData |
                FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
                FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                var sid=rule.IdentityReference as SecurityIdentifier;
                if(rule.AccessControlType==AccessControlType.Allow && (rule.FileSystemRights & modify)!=0 && !TrustedSystemSid(sid))
                    return false;
            }
            return true;
        }
        static bool ValidateTargetSecurity(string targetPath) {
            FileAttributes attributes;
            try { attributes=File.GetAttributes(targetPath); }
            catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))!=0)return false;
            using(var handle=CreateFile(FileGuard.NativePath(targetPath),0x00020080u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if(handle.IsInvalid)return false;
                IntPtr owner,group,dacl,sacl,descriptor;
                uint error=GetSecurityInfo(handle,1,5,out owner,out group,out dacl,out sacl,out descriptor);
                if(error!=0)return false;
                try {
                    var bytes=new byte[GetSecurityDescriptorLength(descriptor)];
                    Marshal.Copy(descriptor,bytes,0,bytes.Length);
                    var acl=new FileSecurity();
                    acl.SetSecurityDescriptorBinaryForm(bytes);
                    return ValidateTargetAcl(acl);
                } finally { LocalFree(descriptor); }
            }
        }
        static readonly Regex Token = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z",RegexOptions.CultureInvariant);
        internal static readonly Regex Escape = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]");
        const int NoUpdate = unchecked((int)0x8A15002B); // -1978335189 APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE
        const int PinDoesNotExist = unchecked((int)0x8A150063); // -1978335133 APPINSTALLER_CLI_ERROR_PIN_DOES_NOT_EXIST
        internal const int RebootRequiredToFinish = unchecked((int)0x8A150109); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_TO_FINISH
        internal const int RebootRequiredForInstall = unchecked((int)0x8A15010A); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_FOR_INSTALL
        internal const int RebootInitiated = unchecked((int)0x8A15010B); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_INITIATED
        internal const int ErrorSuccessRebootRequired = 3010;
        internal static string[] UpdateArguments(Package row,bool includeUnknown=false) {
            if (row==null || !Identifier(row.Id) || !Identifier(row.Source)) throw new InvalidOperationException("Неверная запись WinGet.");
            return ["upgrade","--id",row.Id,"--exact","--source",row.Source,
                ..includeUnknown?new[]{"--include-unknown"}:Array.Empty<string>(),
                "--silent","--accept-package-agreements","--accept-source-agreements","--disable-interactivity"];
        }
        internal static bool IsValidPackageId(string text) {
            return Identifier(text);
        }
        static bool Clipped(string text) {
            return text.Contains("...",StringComparison.Ordinal) || text.Contains('…',StringComparison.Ordinal);
        }
        static bool Identifier(string text) {
            return text!=null && Token.IsMatch(text) && !Clipped(text);
        }
        static string Diagnostic(string text) {
            if(String.IsNullOrWhiteSpace(text))return "";
            var clean=Escape.Replace(text.Trim(),"");
            return " WinGet: "+(clean.Length>360?string.Concat(clean.AsSpan(0,360),"…"):clean);
        }
        public static Task<PackageScan> Check(CancellationToken token) {
            return Check(token,false);
        }
        public static Task<PackageScan> Check(CancellationToken token,bool includeUnknown) {
            return CheckWithRunner(token,includeUnknown,(args,ct)=>Execute(args,ct,true),ReadExportedPackageIds);
        }
        internal static Task<PackageScan> CheckWithRunner(
            CancellationToken token,
            bool includeUnknown,
            Func<string[],CancellationToken,WinGetOutput> run,
            Func<CancellationToken,string[]> fullIdProvider=null) {
            return Task.Run(() => {
                var sw=Stopwatch.StartNew();
                string[] MakeArgs(string source)=>includeUnknown
                    ?["upgrade","--source",source,"--include-unknown","--accept-source-agreements","--disable-interactivity"]
                    :["upgrade","--source",source,"--accept-source-agreements","--disable-interactivity"];
                // Query winget and msstore independently so an msstore failure/timeout never hides winget packages.
                WinGetOutput Query(string source){
                    try{return run(MakeArgs(source),token);}
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){
                        return new WinGetOutput{Output="",Error=e.GetType().Name,ExitCode=-1};
                    }
                }
                var tWinget=Task.Run(()=>Query("winget"),token);
                var tStore=Task.Run(()=>Query("msstore"),token);
                Task.WaitAll([tWinget,tStore],token);
                var wgOut=tWinget.Result;
                var msOut=tStore.Result;
                var wgScan=Parse(wgOut.Output,wgOut.ExitCode,wgOut.Truncated,"winget");
                var msScan=Parse(msOut.Output,msOut.ExitCode,msOut.Truncated,"msstore");
                if(wgOut.TimedOut){wgScan.Failed=true;wgScan.TimedOut=true;}
                if(msOut.TimedOut){msScan.Failed=true;msScan.TimedOut=true;}

                var merged=new PackageScan{ElapsedMs=sw.ElapsedMilliseconds,ExitCode=wgOut.ExitCode,TimedOut=wgOut.TimedOut&&msOut.TimedOut};
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Merge(PackageScan part){
                    foreach(var p in part.Packages)if(seen.Add(p.Id+"|"+p.Source))merged.Packages.Add(p);
                    merged.Clipped.AddRange(part.Clipped);
                }
                if(!wgScan.Failed)Merge(wgScan);
                if(!msScan.Failed)Merge(msScan);

                // Recover any clipped IDs (e.g. TashfeenAhmed.FreeLLMA…) from winget export JSON.
                if(merged.Clipped.Count>0 && fullIdProvider!=null) {
                    try { RecoverClippedIds(merged,fullIdProvider(token)); }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or System.Text.Json.JsonException) {
                        Debug.WriteLine("RecoverClippedIds: "+ex.GetType().Name);
                    }
                }

                merged.Failed=wgScan.Failed && msScan.Failed;
                merged.Partial=(!merged.Failed && (wgScan.Failed || msScan.Failed || wgScan.Partial || msScan.Partial || merged.Clipped.Count>0));
                if(merged.Failed) {
                    merged.Status=merged.TimedOut?"WinGet не ответил за две минуты.":wgScan.Status+Diagnostic(wgOut.Error);
                } else {
                    merged.Status=(merged.Packages.Count==0?"Список обновлений недоступен или пуст. Проверьте App Installer.":"Доступно обновлений: "+merged.Packages.Count+".")+
                        (merged.Partial?" Часть списка не прочитана.":"");
                }
                string errText=!string.IsNullOrWhiteSpace(wgOut.Error)?wgOut.Error:msOut.Error;
                if(!string.IsNullOrWhiteSpace(errText))merged.SafeError=SupportDiagnostics.MaskPaths(Escape.Replace(errText.Trim(),""));
                sw.Stop();
                merged.ElapsedMs=sw.ElapsedMilliseconds;
                return merged;
            },token);
        }

        static string[] ReadExportedPackageIds(CancellationToken token) {
            string tmp=Path.Combine(Path.GetTempPath(),"cs-wg-ids-"+Guid.NewGuid().ToString("N")+".json");
            try {
                var res=Execute(["export","-o",tmp,"--accept-source-agreements","--disable-interactivity"],token,true);
                if(res.TimedOut||res.ExitCode!=0||!File.Exists(tmp))return [];
                using var opened=FileGuard.OpenRegularRead(tmp);
                if(opened.Stream.Length is <=0 or >2*1024*1024)return [];
                using var doc=System.Text.Json.JsonDocument.Parse(opened.Stream);
                if(!doc.RootElement.TryGetProperty("Sources",out var sources)||sources.ValueKind!=System.Text.Json.JsonValueKind.Array)return [];
                var ids=new List<string>();
                foreach(var s in sources.EnumerateArray()) {
                    if(!s.TryGetProperty("Packages",out var pkgs)||pkgs.ValueKind!=System.Text.Json.JsonValueKind.Array)continue;
                    foreach(var p in pkgs.EnumerateArray()) {
                        if(p.TryGetProperty("PackageIdentifier",out var idEl)&&idEl.ValueKind==System.Text.Json.JsonValueKind.String) {
                            string id=idEl.GetString()?.Trim();
                            if(Identifier(id))ids.Add(id);
                        }
                    }
                }
                return ids.ToArray();
            } finally {
                try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
        }

        internal static bool IsIndexStale(string localAppData,int maxHours=18) {
            try {
                string meta=Path.Combine(AppSettings.AppDataDirectory(localAppData),"winget-index-meta.txt");
                if(!File.Exists(meta))return true;
                string txt=File.ReadAllText(meta).Trim();
                return !DateTime.TryParse(txt,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var last) ||
                    (DateTime.UtcNow-last).TotalHours>=maxHours;
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return true; }
        }

        internal static Task<(bool Ok,long ElapsedMs,string Detail)> RefreshIndexesAsync(CancellationToken token,string localAppData=null) {
            return Task.Run(()=>{
                var sw=Stopwatch.StartNew();
                var path=PathToExe;
                if(path==null)return (false,0L,"missing");
                var res=Capture(StartInfo(path,["source","update","--disable-interactivity"]),TimeSpan.FromSeconds(45),token);
                sw.Stop();
                bool ok=!res.TimedOut&&res.ExitCode==0;
                if(ok&&!string.IsNullOrEmpty(localAppData)) {
                    try {
                        string dir=AppSettings.AppDataDirectory(localAppData);
                        Directory.CreateDirectory(dir);
                        File.WriteAllText(Path.Combine(dir,"winget-index-meta.txt"),DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture));
                    } catch(Exception ex) { Debug.WriteLine("RefreshIndexesAsync: "+ex.GetType().Name); }
                }
                string detail=res.TimedOut?"timedOut":ok?"ok":SupportDiagnostics.MaskPaths(Escape.Replace((res.Error??res.Output??"").Trim(),""));
                return (ok,sw.ElapsedMilliseconds,detail);
            },token);
        }
        public static Task<List<PackageUpdate>> Update(IEnumerable<Package> chosen,CancellationToken token,IProgress<(int step,int total,string name)> progress,
            Action<int,int> onProgress=null,bool includeUnknown=false,Action<CancellationToken> wait=null,Action<UpdateLiveProgress> onLive=null) {
            return Task.Run(()=>RunQueue(chosen,token,progress,(args,cancel)=>Execute(args,cancel,false,onLive),onProgress,includeUnknown,wait,onLive));
        }
        internal static List<PackageUpdate> RunQueue(IEnumerable<Package> chosen,CancellationToken token,IProgress<(int step,int total,string name)> progress,
            Func<string[],CancellationToken,WinGetOutput> run,Action<int,int> onProgress=null,bool includeUnknown=false,Action<CancellationToken> wait=null,Action<UpdateLiveProgress> onLive=null) {
            var results=new List<PackageUpdate>();
            var queue=chosen.ToList();
            if(onProgress!=null && queue.Count>0)onProgress(0,queue.Count);
            for(int index=0;index<queue.Count;index++) {
                if(token.IsCancellationRequested)break;
                try { wait?.Invoke(token); }
                catch(OperationCanceledException) { break; }
                if(token.IsCancellationRequested)break;
                var package=queue[index];
                progress?.Report((index+1,queue.Count,package.Name));
                onLive?.Invoke(new UpdateLiveProgress("checking",null,""));
                var update=new PackageUpdate{Package=package};
                try {
                    var result=package.Manager=="WinGet"
                        ?run(UpdateArguments(package,includeUnknown),token)
                        :UpdateSources.Apply(package,token,onLive==null?null:line=>{
                            var parsed=ParseLiveProgressLine(line);
                            if(parsed!=null)onLive(parsed);
                        });
                    update.ErrorCode=result.ExitCode;
                    if(result.TimedOut) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.TimedOut;
                        update.Status="Превышено 15 минут. Операция может продолжаться в фоне — проверьте установленную версию позже.";
                    } else if(result.ExitCode==0) {
                        bool manual=package.Manager!="WinGet"&&string.IsNullOrEmpty(package.Available);
                        update.State=manual?PackageUpdateState.Completed:PackageUpdateState.Updated;
                        update.Status=manual?"Выполнено":"Обновлено";
                    } else if(result.ExitCode is ErrorSuccessRebootRequired or 1641) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Обновление установлено; для завершения требуется перезагрузка Windows.";
                    } else if(package.Manager!="WinGet"){
                        update.State=PackageUpdateState.Failed;
                        update.Status=string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error;
                    } else if(result.ExitCode==NoUpdate) {
                        update.State=PackageUpdateState.Current;
                        update.Status="Уже актуальна";
                    } else if(result.ExitCode==RebootRequiredToFinish) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Обновление установлено; для завершения требуется перезагрузка Windows.";
                    } else if(result.ExitCode==RebootRequiredForInstall) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Ожидающая перезагрузка Windows блокирует установку. Перезагрузите ПК и повторите.";
                    } else if(result.ExitCode==RebootInitiated) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Установщик инициировал перезагрузку Windows. Очередь остановлена.";
                    } else {
                        update.State=PackageUpdateState.Failed;
                        update.Status="Сбой 0x"+result.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+Diagnostic(string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error);
                    }
                    string errorSource=string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error;
                    var diag=UpdateAdvisor.ClassifyError(package,update.State,update.ErrorCode,errorSource,update.Status);
                    update.ReasonCode=diag.ReasonCode;
                    update.SafeDetail=diag.SafeDetail;
                    update.Retryable=diag.Retryable;
                } catch(Exception error) {
                    if(!(error is InvalidOperationException || error is IOException || error is System.ComponentModel.Win32Exception ||
                        error is OperationCanceledException || error is TimeoutException || error is UnauthorizedAccessException))throw;
                    update.ErrorCode=error is System.ComponentModel.Win32Exception native?native.NativeErrorCode:error.HResult;
                    bool continueQueue=error is InvalidOperationException&&error.Message is "versionUnchanged" or "staleItem" or "Invalid package metadata";
                    if(!continueQueue)update.StopQueue=true;
                    update.State=error is OperationCanceledException?PackageUpdateState.Cancelled:PackageUpdateState.Failed;
                    update.Status=error is OperationCanceledException?"Ожидание отменено. Установка может продолжаться в фоне — проверьте установленную версию позже.":
                        "Сбой выполнения: "+error.Message;
                    var diag=UpdateAdvisor.ClassifyError(package,update.State,update.ErrorCode,error.Message,update.Status);
                    update.ReasonCode=diag.ReasonCode;
                    update.SafeDetail=diag.SafeDetail;
                    update.Retryable=diag.Retryable;
                }
                results.Add(update);
                if(onProgress!=null)onProgress(index+1,queue.Count);
                if(update.StopQueue)break;
            }
            return results;
        }

        internal static Task<PinListResult> ListPinnedAsync(CancellationToken token) {
            return Task.Run(()=>{
                var output=Execute(["pin","list","--disable-interactivity"],token,true);
                if(output.TimedOut||output.Truncated)return new PinListResult {Incomplete=true,Status="WinGet не ответил при чтении списка закреплений."};
                return ParsePinList(output.Output,output.ExitCode,output.Error);
            },token);
        }

        internal static Task<string> PinPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["pin","add","--id",id,"--exact","--blocking","--disable-interactivity"],token,true);
                if(output.TimedOut)return "Превышено время ожидания WinGet при закреплении пакета.";
                if(output.ExitCode==0)return null;
                if(IsPinUnsupportedOutput(output.Output,output.Error))
                    return "Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                return "Не удалось закрепить пакет (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
            },token);
        }

        internal static Task<string> UnpinPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["pin","remove","--id",id,"--exact","--disable-interactivity"],token,true);
                if(output.TimedOut)return "Превышено время ожидания WinGet при снятии закрепления.";
                if(output.ExitCode==0 || output.ExitCode==PinDoesNotExist)return null;
                if(IsPinUnsupportedOutput(output.Output,output.Error))
                    return "Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                return "Не удалось снять закрепление (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
            },token);
        }

        internal static Task<PackageDetails> ShowPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["show","--id",id,"--exact","--disable-interactivity","--accept-source-agreements"],token,true);
                if(output.TimedOut)return new PackageDetails {Id=id,Error="WinGet не ответил за две минуты."};
                return ParseShowOutput(id,output.Output,output.ExitCode,output.Error);
            },token);
        }

        internal static Task<(bool Success,string Status,string Reason,bool Retryable,string Detail)> InstallPackageAsync(
            string id,CancellationToken token,Action<UpdateLiveProgress> onLive=null) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["install","--id",id,"--exact","--source","winget","--accept-package-agreements","--accept-source-agreements","--disable-interactivity"],token,false,onLive);
                if(output.TimedOut)return (false,"TimedOut","timedOut",true,(string)null);
                if(output.ExitCode==0)return (true,"Completed","ok",false,(string)null);
                if(output.ExitCode is RebootRequiredToFinish or ErrorSuccessRebootRequired)
                    return (true,"RebootRequired","rebootRequired",false,(string)null);
                string combined=(output.Error??"")+"\n"+(output.Output??"");
                string reason=ClassifyFailure(output.ExitCode,combined,out bool retryable);
                string detail=string.IsNullOrWhiteSpace(output.Error)?null:SanitizeDetail(output.Error);
                return (false,"Failed",reason,retryable,detail);
            },token);
        }

        static string ClassifyFailure(int code,string text,out bool retryable) {
            string low=(text??"").ToLowerInvariant();
            if(code==unchecked((int)0x8A150044)||low.Contains("hash")) { retryable=false; return "hashMismatch"; }
            if(low.Contains("network")||low.Contains("internet")||low.Contains("0x80072")) { retryable=true; return "network"; }
            if(low.Contains("running")||low.Contains("in use")) { retryable=true; return "appRunning"; }
            if(low.Contains("admin")||low.Contains("elevation")||code==1223) { retryable=false; return "adminRequired"; }
            retryable=true;
            return "failed";
        }

        static string SanitizeDetail(string raw) {
            string clean=SupportDiagnostics.DisplayLine(raw).Trim();
            clean=Regex.Replace(clean,@"[A-Za-z]:\\[^\r\n\s""]+","[path]");
            return clean.Length>200?clean[..200]+"…":clean;
        }

        internal static Task<string> ExportPackagesAsync(string outputPath,CancellationToken token,bool includeVersions=false) {
            if(String.IsNullOrWhiteSpace(outputPath) || !FileGuard.IsAbsoluteDrivePath(outputPath))
                throw new ArgumentException("Ожидался локальный путь к JSON-файлу экспорта.");
            string fullPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(outputPath));
            if(!String.Equals(Path.GetExtension(fullPath),".json",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Ожидался файл с расширением .json.");
            if(fullPath.Contains('"',StringComparison.Ordinal) || fullPath.Contains('\r',StringComparison.Ordinal) || fullPath.Contains('\n',StringComparison.Ordinal))
                throw new ArgumentException("Недопустимые символы в пути экспорта.");
            return Task.Run(()=>{
                string parent=Path.GetDirectoryName(fullPath);
                if(String.IsNullOrEmpty(parent))throw new IOException("Некорректная папка для экспорта.");
                using(FileGuard.HoldDirectory(parent,reportPathErrors:true)) {
                    if(FileGuard.PathExists(fullPath))
                        throw new IOException("Файл назначения уже существует.");
                }
                string staging=Path.Combine(Path.GetTempPath(),"cs-winget-"+Guid.NewGuid().ToString("N")+".json");
                try {
                    string[] arguments=includeVersions
                        ?["export","-o",staging,"--accept-source-agreements","--disable-interactivity","--include-versions"]
                        :["export","-o",staging,"--accept-source-agreements","--disable-interactivity"];
                    var output=Execute(arguments,token,true);
                    if(output.TimedOut)return "Превышено время ожидания при экспорте списка ПО.";
                    if(output.ExitCode!=0)return "Не удалось экспортировать список ПО (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
                    using(var input=FileGuard.OpenRegularRead(staging))
                        FileGuard.WriteNewExport(fullPath,".json",stream=>input.Stream.CopyTo(stream));
                    return null;
                } finally {
                    if(FileGuard.PathExists(staging))try {FileGuard.RemoveFileSafe(staging);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception) { Debug.WriteLine(ex.GetType().Name); }
                }
            },token);
        }

        const int HistoryLimitBytes=524288;
        const int DefaultMaxHistoryEntries=200;
        internal static string HistoryFilePath(string localAppData=null) {
            return Path.Combine(AppSettings.AppDataDirectory(localAppData),"logs","winget-history.json");
        }

        internal static WinGetHistoryEntry[] ReadHistory(string localAppData=null) {
            string path=HistoryFilePath(localAppData);
            string dir=Path.GetDirectoryName(path);
            if(String.IsNullOrEmpty(dir) || !Directory.Exists(dir))return [];
            try {
                using(FileGuard.LockSettings(dir)) {
                    if(!Directory.Exists(dir))return [];
                    FileGuard.ValidateSettingsDirectory(dir);
                    using(var existing=AppSettings.OpenExisting(path,false)) {
                        if(existing==null)return [];
                        FileGuard.ValidateSettingsFile(existing);
                        if(existing.Stream.Length<=0 || existing.Stream.Length>HistoryLimitBytes)return [];
                        string text;
                        using(var reader=new StreamReader(existing.Stream,Utf8NoBom,false)) {
                            text=reader.ReadToEnd().TrimStart('\uFEFF');
                        }
                        if(String.IsNullOrWhiteSpace(text))return [];
                        var serializer=new LegacyJson {MaxJsonLength=HistoryLimitBytes};
                        var file=serializer.Deserialize<WinGetHistoryFile>(text);
                        if(file==null || file.Version!=1 || file.Entries==null)return [];
                        return file.Entries.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)).ToArray();
                    }
                }
            } catch(Exception error) {
                var root=error.GetBaseException();
                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
                    error is ArgumentException || error is InvalidOperationException ||
                    root is FormatException || root is OverflowException))throw;
                Trace.TraceWarning("WinGet history read fallback: {0}",error.Message);
                return [];
            }
        }

        internal static void AppendHistory(IEnumerable<WinGetHistoryEntry> added,string localAppData=null,int maxEntries=DefaultMaxHistoryEntries) {
            if(added==null)return;
            var batch=added.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)).ToList();
            if(batch.Count==0)return;
            int limit=Math.Max(1,maxEntries);
            string path=HistoryFilePath(localAppData);
            string logsDir=Path.GetDirectoryName(path);
            string appDir=Path.GetDirectoryName(logsDir);
            string localRoot=Path.GetDirectoryName(appDir);

            using(FileGuard.LockSettings(logsDir)) {
                if(!String.IsNullOrEmpty(localRoot) && Directory.Exists(localRoot)) {
                    using(FileGuard.HoldDirectory(localRoot,reportPathErrors:true)) {
                        FileGuard.CreateSettingsDirectory(appDir);
                        FileGuard.ValidateSettingsDirectory(appDir);
                        using(FileGuard.HoldDirectory(appDir,reportPathErrors:true)) {
                            FileGuard.CreateSettingsDirectory(logsDir);
                            FileGuard.ValidateSettingsDirectory(logsDir);
                        }
                    }
                } else {
                    FileGuard.CreateSettingsDirectory(logsDir);
                    FileGuard.ValidateSettingsDirectory(logsDir);
                }

                var current=new List<WinGetHistoryEntry>();
                FileGuard.VerifiedRead existing=null;
                try {
                    existing=AppSettings.OpenExisting(path,true);
                    if(existing!=null) {
                        FileGuard.ValidateSettingsFile(existing);
                        if(existing.Stream.Length>0 && existing.Stream.Length<=HistoryLimitBytes) {
                            try {
                                using(var reader=new StreamReader(existing.Stream,Utf8NoBom,false,4096,true)) {
                                    string text=reader.ReadToEnd().TrimStart('\uFEFF');
                                    if(!String.IsNullOrWhiteSpace(text)) {
                                        var serializer=new LegacyJson {MaxJsonLength=HistoryLimitBytes};
                                        var parsed=serializer.Deserialize<WinGetHistoryFile>(text);
                                        if(parsed!=null && parsed.Version==1 && parsed.Entries!=null) {
                                            current.AddRange(parsed.Entries.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)));
                                        }
                                    }
                                }
                            } catch(Exception error) {
                                var root=error.GetBaseException();
                                if(!(error is ArgumentException || error is InvalidOperationException ||
                                    root is FormatException || root is OverflowException))throw;
                                Trace.TraceWarning("Corrupt winget-history.json overwritten: {0}",error.Message);
                            }
                        }
                    }

                    current.AddRange(batch);
                    if(current.Count>limit) {
                        current=current.Skip(current.Count-limit).ToList();
                    }
                    var payload=new WinGetHistoryFile {Version=1,Entries=current.ToArray()};
                    string json=LegacyJson.Serialize(payload);
                    using(FileGuard.HoldDirectory(logsDir,reportPathErrors:true)) {
                        string temp=Path.Combine(logsDir,"winget-history."+Guid.NewGuid().ToString("N")+".tmp");
                        try {
                            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            using(var writer=new StreamWriter(stream,Utf8NoBom,4096,true)) {
                                writer.Write(json);
                                writer.Flush();
                                stream.Flush(true);
                            }
                            FileGuard.PublishSettingsFile(temp,path,existing);
                        } finally {
                            if(File.Exists(temp)) {
                                try {FileGuard.RemoveFileSafe(temp);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception) { Debug.WriteLine(ex.GetType().Name); }
                            }
                        }
                    }
                } finally {
                    if(existing!=null)existing.Dispose();
                }
            }
        }
        static WinGetOutput Execute(string[] arguments,CancellationToken token,bool preview,Action<UpdateLiveProgress> onLive=null) {
            var path=PathToExe;
            if(path==null)throw new InvalidOperationException("WinGet недоступен. Откройте App Installer или включите псевдоним winget.exe.");
            Action<string> onLine=onLive==null?null:line=>{
                var parsed=ParseLiveProgressLine(line);
                if(parsed!=null)onLive(parsed);
            };
            return Capture(StartInfo(path,arguments),preview?TimeSpan.FromMinutes(2):TimeSpan.FromMinutes(15),token,mutating:!preview,onLine:onLine);
        }
        internal static ProcessStartInfo StartInfo(string path,string[] arguments) {
            var info=new ProcessStartInfo(path){UseShellExecute=false};
            foreach(string argument in arguments)info.ArgumentList.Add(argument);
            return info;
        }

    }
}
