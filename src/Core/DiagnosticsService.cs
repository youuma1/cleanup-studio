using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using System.Xml;
using Microsoft.Win32;

namespace CleanupStudio {
    internal static class Readiness {
        internal sealed record Item(string key,string label,string status,int? count=null);
        internal static string Uri(string key)=>key switch {
            "mode"=>"ms-settings:gaming-gamemode",
            "gpu"=>"ms-settings:display-advancedgraphics",
            "power"=>"ms-settings:powersleep",
            "security"=>"windowsdefender://coreisolation",
            "startup"=>"ms-settings:startupapps",
            _=>null
        };
        static string Flag(bool value)=>value?"Enabled":"Disabled";
        internal static string Setting(object value,bool gpu)=>value switch {
            0 when !gpu=>"Disabled",1=>Flag(!gpu),2 when gpu=>"Enabled",_=>"Unknown"
        };
        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr root,out IntPtr scheme);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr pointer);
        static string Power(){
            if(PowerGetActiveScheme(IntPtr.Zero,out var ptr)!=0||ptr==IntPtr.Zero)return "Unknown";
            try{
                return Marshal.PtrToStructure<Guid>(ptr).ToString() switch {
                    "381b4222-f694-41f0-9685-ff5bb260df2e"=>"Balanced",
                    "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"=>"High performance",
                    "a1841308-3541-4fab-bc81-f71556f20b4a"=>"Power saver",
                    _=>"Custom plan"
                };
            }finally{LocalFree(ptr);}
        }
        internal static (string vbs,string integrity) Security(object state,object running)=>(
            state switch {0u=>"Disabled",1u=>"Configured but inactive",2u=>"Enabled",_=>"Unknown"},
            running switch {uint[] ids=>Flag(ids.Contains(2u)),ushort[] ids=>Flag(ids.Contains((ushort)2)),_=>"Unknown"});
        internal static Item[] Check(){
            static string Probe(Func<string> read){try{return read();}catch{return "Unknown";}}
            var mode=Probe(()=>Setting(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar","AutoGameModeEnabled",null),false));
            var gpu=Probe(()=>Setting(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers","HwSchMode",null),true));
            string vbs="Unknown",integrity="Unknown";
            try{
                using var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard",
                    "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard");
                search.Options.Timeout=TimeSpan.FromSeconds(4);
                using var results=search.Get();
                foreach(ManagementObject row in results)using(row){
                    (vbs,integrity)=Security(row["VirtualizationBasedSecurityStatus"],row["SecurityServicesRunning"]);
                    break;
                }
            }catch(Exception e) when(e is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException){}
            int? count=null;
            try{count=new StartupManager().LoadAll().Count(x=>x.Enabled);}catch{}
            return [new("mode","Game Mode",mode),new("gpu","HAGS",gpu),new("power","Power plan",Probe(Power)),
                new("security","VBS",vbs),new("security","Memory integrity",integrity),new("startup","Startup","Unknown",count)];
        }
    }

    // Result of one independent diagnostic source: either a value or a readable error.
    internal sealed class Probe<T> {
        internal T Value;
        internal string Error;
        internal TimeSpan Elapsed;
        internal bool Ok {get{return Error==null;}}
    }
    internal sealed class DiskSpace {
        internal string Volume;
        internal long Free, Total;
        internal bool Low {get{return Free<Math.Min(15L*1024*1024*1024,Total/10);}}
    }
    internal sealed class RebootStatus {
        internal bool Required;
        internal readonly List<string> Reasons=new List<string>();
        internal readonly List<string> Unreadable=new List<string>();
    }
    internal sealed class UpdateRecord {
        internal DateTime Date;
        internal string Title;
        internal int Operation, Result;
    }
    internal sealed class SpaceSample {
        internal DateTime Date;
        internal long Free;
    }
    internal sealed class SpaceHistory {
        internal readonly List<SpaceSample> Samples=new List<SpaceSample>();
        internal int Rejected;
    }
    internal sealed class HealthRun {
        internal Task<Probe<DiskSpace>> Disk;
        internal Task<Probe<int?>> PendingUpdates;
        internal Task<Probe<UpdateRecord>> LastUpdate;
        internal Task<Probe<RebootStatus>> Reboot;
        internal Task<Probe<Engine.DefenderStatus>> Defender;
        internal Stopwatch Clock;
    }
    internal sealed class HealthSnapshot {
        internal Probe<DiskSpace> Disk;
        internal Probe<int?> PendingUpdates;
        internal Probe<UpdateRecord> LastUpdate;
        internal Probe<RebootStatus> Reboot;
        internal Probe<Engine.DefenderStatus> Defender;
        internal Probe<string> SpaceTrend;
        internal SpaceHistory SpaceHistory;
        internal string Report;
        internal TimeSpan Elapsed;
        internal Engine.HealthStatus ToStatus() {
            var status=new Engine.HealthStatus{State=DiagnosticState.Success,Report=Report,ElapsedMs=(long)Elapsed.TotalMilliseconds};
            if(LastUpdate.Ok && LastUpdate.Value!=null)status.LastUpdate=DiagnosticsService.UpdateText(LastUpdate.Value);
            if(Reboot.Ok)status.RebootRequired=Reboot.Value.Required;
            if(Defender.Ok && Defender.Value!=null) {
                status.RealTimeProtection=Defender.Value.RealTimeProtection;
                status.Definitions=Defender.Value.Definitions;
                status.LastScan=Defender.Value.LastScan;
            }
            return status;
        }
    }

    // Native replacement of the Windows PowerShell diagnostics in Engine.ps1.
    // Every source is isolated: one failing or slow source never hides the others.
    internal sealed class DiagnosticsService {
        const int TreeLimit=30000;
        const long LargeFile=100L*1024*1024;
        const int HistoryFileLimit=128*1024;
        static readonly Encoding StrictUtf8=new UTF8Encoding(false,true);
        readonly string local;
        internal Func<CancellationToken,DiskSpace> DiskSource;
        internal Func<CancellationToken,int?> PendingUpdatesSource;
        internal Func<CancellationToken,IList<UpdateRecord>> UpdateHistorySource;
        internal Func<CancellationToken,RebootStatus> RebootSource;
        internal Func<CancellationToken,Engine.DefenderStatus> DefenderSource;
        internal TimeSpan SourceTimeout=TimeSpan.FromSeconds(20);

        internal DiagnosticsService(string profile) {
            local=profile;
            DiskSource=token=>SystemDisk();
            PendingUpdatesSource=token=>PendingWindowsUpdates(TimeSpan.FromSeconds(10),token);
            UpdateHistorySource=token=>WindowsUpdateHistory(40,TimeSpan.FromSeconds(15),token);
            RebootSource=token=>ReadRebootStatus();
            DefenderSource=ReadDefender;
        }

        // ---------- Health ("Состояние ПК") ----------
        internal HealthRun StartHealth(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var history=Guard(UpdateHistorySource,token);
            return new HealthRun {
                Clock=Stopwatch.StartNew(),
                Disk=Guard(DiskSource,token),
                PendingUpdates=Guard(PendingUpdatesSource,token),
                LastUpdate=history.ContinueWith(task=>{
                    var source=task.Result;
                    var probe=new Probe<UpdateRecord>{Error=source.Error,Elapsed=source.Elapsed};
                    if(source.Ok && source.Value!=null)
                        probe.Value=source.Value.FirstOrDefault(record=>record.Operation==1 && record.Result==2);
                    return probe;
                },token,TaskContinuationOptions.OnlyOnRanToCompletion,TaskScheduler.Default),
                Reboot=Guard(RebootSource,token),
                Defender=Guard(DefenderSource,token)
            };
        }
        internal async Task<HealthSnapshot> FinishHealth(HealthRun run,bool readOnly,CancellationToken token) {
            var snapshot=new HealthSnapshot {
                Disk=await run.Disk.ConfigureAwait(false),
                PendingUpdates=await run.PendingUpdates.ConfigureAwait(false),
                LastUpdate=await run.LastUpdate.ConfigureAwait(false),
                Reboot=await run.Reboot.ConfigureAwait(false),
                Defender=await run.Defender.ConfigureAwait(false)
            };
            token.ThrowIfCancellationRequested();
            var disk=snapshot.Disk;
            SpaceHistory capturedHistory=null;
            snapshot.SpaceTrend=await Guard(t=>SpaceTrend(disk,readOnly,out capturedHistory),token).ConfigureAwait(false);
            snapshot.SpaceHistory=capturedHistory;
            snapshot.Elapsed=run.Clock.Elapsed;
            snapshot.Report=HealthReport(snapshot,readOnly);
            return snapshot;
        }
        internal Task<HealthSnapshot> CollectHealth(CancellationToken token,bool readOnly) {
            return FinishHealth(StartHealth(token),readOnly,token);
        }
        Task<Probe<T>> Guard<T>(Func<CancellationToken,T> source,CancellationToken token) {
            return GuardAsync(source,token,SourceTimeout);
        }
        static async Task<Probe<T>> GuardAsync<T>(Func<CancellationToken,T> source,CancellationToken token,TimeSpan timeout) {
            token.ThrowIfCancellationRequested();
            var clock=Stopwatch.StartNew();
            var work=Task.Run(()=>source(token),token);
            using(var stop=CancellationTokenSource.CreateLinkedTokenSource(token)) {
                var finished=await Task.WhenAny(work,Task.Delay(timeout,stop.Token)).ConfigureAwait(false);
                stop.Cancel();
                token.ThrowIfCancellationRequested();
                if(finished!=work) {
                    ObserveLater(work);
                    return new Probe<T>{Error="Истекло время ожидания источника.",Elapsed=clock.Elapsed};
                }
            }
            var probe=new Probe<T>();
            try {probe.Value=work.GetAwaiter().GetResult();}
            catch(OperationCanceledException) {
                token.ThrowIfCancellationRequested();
                probe.Error="Проверка прервана источником.";
            } catch(Exception error) {
                if(IsFatal(error))throw;
                probe.Error=Describe(error);
            }
            probe.Elapsed=clock.Elapsed;
            return probe;
        }
        static void ObserveLater(Task task) {
            task.ContinueWith(t=>{if(t.Exception!=null)Trace.TraceInformation(t.Exception.GetBaseException().Message);},
                TaskContinuationOptions.OnlyOnFaulted);
        }
        internal static bool IsFatal(Exception error) {
            return error is OutOfMemoryException || error is StackOverflowException || error is AccessViolationException ||
                error is ThreadAbortException;
        }
        internal static string Describe(Exception error) {
            while((error is TargetInvocationException || error is AggregateException) && error.InnerException!=null)error=error.InnerException;
            var com=error as COMException;
            if(com!=null)return "0x"+com.ErrorCode.ToString("X8")+" · "+com.Message.Trim();
            return error.Message.Trim();
        }
        static DiskSpace SystemDisk() {
            var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            return new DiskSpace{Volume=drive.Name,Free=drive.AvailableFreeSpace,Total=drive.TotalSize};
        }
        internal SpaceHistory ReadCurrentSystemSpaceHistory(out string volume,out long totalBytes) {
            volume="C:\\";
            totalBytes=0;
            try {
                var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                volume=drive.Name;
                totalBytes=drive.TotalSize;
                return ReadSpaceSnapshots(local,drive.Name,drive.TotalSize,DateTime.Today);
            } catch(Exception error) {
                if(!Recoverable(error))throw;
                return new SpaceHistory();
            }
        }
        string SpaceTrend(Probe<DiskSpace> disk,bool readOnly,out SpaceHistory history) {
            history=null;
            if(!disk.Ok || disk.Value==null || disk.Value.Total<=0)throw new IOException("Диск недоступен.");
            var now=DateTime.Now;
            bool saved=false;
            if(!readOnly)saved=SaveSpaceSnapshot(local,disk.Value.Volume,disk.Value.Free,disk.Value.Total,now);
            history=ReadSpaceSnapshots(local,disk.Value.Volume,disk.Value.Total,now);
            var previous=history.Samples.FirstOrDefault(sample=>sample.Date<=now.Date.AddDays(-7));
            var text=new StringBuilder();
            if(previous!=null)
                text.Append("Изменение свободного места с "+previous.Date.ToString("dd.MM")+": "+Engine.Size(disk.Value.Free-previous.Free));
            else if(readOnly)text.Append("Для сравнения нужна сохранённая запись хотя бы недельной давности.");
            else text.Append((saved?"Первый замер дня сохранён.":"Замер этого дня уже сохранён.")+" Для сравнения нужна запись хотя бы недельной давности.");
            if(history.Rejected>0)text.Append("\nПропущено повреждённых или недоверенных замеров: "+history.Rejected+".");
            return text.ToString();
        }
        internal static string UpdateText(UpdateRecord record) {
            return record.Date.ToString("d")+" · "+record.Title;
        }
        static string HealthReport(HealthSnapshot snapshot,bool readOnly) {
            var report=new StringBuilder();
            report.AppendLine("Проверка ПК | "+DateTime.Now.ToString("dd.MM.yyyy HH:mm"));
            report.AppendLine();
            report.AppendLine("МЕСТО НА ДИСКЕ");
            if(snapshot.Disk.Ok && snapshot.Disk.Value.Total>0) {
                var disk=snapshot.Disk.Value;
                report.AppendLine(disk.Volume+" свободно "+Engine.Size(disk.Free)+" из "+Engine.Size(disk.Total)+
                    " ("+((double)disk.Free/disk.Total).ToString("P0")+")");
                report.AppendLine(disk.Low?"Места мало по порогу Cleanup. Проверьте крупные файлы и рекомендации Windows.":
                    "Свободного места выше порога Cleanup. Очистка по необходимости.");
            } else report.AppendLine("Размер системного диска не прочитан."+Reason(snapshot.Disk));
            report.AppendLine();
            report.AppendLine("ИСТОРИЯ МЕСТА");
            report.AppendLine(snapshot.SpaceTrend.Ok?snapshot.SpaceTrend.Value:"Замер свободного места недоступен."+Reason(snapshot.SpaceTrend));
            report.AppendLine();
            report.AppendLine("ОБНОВЛЕНИЯ WINDOWS");
            if(!snapshot.LastUpdate.Ok)report.AppendLine("История Windows Update недоступна."+Reason(snapshot.LastUpdate));
            else if(snapshot.LastUpdate.Value==null)report.AppendLine("В последних 40 записях нет успешной установки.");
            else report.AppendLine("Последняя успешная установка: "+UpdateText(snapshot.LastUpdate.Value));
            if(snapshot.PendingUpdates.Ok && snapshot.PendingUpdates.Value.HasValue)
                report.AppendLine("Ожидают установки по локальным данным: "+snapshot.PendingUpdates.Value.Value+".");
            else report.AppendLine("Локальный список ожидающих обновлений недоступен."+Reason(snapshot.PendingUpdates));
            if(!snapshot.Reboot.Ok)report.AppendLine("Статус перезагрузки недоступен."+Reason(snapshot.Reboot));
            else if(snapshot.Reboot.Value.Required)
                report.AppendLine("Windows ожидает перезагрузку: "+String.Join(", ",snapshot.Reboot.Value.Reasons)+".");
            else report.AppendLine("Windows не запрашивает перезагрузку.");
            report.AppendLine("Актуальность обновлений проверяется в самом Центре обновления Windows.");
            report.AppendLine();
            report.AppendLine("ЗАЩИТА MICROSOFT DEFENDER");
            var defender=snapshot.Defender.Ok?snapshot.Defender.Value:null;
            if(defender==null || !defender.RealTimeProtection.HasValue)
                report.AppendLine("Статус Defender недоступен. Проверьте активный антивирус в «Безопасности Windows»."+Reason(snapshot.Defender));
            else report.AppendLine(defender.RealTimeProtection.Value?"Защита Defender в реальном времени включена.":
                "Защита Defender в реальном времени выключена. Активный антивирус проверьте в «Безопасности Windows».");
            if(defender!=null && defender.Definitions!=null)report.AppendLine("Дата баз Defender: "+defender.Definitions);
            if(defender!=null && defender.LastScan!=null)report.AppendLine("Последняя проверка Defender: "+defender.LastScan);
            report.AppendLine();
            report.AppendLine("НА НЕДЕЛЮ");
            report.AppendLine("Проверьте обновления и свежесть резервной копии важных файлов.");
            report.AppendLine("Если ПК загружается медленно, сравните время запуска и список автозагрузки.");
            report.AppendLine("Запускайте очистку при нехватке места или заметном росте временных файлов.");
            report.AppendLine();
            report.Append("Время проверки: "+((long)snapshot.Elapsed.TotalMilliseconds).ToString("N0")+" мс"+(readOnly?" (только чтение).":"."));
            return report.ToString();
        }
        static string Reason<T>(Probe<T> probe) {return probe==null || probe.Ok?"":" ("+probe.Error+")";}

        // ---------- Reboot / Defender / Windows Update ----------
        static RegistryKey LocalMachine() {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Default);
        }
        internal static RebootStatus ReadRebootStatus() {
            var status=new RebootStatus();
            using(var machine=LocalMachine()) {
                CheckRebootKey(machine,@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",null,
                    "обслуживание компонентов Windows",status);
                CheckRebootKey(machine,@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",null,
                    "Центр обновления Windows",status);
                CheckRebootKey(machine,@"SYSTEM\CurrentControlSet\Control\Session Manager","PendingFileRenameOperations",
                    "отложенные операции с файлами",status);
            }
            if(status.Unreadable.Count==3)throw new UnauthorizedAccessException("Ключи реестра состояния перезагрузки недоступны.");
            return status;
        }
        static void CheckRebootKey(RegistryKey machine,string path,string value,string reason,RebootStatus status) {
            try {
                using(var key=machine.OpenSubKey(path,false)) {
                    if(key==null)return;
                    bool pending=value==null;
                    if(value!=null) {
                        var data=key.GetValue(value,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        var lines=data as string[];
                        pending=lines!=null?lines.Any(line=>!String.IsNullOrWhiteSpace(line)):data!=null;
                    }
                    if(pending){status.Required=true;status.Reasons.Add(reason);}
                }
            } catch(System.Security.SecurityException) {status.Unreadable.Add(reason);}
            catch(UnauthorizedAccessException) {status.Unreadable.Add(reason);}
            catch(IOException) {status.Unreadable.Add(reason);}
        }
        internal static Engine.DefenderStatus ReadDefender(CancellationToken token) {
            string wmiError=null;
            try {
                var scope=new ManagementScope(@"\\.\root\Microsoft\Windows\Defender");
                scope.Options.Timeout=TimeSpan.FromSeconds(10);
                var status=new Engine.DefenderStatus();
                ForEachWmi(scope,"SELECT RealTimeProtectionEnabled, AntivirusSignatureLastUpdated, QuickScanEndTime, FullScanEndTime FROM MSFT_MpComputerStatus",token,item=>{
                    var enabled=item["RealTimeProtectionEnabled"];
                    if(enabled!=null)status.RealTimeProtection=Convert.ToBoolean(enabled,CultureInfo.InvariantCulture);
                    var signatures=WmiDate(item["AntivirusSignatureLastUpdated"]);
                    if(signatures.HasValue)status.Definitions=signatures.Value.ToString("g");
                    var quick=WmiDate(item["QuickScanEndTime"]);
                    var full=WmiDate(item["FullScanEndTime"]);
                    var last=quick.HasValue && full.HasValue?(quick.Value>full.Value?quick:full):quick??full;
                    if(last.HasValue)status.LastScan=last.Value.ToString("g")+(last==full?" (полная)":" (быстрая)");
                });
                if(status.RealTimeProtection.HasValue)return status;
                wmiError="WMI не вернул статус Defender.";
            } catch(ManagementException error) {wmiError=error.Message.Trim();}
            catch(COMException error) {wmiError=Describe(error);}
            catch(UnauthorizedAccessException error) {wmiError=error.Message;}
            token.ThrowIfCancellationRequested();
            var fallback=DefenderFromRegistry();
            if(fallback.RealTimeProtection.HasValue || fallback.Definitions!=null)return fallback;
            throw new IOException("WMI: "+wmiError+" Реестр Defender недоступен.");
        }
        static Engine.DefenderStatus DefenderFromRegistry() {
            var status=new Engine.DefenderStatus();
            bool running=false;
            try {
                using(var service=new ServiceController("WinDefend"))running=service.Status==ServiceControllerStatus.Running;
            } catch(InvalidOperationException) {running=false;}
            catch(Win32Exception) {running=false;}
            try {
                using(var machine=LocalMachine()) {
                    using(var realTime=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection",false)) {
                        if(realTime!=null) {
                            var disabled=realTime.GetValue("DisableRealtimeMonitoring");
                            if(disabled is int)status.RealTimeProtection=running && (int)disabled==0;
                            else if(running)status.RealTimeProtection=true;
                        }
                    }
                    using(var signatures=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates",false)) {
                        var time=signatures==null?null:RegistryFileTime(signatures.GetValue("SignaturesLastUpdated"));
                        if(time.HasValue)status.Definitions=time.Value.ToString("g");
                    }
                    using(var scan=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Scan",false)) {
                        var time=scan==null?null:RegistryFileTime(scan.GetValue("LastScanRun"));
                        if(time.HasValue)status.LastScan=time.Value.ToString("g");
                    }
                }
            } catch(System.Security.SecurityException error) {Trace.TraceInformation(error.Message);}
            catch(UnauthorizedAccessException error) {Trace.TraceInformation(error.Message);}
            catch(IOException error) {Trace.TraceInformation(error.Message);}
            return status;
        }
        static DateTime? RegistryFileTime(object value) {
            var bytes=value as byte[];
            if(bytes==null || bytes.Length!=8)return null;
            long time=BitConverter.ToInt64(bytes,0);
            if(time<=0 || time>2650467743999999999L)return null;
            return DateTime.FromFileTimeUtc(time).ToLocalTime();
        }
        static DateTime? WmiDate(object value) {
            var text=value as string;
            if(String.IsNullOrEmpty(text))return null;
            try {
                var date=ManagementDateTimeConverter.ToDateTime(text);
                return date.Year<1980?(DateTime?)null:date;
            } catch(ArgumentException) {return null;}
        }
        static void ForEachWmi(ManagementScope scope,string query,CancellationToken token,Action<ManagementObject> handle) {
            token.ThrowIfCancellationRequested();
            var options=new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(10),ReturnImmediately=true,Rewindable=false};
            using(var searcher=new ManagementObjectSearcher(scope,new ObjectQuery(query),options))
            using(var results=searcher.Get()) {
                foreach(ManagementBaseObject item in results) {
                    using(item) {
                        token.ThrowIfCancellationRequested();
                        var managed=item as ManagementObject;
                        if(managed!=null)handle(managed);
                    }
                }
            }
        }
        static ManagementScope CimV2() {
            var scope=new ManagementScope(@"\\.\root\cimv2");
            scope.Options.Timeout=TimeSpan.FromSeconds(10);
            return scope;
        }

        // Windows Update Agent COM objects are used on a private STA thread with a hard timeout.
        internal static T RunSta<T>(Func<T> work,TimeSpan timeout,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            T result=default(T);
            Exception failure=null;
            var thread=new Thread(()=>{
                try {result=work();}
                catch(Exception error) {failure=error;}
            }){IsBackground=true,Name="CleanupStudio diagnostics STA"};
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var clock=Stopwatch.StartNew();
            while(!thread.Join(50)) {
                token.ThrowIfCancellationRequested();
                if(clock.Elapsed>timeout)throw new System.TimeoutException("Истекло время ожидания Windows Update.");
            }
            if(failure!=null)ExceptionDispatchInfo.Capture(failure).Throw();
            return result;
        }
        static object CreateCom(string progId) {
            var type=Type.GetTypeFromProgID(progId,false);
            if(type==null)throw new COMException("Компонент "+progId+" не зарегистрирован.");
            return Activator.CreateInstance(type);
        }
        static object ComGet(object target,string name,params object[] args) {
            return target.GetType().InvokeMember(name,BindingFlags.GetProperty,null,target,args,CultureInfo.InvariantCulture);
        }
        static void ComSet(object target,string name,object value) {
            target.GetType().InvokeMember(name,BindingFlags.SetProperty,null,target,new[]{value},CultureInfo.InvariantCulture);
        }
        static object ComCall(object target,string name,params object[] args) {
            return target.GetType().InvokeMember(name,BindingFlags.InvokeMethod,null,target,args,CultureInfo.InvariantCulture);
        }
        static void Release(params object[] items) {
            foreach(var item in items)if(item!=null && Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
        }
        internal static IList<UpdateRecord> WindowsUpdateHistory(int limit,TimeSpan timeout,CancellationToken token) {
            return RunSta(()=>{
                object session=null,searcher=null,history=null;
                var records=new List<UpdateRecord>();
                try {
                    session=CreateCom("Microsoft.Update.Session");
                    searcher=ComCall(session,"CreateUpdateSearcher");
                    int count=Math.Min(limit,Convert.ToInt32(ComCall(searcher,"GetTotalHistoryCount"),CultureInfo.InvariantCulture));
                    if(count<=0)return records;
                    history=ComCall(searcher,"QueryHistory",0,count);
                    int available=Convert.ToInt32(ComGet(history,"Count"),CultureInfo.InvariantCulture);
                    for(int i=0;i<available && !token.IsCancellationRequested;i++) {
                        object entry=null;
                        try {
                            entry=ComGet(history,"Item",i);
                            var date=(DateTime)ComGet(entry,"Date");
                            records.Add(new UpdateRecord{
                                Date=DateTime.SpecifyKind(date,DateTimeKind.Utc).ToLocalTime(),
                                Title=Convert.ToString(ComGet(entry,"Title"),CultureInfo.CurrentCulture),
                                Operation=Convert.ToInt32(ComGet(entry,"Operation"),CultureInfo.InvariantCulture),
                                Result=Convert.ToInt32(ComGet(entry,"ResultCode"),CultureInfo.InvariantCulture)});
                        } finally {Release(entry);}
                    }
                    return records;
                } finally {Release(history,searcher,session);}
            },timeout,token);
        }
        internal static int? PendingWindowsUpdates(TimeSpan timeout,CancellationToken token) {
            return RunSta<int?>(()=>{
                object session=null,searcher=null,result=null,updates=null;
                try {
                    session=CreateCom("Microsoft.Update.Session");
                    searcher=ComCall(session,"CreateUpdateSearcher");
                    ComSet(searcher,"Online",false);
                    ComSet(searcher,"CanAutomaticallyUpgradeService",false);
                    result=ComCall(searcher,"Search","IsInstalled=0 and IsHidden=0");
                    if(Convert.ToInt32(ComGet(result,"ResultCode"),CultureInfo.InvariantCulture)!=2)
                        throw new IOException("Поиск обновлений Windows не завершился успешно.");
                    updates=ComGet(result,"Updates");
                    return Convert.ToInt32(ComGet(updates,"Count"),CultureInfo.InvariantCulture);
                } finally {Release(updates,result,searcher,session);}
            },timeout,token);
        }

        // ---------- Space snapshots (SEC-02: FileGuard-only storage) ----------
        internal static string SpaceFileName(DateTime day,string volume) {
            return "space-"+day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"-"+Char.ToUpperInvariant(volume[0])+".txt";
        }
        static bool ValidVolume(string volume) {
            return volume!=null && volume.Length==3 && Char.IsLetter(volume[0]) && volume[0]<128 && volume[1]==':' && volume[2]=='\\';
        }
        static void PruneSamples(string folder,string volume,DateTime today) {
            foreach(var file in Directory.EnumerateFiles(folder,"space-????-??-??-"+Char.ToUpperInvariant(volume[0])+".txt")) {
                string name=Path.GetFileName(file);
                if(name.Length!=22 || !DateTime.TryParseExact(name.Substring(6,10),"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var date) || date>today.Date.AddDays(-30) || name!=SpaceFileName(date,volume))continue;
                try {
                    if(ReadSpaceFile(file,null,true,out _)==true)FileGuard.RemoveFileSafe(file);
                } catch(Exception ex) when(Recoverable(ex)) {}
            }
        }
        internal static bool SaveSpaceSnapshot(string local,string volume,long free,long capacity,DateTime when) {
            if(!ValidVolume(volume) || free<0 || capacity<=0 || free>capacity)throw new ArgumentException("Некорректный замер свободного места.");
            string studio=AppSettings.AppDataDirectory(local),folder=Path.Combine(studio,"space");
            string parent=Path.GetDirectoryName(studio);
            if(String.IsNullOrEmpty(parent))parent=local;
            string path=Path.Combine(folder,SpaceFileName(when,volume));
            using(FileGuard.LockSettings(studio))
            using(FileGuard.HoldDirectory(parent)) {
                FileGuard.CreateSettingsDirectory(studio);
                using(FileGuard.HoldDirectory(studio)) {
                    FileGuard.ValidateSettingsDirectory(studio);
                    FileGuard.CreateSettingsDirectory(folder);
                    using(FileGuard.HoldDirectory(folder)) {
                        FileGuard.ValidateSettingsDirectory(folder);
                        PruneSamples(folder,volume,when);
                        using(var existing=AppSettings.OpenExisting(path,false))if(existing!=null)return false;
                        string temporary=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                        try {
                            var data=Encoding.ASCII.GetBytes(free.ToString(CultureInfo.InvariantCulture)+" "+capacity.ToString(CultureInfo.InvariantCulture));
                            using(var stream=new FileStream(FileGuard.NativePath(temporary),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                                stream.Write(data,0,data.Length);
                                stream.Flush(true);
                            }
                            try {FileGuard.PublishSettingsFile(temporary,path,null);}
                            catch(IOException) {
                                if(File.Exists(FileGuard.NativePath(path)))return false;
                                throw;
                            }
                            return true;
                        } finally {
                            if(File.Exists(FileGuard.NativePath(temporary)))File.Delete(FileGuard.NativePath(temporary));
                        }
                    }
                }
            }
        }
        static bool Missing(Exception error) {
            var native=error as Win32Exception;
            return native!=null && (native.NativeErrorCode==2 || native.NativeErrorCode==3) ||
                error is FileNotFoundException || error is DirectoryNotFoundException;
        }
        static bool Recoverable(Exception error) {
            return error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
                error is InvalidOperationException || error is ArgumentException || error is System.Security.SecurityException;
        }
        // Folder is usable only if it is a plain local directory with a trusted (owner/SYSTEM/Administrators) ACL.
        static bool UsableFolder(string folder,bool requireStrictAcl,ref int rejected,List<string> notes) {
            try {
                if(requireStrictAcl)FileGuard.ValidateSettingsDirectory(folder);
                else using(FileGuard.HoldDirectory(folder)) {}
                return true;
            } catch(Exception error) {
                if(!Recoverable(error))throw;
                if(Missing(error))return false;
                rejected++;
                if(notes!=null)notes.Add("Папка пропущена: "+folder+" · "+error.Message);
                return false;
            }
        }
        internal static SpaceHistory ReadSpaceSnapshots(string local,string volume,long capacity,DateTime today) {
            var history=new SpaceHistory();
            if(!ValidVolume(volume))throw new ArgumentException("Некорректный том.");
            var folders=new List<Tuple<string,bool>>();
            foreach(var entry in new[]{Tuple.Create(Path.Combine(AppSettings.AppDataDirectory(local),"space"),true),
                Tuple.Create(Path.Combine(local,"CleanupStudioSpace"),false)}) {
                string candidate=entry.Item1;
                if(UsableFolder(candidate,entry.Item2,ref history.Rejected,null))folders.Add(Tuple.Create(candidate,entry.Item2));
            }
            for(int i=0;i<30;i++) {
                var date=today.Date.AddDays(-i);
                foreach(var folder in folders) {
                    long free;
                    var state=ReadSpaceFile(Path.Combine(folder.Item1,SpaceFileName(date,volume)),capacity,folder.Item2,out free);
                    if(state==null)continue;
                    if(!state.Value){history.Rejected++;continue;}
                    history.Samples.Add(new SpaceSample{Date=date,Free=free});
                    break;
                }
            }
            return history;
        }
        // null: file is absent; false: rejected (corrupt, oversized, redirected or untrusted); true: parsed.
        static bool? ReadSpaceFile(string path,long? capacity,bool requireStrictAcl,out long free) {
            free=0;
            try {
                using(var file=FileGuard.OpenRegularRead(path)) {
                    if(file.Stream.Length>128)return false;
                    if(requireStrictAcl)FileGuard.ValidateSettingsFile(file);
                    var buffer=new byte[(int)file.Stream.Length];
                    int read=0;
                    while(read<buffer.Length) {
                        int count=file.Stream.Read(buffer,read,buffer.Length-read);
                        if(count<=0)break;
                        read+=count;
                    }
                    var parts=Encoding.ASCII.GetString(buffer,0,read).Split(' ');
                    long size;
                    if(parts.Length==2 && Int64.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out free) &&
                        Int64.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out size) &&
                        (capacity==null || size==capacity) && size>0 && free>=0 && free<=size)return true;
                    free=0;
                    return false;
                }
            } catch(Exception error) {
                if(!Recoverable(error))throw;
                return Missing(error)?(bool?)null:false;
            }
        }
        internal string SpaceHistoryReport(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            var history=ReadSpaceSnapshots(local,drive.Name,drive.TotalSize,DateTime.Today);
            var text=new StringBuilder();
            text.AppendLine("Свободное место на "+drive.Name+" за последние 30 дней");
            text.AppendLine("Первый замер дня сохраняется локально при нажатии «Проверить ПК».");
            text.AppendLine();
            if(history.Samples.Count==0)text.AppendLine("История пока пуста.");
            foreach(var sample in history.Samples) {
                int count=(int)Math.Round(24.0*sample.Free/drive.TotalSize);
                count=Math.Max(0,Math.Min(24,count));
                text.AppendLine(sample.Date.ToString("dd.MM")+"   "+new string('█',count)+new string('░',24-count)+" "+Engine.Size(sample.Free));
            }
            if(history.Rejected>0)text.AppendLine("Пропущено повреждённых или недоверенных замеров: "+history.Rejected+".");
            return text.ToString().TrimEnd();
        }

        // ---------- Cleanup history (run-*.json) ----------
        internal static string CleanupHistory(string local,CancellationToken token) {
            var notes=new List<string>();
            var entries=new List<Tuple<ScanEntry,bool>>();
            int rejected=0;
            foreach(var target in new[]{Tuple.Create(Path.Combine(AppSettings.AppDataDirectory(local),"logs"),true),
                Tuple.Create(Path.Combine(local,"Cleanup"),false),
                Tuple.Create(Path.Combine(local,"Cleanup_v3"),false)}) {
                token.ThrowIfCancellationRequested();
                string folder=target.Item1;
                if(!UsableFolder(folder,target.Item2,ref rejected,notes))continue;
                var totals=new ScanTotals();
                foreach(var entry in FastScanner.Walk(folder,totals,token,true,false,DateTime.MinValue)) {
                    if(entry.Directory || !entry.Name.StartsWith("run-",StringComparison.OrdinalIgnoreCase) ||
                        !entry.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
                    if(entry.Length>HistoryFileLimit){rejected++;continue;}
                    entries.Add(Tuple.Create(entry,target.Item2));
                }
            }
            var text=new StringBuilder();
            if(entries.Count==0)text.AppendLine("Отчётов об очистке пока нет.");
            foreach(var entry in entries.OrderByDescending(e=>e.Item1.Name,StringComparer.OrdinalIgnoreCase).Take(10)) {
                token.ThrowIfCancellationRequested();
                string line;
                text.AppendLine(TryReadRun(entry.Item1.Path,entry.Item2,out line)?line:"Не удалось прочитать отчёт "+entry.Item1.Name+".");
            }
            if(rejected>0)text.AppendLine("Пропущено недоверенных или слишком больших отчётов: "+rejected+".");
            foreach(var note in notes)text.AppendLine(note);
            return text.ToString().TrimEnd();
        }
        internal static bool TryReadRun(string path,bool requireStrictAcl,out string line) {
            line=null;
            try {
                string json;
                using(var file=FileGuard.OpenRegularRead(path)) {
                    if(file.Stream.Length>HistoryFileLimit)return false;
                    if(requireStrictAcl)FileGuard.ValidateSettingsFile(file);
                    using(var reader=new StreamReader(file.Stream,StrictUtf8,true))json=reader.ReadToEnd();
                }
                var record=new LegacyJson().DeserializeObject(json) as IDictionary<string,object>;
                if(record==null)return false;
                object stamp,categories;
                if(!record.TryGetValue("TimestampUtc",out stamp) || !(stamp is string))return false;
                DateTimeOffset when;
                if(!DateTimeOffset.TryParse((string)stamp,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out when))return false;
                long deleted=0,failed=0,bytes=0;
                if(record.TryGetValue("Categories",out categories) && categories is IEnumerable && !(categories is string)) {
                    foreach(var item in (IEnumerable)categories) {
                        var category=item as IDictionary<string,object>;
                        if(category==null)return false;
                        deleted+=Number(category,"Deleted");
                        failed+=Number(category,"Failed");
                        bytes+=Number(category,"Bytes");
                    }
                }
                line=when.ToLocalTime().ToString("g")+"  удалено: "+deleted.ToString("N0")+" ("+Engine.Size(bytes)+"), ошибок: "+failed.ToString("N0");
                return true;
            } catch(Exception error) {
                if(!(Recoverable(error) || error is DecoderFallbackException || error is FormatException ||
                    error is OverflowException || error is InvalidCastException))throw;
                return false;
            }
        }
        static long Number(IDictionary<string,object> data,string key) {
            object value;
            if(!data.TryGetValue(key,out value) || value==null)return 0;
            return Convert.ToInt64(value,CultureInfo.InvariantCulture);
        }

        // ---------- Folder reports (FastScanner) ----------
        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id,uint flags,IntPtr token,out IntPtr path);
        static readonly Guid DownloadsId=new Guid("374DE290-123F-4565-9164-39C4925E467B");
        internal static string DownloadsFolder() {
            IntPtr buffer=IntPtr.Zero;
            try {
                if(SHGetKnownFolderPath(DownloadsId,0x4000,IntPtr.Zero,out buffer)==0 && buffer!=IntPtr.Zero) {
                    string path=Marshal.PtrToStringUni(buffer);
                    if(!String.IsNullOrEmpty(path))return path;
                }
            } finally {if(buffer!=IntPtr.Zero)Marshal.FreeCoTaskMem(buffer);}
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        }
        internal static string[] SearchFolders() {
            return new[]{DownloadsFolder(),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)}
                .Where(path=>!String.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        static IEnumerable<ScanEntry> LimitedFiles(string root,ScanTotals totals,CancellationToken token,Action limited) {
            foreach(var entry in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue)) {
                if(Interlocked.Read(ref totals.Visited)>TreeLimit){limited();yield break;}
                if(!entry.Directory)yield return entry;
            }
        }
        internal static string DownloadUsage(string folder,CancellationToken token) {
            var totals=new ScanTotals();
            bool limited=false;
            var groups=new Dictionary<string,Tuple<long,long>>(StringComparer.OrdinalIgnoreCase);
            ScanEntry largest=null;
            long bytes=0;
            foreach(var file in LimitedFiles(folder,totals,token,()=>limited=true)) {
                string extension=Path.GetExtension(file.Name).ToLowerInvariant();
                if(extension.Length==0)extension="(без расширения)";
                Tuple<long,long> group;
                groups.TryGetValue(extension,out group);
                groups[extension]=Tuple.Create((group==null?0:group.Item1)+1,(group==null?0:group.Item2)+file.Length);
                bytes+=file.Length;
                if(largest==null || file.Length>largest.Length)largest=file;
            }
            var text=new StringBuilder();
            text.AppendLine("Папка: "+folder);
            text.AppendLine("Размер просмотренных файлов: "+Engine.Size(bytes));
            if(largest!=null)text.AppendLine("Крупнейший файл: "+largest.Path+" ("+Engine.Size(largest.Length)+")");
            text.AppendLine();
            var rows=groups.OrderByDescending(g=>g.Value.Item2).Take(20).ToList();
            if(rows.Count>0) {
                int width=Math.Max(3,rows.Max(r=>r.Key.Length));
                text.AppendLine("Тип".PadRight(width)+"  "+"Файлов".PadLeft(8)+"  "+"Объём".PadLeft(12));
                foreach(var row in rows)
                    text.AppendLine(row.Key.PadRight(width)+"  "+row.Value.Item1.ToString("N0").PadLeft(8)+"  "+Engine.Size(row.Value.Item2).PadLeft(12));
            } else text.AppendLine("Файлов в просмотренной области нет.");
            if(limited)text.AppendLine("Лимит 30 000 элементов. Показана просмотренная часть.");
            if(totals.RootUnavailable || totals.Errors>0 || totals.Skipped>0)
                text.AppendLine("Недоступных корней: "+(totals.RootUnavailable?1:0)+". Ошибок: "+totals.Errors+". Исключено: "+totals.Skipped+".");
            return text.ToString().TrimEnd();
        }
        internal static string LargeFiles(IEnumerable<string> folders,CancellationToken token) {
            var text=new StringBuilder("Крупные файлы от "+Engine.Size(LargeFile)+". Только просмотр.\n");
            foreach(var folder in folders) {
                token.ThrowIfCancellationRequested();
                var totals=new ScanTotals();
                bool limited=false;
                var top=new List<ScanEntry>();
                foreach(var file in LimitedFiles(folder,totals,token,()=>limited=true)) {
                    if(file.Length<LargeFile)continue;
                    top.Add(file);
                    if(top.Count>20) {
                        var smallest=top[0];
                        foreach(var item in top)if(item.Length<smallest.Length)smallest=item;
                        top.Remove(smallest);
                    }
                }
                text.AppendLine().AppendLine(folder);
                foreach(var file in top.OrderByDescending(f=>f.Length))text.AppendLine("  "+Engine.Size(file.Length).PadLeft(12)+"  "+file.Path);
                if(top.Count==0)text.AppendLine("  В просмотренной области крупных файлов не найдено.");
                if(totals.RootUnavailable)text.AppendLine("  Папка недоступна или является ссылкой.");
                if(limited)text.AppendLine("  Достигнут предел 30 000 элементов. Список неполный.");
                if(totals.Errors>0)text.AppendLine("  Ошибок чтения: "+totals.Errors);
            }
            return text.ToString().TrimEnd();
        }

        // ---------- System reports ----------
        static string DriveSpace() {
            var text=new StringBuilder();
            foreach(var drive in DriveInfo.GetDrives()) {
                try {
                    if(drive.DriveType!=DriveType.Fixed || !drive.IsReady || drive.TotalSize<=0)continue;
                    text.AppendLine(drive.Name+"  свободно "+Engine.Size(drive.AvailableFreeSpace)+" из "+Engine.Size(drive.TotalSize)+
                        " ("+((double)drive.AvailableFreeSpace/drive.TotalSize).ToString("P0")+")");
                } catch(IOException error) {Trace.TraceInformation(error.Message);}
                catch(UnauthorizedAccessException error) {Trace.TraceInformation(error.Message);}
            }
            return text.ToString();
        }
        static string Table(IList<string[]> rows,params string[] headers) {
            var widths=headers.Select((h,i)=>Math.Max(h.Length,rows.Count==0?0:rows.Max(r=>(r[i]??"").Length))).ToArray();
            var text=new StringBuilder();
            text.AppendLine(String.Join("  ",headers.Select((h,i)=>h.PadRight(widths[i]))).TrimEnd());
            text.AppendLine(String.Join("  ",widths.Select(w=>new string('-',w))));
            foreach(var row in rows)text.AppendLine(String.Join("  ",row.Select((c,i)=>(c??"").PadRight(widths[i]))).TrimEnd());
            return text.ToString();
        }
        internal static string DriveHealth(CancellationToken token) {
            var text=new StringBuilder(DriveSpace());
            try {
                var scope=new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Options.Timeout=TimeSpan.FromSeconds(10);
                var rows=new List<string[]>();
                ForEachWmi(scope,"SELECT FriendlyName, MediaType, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk",token,disk=>{
                    var operational=disk["OperationalStatus"] as ushort[];
                    rows.Add(new[]{Convert.ToString(disk["FriendlyName"],CultureInfo.CurrentCulture),
                        MediaType(disk["MediaType"]),HealthName(disk["HealthStatus"]),
                        operational==null?"":String.Join(", ",operational.Select(OperationalName))});
                });
                if(rows.Count==0)text.AppendLine("Windows не вернула сведения о физических дисках.");
                else text.AppendLine().Append(Table(rows,"Диск","Тип","Состояние","Работа"));
            } catch(ManagementException error) {text.AppendLine("Статус физических дисков недоступен: "+error.Message.Trim());}
            catch(COMException error) {text.AppendLine("Статус физических дисков недоступен: "+Describe(error));}
            catch(UnauthorizedAccessException error) {text.AppendLine("Статус физических дисков недоступен: "+error.Message);}
            return text.ToString().TrimEnd();
        }
        static string MediaType(object value) {
            switch(Convert.ToInt32(value??0,CultureInfo.InvariantCulture)) {
                case 3: return "HDD";
                case 4: return "SSD";
                case 5: return "SCM";
                default: return "Не указан";
            }
        }
        static string HealthName(object value) {
            switch(Convert.ToInt32(value??5,CultureInfo.InvariantCulture)) {
                case 0: return "Исправен";
                case 1: return "Предупреждение";
                case 2: return "Неисправен";
                default: return "Неизвестно";
            }
        }
        static string OperationalName(ushort value) {
            switch(value) {
                case 2: return "OK";
                case 3: return "Снижена";
                case 5: return "Прогноз сбоя";
                case 10: return "Остановлен";
                case 11: return "Обслуживание";
                case 13: return "Нет связи";
                case 0xD010: return "В сети";
                case 0xD011: return "Не в сети";
                default: return value.ToString(CultureInfo.InvariantCulture);
            }
        }
        internal static string UpdateHistoryReport(CancellationToken token) {
            var states=new[]{"Не начато","В процессе","Успешно","С ошибками","Сбой","Отменено"};
            var text=new StringBuilder();
            foreach(var record in WindowsUpdateHistory(12,TimeSpan.FromSeconds(20),token)) {
                string state=record.Result>=0 && record.Result<states.Length?states[record.Result]:"Неизвестно";
                string operation=record.Operation==1?"Установка":record.Operation==2?"Удаление":"Операция";
                text.AppendLine(record.Date.ToString("g")+"   "+operation+" · "+state);
                text.AppendLine("  "+record.Title);
            }
            return text.ToString().TrimEnd();
        }
        internal static string InstalledApps(CancellationToken token) {
            var found=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            int entries=0;
            var roots=new List<Tuple<RegistryHive,RegistryView>>{Tuple.Create(RegistryHive.CurrentUser,RegistryView.Default)};
            if(Environment.Is64BitOperatingSystem) {
                roots.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Registry64));
                roots.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Registry32));
            } else roots.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Default));
            foreach(var root in roots) {
                try {
                    using(var hive=RegistryKey.OpenBaseKey(root.Item1,root.Item2))
                    using(var uninstall=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",false)) {
                        if(uninstall==null)continue;
                        foreach(var name in uninstall.GetSubKeyNames()) {
                            token.ThrowIfCancellationRequested();
                            try {
                                using(var app=uninstall.OpenSubKey(name,false)) {
                                    if(app==null)continue;
                                    var display=app.GetValue("DisplayName") as string;
                                    var system=app.GetValue("SystemComponent");
                                    if(String.IsNullOrWhiteSpace(display) || (system is int && (int)system==1))continue;
                                    entries++;
                                    var estimate=app.GetValue("EstimatedSize");
                                    long kb;
                                    if(estimate==null || !Int64.TryParse(Convert.ToString(estimate,CultureInfo.InvariantCulture),out kb) || kb<=0 || kb>Int32.MaxValue)continue;
                                    long current;
                                    if(!found.TryGetValue(display.Trim(),out current) || current<kb*1024)found[display.Trim()]=kb*1024;
                                }
                            } catch(System.Security.SecurityException error) {Trace.TraceInformation(error.Message);}
                            catch(UnauthorizedAccessException error) {Trace.TraceInformation(error.Message);}
                            catch(IOException error) {Trace.TraceInformation(error.Message);}
                        }
                    }
                } catch(System.Security.SecurityException error) {Trace.TraceInformation(error.Message);}
                catch(UnauthorizedAccessException error) {Trace.TraceInformation(error.Message);}
                catch(IOException error) {Trace.TraceInformation(error.Message);}
            }
            var text=new StringBuilder("Программы с заявленным размером в реестре. Размеры могут отличаться от фактических.\n");
            if(entries==0)return text.Append("Доступных записей нет.").ToString();
            text.AppendLine();
            text.AppendLine("Размер".PadLeft(12)+"  Программа");
            foreach(var app in found.OrderByDescending(a=>a.Value).Take(25))text.AppendLine(Engine.Size(app.Value).PadLeft(12)+"  "+app.Key);
            return text.ToString().TrimEnd();
        }
        internal static string NetworkReport(CancellationToken token) {
            var text=new StringBuilder("Подключения и локальные настройки сети\n");
            foreach(var network in NetworkInterface.GetAllNetworkInterfaces()) {
                token.ThrowIfCancellationRequested();
                if(network.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
                text.AppendLine().AppendLine(network.Name+"  ["+network.OperationalStatus+"]");
                if(network.OperationalStatus!=OperationalStatus.Up)continue;
                try {
                    var ip=network.GetIPProperties();
                    var v4=ip.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork).Select(a=>a.Address.ToString()).ToArray();
                    var gateways=ip.GatewayAddresses.Select(a=>a.Address.ToString()).ToArray();
                    var dns=ip.DnsAddresses.Select(a=>a.ToString()).ToArray();
                    if(v4.Length>0)text.AppendLine("  IPv4: "+String.Join(", ",v4));
                    if(gateways.Length>0)text.AppendLine("  Шлюз: "+String.Join(", ",gateways));
                    if(dns.Length>0)text.AppendLine("  DNS: "+String.Join(", ",dns));
                } catch(NetworkInformationException) {text.AppendLine("  Настройки адаптера недоступны.");}
            }
            text.AppendLine().Append("Отчёт читает локальные данные. Доступ в интернет и скорость соединения не измеряются.");
            return text.ToString();
        }
        static IList<EventRecord> ReadEvents(string log,string xpath,int maximum,CancellationToken token) {
            var records=new List<EventRecord>();
            var query=new EventLogQuery(log,PathType.LogName,xpath){ReverseDirection=true};
            try {
                using(var reader=new EventLogReader(query)) {
                    while(records.Count<maximum) {
                        token.ThrowIfCancellationRequested();
                        var record=reader.ReadEvent(TimeSpan.FromSeconds(5));
                        if(record==null)break;
                        records.Add(record);
                    }
                }
                return records;
            } catch {
                foreach(var record in records)record.Dispose();
                throw;
            }
        }
        internal static string ReliabilityReport(CancellationToken token) {
            var text=new StringBuilder();
            foreach(var log in new[]{"System","Application"}) {
                text.AppendLine("Последние ошибки за 7 дней · "+log);
                try {
                    var events=ReadEvents(log,"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 604800000]]]",12,token);
                    try {
                        if(events.Count==0)text.AppendLine("Совпадений нет.");
                        else text.Append(Table(events.Select(e=>new[]{e.TimeCreated.HasValue?e.TimeCreated.Value.ToString("g"):"",
                            e.ProviderName,e.Id.ToString(CultureInfo.InvariantCulture)}).ToList(),"Время","Источник","Код"));
                    } finally {foreach(var e in events)e.Dispose();}
                } catch(EventLogException error) {text.AppendLine("Журнал недоступен: "+error.Message.Trim());}
                catch(UnauthorizedAccessException error) {text.AppendLine("Журнал недоступен: "+error.Message);}
                text.AppendLine();
            }
            return text.ToString().TrimEnd();
        }
        internal static string BootHistory(CancellationToken token) {
            var text=new StringBuilder();
            try {
                var events=ReadEvents("Microsoft-Windows-Diagnostics-Performance/Operational","*[System[(EventID=100)]]",10,token);
                try {
                    foreach(var record in events) {
                        var xml=new XmlDocument{XmlResolver=null};
                        xml.LoadXml(record.ToXml());
                        long milliseconds=0;
                        foreach(XmlNode node in xml.GetElementsByTagName("Data")) {
                            var element=node as XmlElement;
                            if(element!=null && element.GetAttribute("Name")=="BootTime") {
                                Int64.TryParse(element.InnerText,NumberStyles.Integer,CultureInfo.InvariantCulture,out milliseconds);
                                break;
                            }
                        }
                        if(milliseconds>0 && record.TimeCreated.HasValue)
                            text.AppendLine(record.TimeCreated.Value.ToString("g")+"   "+(milliseconds/1000d).ToString("N1")+" с");
                    }
                } finally {foreach(var e in events)e.Dispose();}
                text.Append("Время по журналу Windows включает этап фоновой загрузки.");
            } catch(EventLogException) {return "Windows не предоставила историю загрузок для текущей учётной записи.";}
            catch(UnauthorizedAccessException) {return "Windows не предоставила историю загрузок для текущей учётной записи.";}
            catch(XmlException) {return "Windows не предоставила историю загрузок для текущей учётной записи.";}
            return text.ToString();
        }
        // Runs a Windows console tool directly (no PowerShell host), bound to a kill-on-close job.
        internal static string RunTool(string fileName,string arguments,TimeSpan timeout,CancellationToken token,Encoding encoding) {
            token.ThrowIfCancellationRequested();
            var info=new ProcessStartInfo(fileName,arguments){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=encoding,StandardErrorEncoding=encoding};
            using(var process=Process.Start(info)) {
                if(process==null)throw new IOException("Не удалось запустить "+Path.GetFileName(fileName)+".");
                using(ChildProcessJob.Attach(process)) {
                    try {
                        var output=process.StandardOutput.ReadToEndAsync();
                        var errors=process.StandardError.ReadToEndAsync();
                        var clock=Stopwatch.StartNew();
                        while(!process.WaitForExit(100)) {
                            token.ThrowIfCancellationRequested();
                            if(clock.Elapsed>timeout)throw new System.TimeoutException("Истекло время ожидания "+Path.GetFileName(fileName)+".");
                        }
                        if(!Task.WaitAll(new Task[]{output,errors},1000))throw new IOException("Поток вывода "+Path.GetFileName(fileName)+" не закрыт.");
                        if(process.ExitCode!=0)throw new IOException(Path.GetFileName(fileName)+" завершился с кодом 0x"+process.ExitCode.ToString("X8")+". "+errors.Result.Trim());
                        return output.Result.Trim();
                    } finally {
                        try {
                            if(!process.HasExited) {
                                process.Kill();
                                process.WaitForExit(1000);
                            }
                        } catch(InvalidOperationException error) {Trace.TraceInformation(error.Message);}
                        catch(Win32Exception error) {Trace.TraceInformation(error.Message);}
                    }
                }
            }
        }
        internal static string PowerReport(CancellationToken token) {
            var text=new StringBuilder();
            try {
                int count=0;
                ForEachWmi(CimV2(),"SELECT Name, EstimatedChargeRemaining FROM Win32_Battery",token,battery=>{
                    count++;
                    text.AppendLine(Convert.ToString(battery["Name"],CultureInfo.CurrentCulture)+": заряд "+
                        Convert.ToString(battery["EstimatedChargeRemaining"],CultureInfo.CurrentCulture)+"%");
                });
                if(count==0)text.AppendLine("Сведения об аккумуляторе от Windows не получены.");
            } catch(ManagementException error) {text.AppendLine("Сведения об аккумуляторе недоступны: "+error.Message.Trim());}
            catch(COMException error) {text.AppendLine("Сведения об аккумуляторе недоступны: "+Describe(error));}
            try {
                var oem=Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                text.Append(RunTool(Path.Combine(Environment.SystemDirectory,"powercfg.exe"),"/getactivescheme",TimeSpan.FromSeconds(5),token,oem));
            } catch(Exception error) {
                if(error is OperationCanceledException || !(Recoverable(error) || error is System.TimeoutException))throw;
                text.Append("Не удалось прочитать текущую схему питания.");
            }
            return text.ToString().TrimEnd();
        }
        sealed class ProcessSample {internal string Name;internal int Id;internal double Cpu;internal long Memory;}
        static Dictionary<string,ProcessSample> ProcessSnapshot() {
            var snapshot=new Dictionary<string,ProcessSample>();
            foreach(var process in Process.GetProcesses()) {
                try {
                    snapshot[process.Id+":"+process.StartTime.Ticks]=new ProcessSample{Name=process.ProcessName,Id=process.Id,
                        Cpu=process.TotalProcessorTime.TotalSeconds,Memory=process.WorkingSet64};
                } catch(Win32Exception error) {Trace.TraceInformation(error.Message);}
                catch(InvalidOperationException error) {Trace.TraceInformation(error.Message);}
                catch(NotSupportedException error) {Trace.TraceInformation(error.Message);}
                finally {process.Dispose();}
            }
            return snapshot;
        }
        internal static string ProcessesReport(CancellationToken token) {
            var text=new StringBuilder(DriveSpace());
            var scope=CimV2();
            try {
                ForEachWmi(scope,"SELECT Caption, BuildNumber, LastBootUpTime, FreePhysicalMemory, TotalVisibleMemorySize FROM Win32_OperatingSystem",token,os=>{
                    var boot=WmiDate(os["LastBootUpTime"]);
                    text.AppendLine("Windows: "+os["Caption"]+", сборка "+os["BuildNumber"]+". Последний запуск: "+(boot.HasValue?boot.Value.ToString("g"):"неизвестно"));
                    text.AppendLine("Доступная физическая память: "+Engine.Size(Convert.ToInt64(os["FreePhysicalMemory"],CultureInfo.InvariantCulture)*1024)+
                        " из "+Engine.Size(Convert.ToInt64(os["TotalVisibleMemorySize"],CultureInfo.InvariantCulture)*1024));
                });
            } catch(ManagementException error) {text.AppendLine("Сведения о системе недоступны: "+error.Message.Trim());}
            catch(COMException error) {text.AppendLine("Сведения о системе недоступны: "+Describe(error));}
            try {
                ForEachWmi(scope,"SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name='_Total'",token,cpu=>{
                    text.AppendLine("Нагрузка CPU: "+Convert.ToString(cpu["PercentProcessorTime"],CultureInfo.CurrentCulture)+"%");
                });
            } catch(ManagementException) {text.AppendLine("Счётчик нагрузки CPU недоступен.");}
            catch(COMException) {text.AppendLine("Счётчик нагрузки CPU недоступен.");}
            try {
                bool any=false;
                ForEachWmi(scope,"SELECT DiskReadBytesPersec, DiskWriteBytesPersec, CurrentDiskQueueLength FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk WHERE Name='_Total'",token,disk=>{
                    any=true;
                    text.AppendLine("Диск за секунду: чтение "+Engine.Size(Convert.ToInt64(disk["DiskReadBytesPersec"],CultureInfo.InvariantCulture))+
                        ", запись "+Engine.Size(Convert.ToInt64(disk["DiskWriteBytesPersec"],CultureInfo.InvariantCulture))+
                        ", запросов в очереди "+Convert.ToString(disk["CurrentDiskQueueLength"],CultureInfo.CurrentCulture)+".");
                });
                if(!any)text.AppendLine("Счётчики нагрузки диска недоступны.");
            } catch(ManagementException) {text.AppendLine("Счётчики нагрузки диска недоступны.");}
            catch(COMException) {text.AppendLine("Счётчики нагрузки диска недоступны.");}
            var before=ProcessSnapshot();
            var clock=Stopwatch.StartNew();
            if(token.WaitHandle.WaitOne(850))token.ThrowIfCancellationRequested();
            var after=ProcessSnapshot();
            double capacity=Math.Max(0.001,clock.Elapsed.TotalSeconds*Environment.ProcessorCount);
            var samples=after.Where(pair=>before.ContainsKey(pair.Key)).Select(pair=>new ProcessSample{Name=pair.Value.Name,Id=pair.Value.Id,
                Memory=pair.Value.Memory,Cpu=Math.Max(0,(pair.Value.Cpu-before[pair.Key].Cpu)/capacity)}).ToList();
            if(samples.Count==0)text.AppendLine("Список нагрузок процессов недоступен.");
            else {
                text.AppendLine().AppendLine("Наиболее активные доступные процессы за короткий замер:");
                text.Append(Table(samples.OrderByDescending(s=>s.Cpu).Take(5).Select(s=>new[]{s.Name,s.Id.ToString(CultureInfo.InvariantCulture),
                    s.Cpu.ToString("P1"),Engine.Size(s.Memory)}).ToList(),"Процесс","PID","CPU","ОЗУ"));
                text.AppendLine().AppendLine("Пять доступных процессов с наибольшим объёмом ОЗУ:");
                text.Append(Table(samples.OrderByDescending(s=>s.Memory).Take(5).Select(s=>new[]{s.Name,s.Id.ToString(CultureInfo.InvariantCulture),
                    Engine.Size(s.Memory)}).ToList(),"Процесс","PID","Рабочий набор"));
            }
            try {
                var rows=new List<string[]>();
                ForEachWmi(scope,"SELECT Name, Location FROM Win32_StartupCommand",token,item=>{
                    rows.Add(new[]{Convert.ToString(item["Name"],CultureInfo.CurrentCulture),Convert.ToString(item["Location"],CultureInfo.CurrentCulture)});
                });
                text.AppendLine().AppendLine("Обнаруженные элементы автозапуска:");
                text.Append(Table(rows.OrderBy(r=>r[0],StringComparer.CurrentCultureIgnoreCase).ToList(),"Name","Location"));
            } catch(ManagementException error) {text.AppendLine("Сведения об автозапуске недоступны: "+error.Message.Trim());}
            catch(COMException error) {text.AppendLine("Сведения об автозапуске недоступны: "+Describe(error));}
            return text.ToString().TrimEnd();
        }

        // ---------- Report dispatcher (replaces the Engine.ps1 switch) ----------
        internal static readonly string[] ReportNames={"history","space","downloads","large","processes","disks","updates","apps",
            "network","reliability","boot","power","health","health-export"};
        internal Task<DiagnosticReply> Report(string operation,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return Task.Run(async()=>{
                try {
                    string text=await BuildReport(operation,token).ConfigureAwait(false);
                    return String.IsNullOrWhiteSpace(text)?new DiagnosticReply{State=DiagnosticState.NoData,Output=""}:
                        new DiagnosticReply{State=DiagnosticState.Success,Output=text.Trim()};
                } catch(OperationCanceledException) {
                    token.ThrowIfCancellationRequested();
                    return new DiagnosticReply{State=DiagnosticState.Error,Output="Отчёт прерван."};
                } catch(Exception error) {
                    if(IsFatal(error))throw;
                    return new DiagnosticReply{State=DiagnosticState.Error,Output=Describe(error)};
                }
            },token);
        }
        async Task<string> BuildReport(string operation,CancellationToken token) {
            switch(operation) {
                case "health": return (await CollectHealth(token,false).ConfigureAwait(false)).Report;
                case "health-export": return (await CollectHealth(token,true).ConfigureAwait(false)).Report;
                case "history": return CleanupHistory(local,token);
                case "space": return SpaceHistoryReport(token);
                case "downloads": return DownloadUsage(DownloadsFolder(),token);
                case "large": return LargeFiles(SearchFolders(),token);
                case "processes": return ProcessesReport(token);
                case "disks": return DriveHealth(token);
                case "updates": return UpdateHistoryReport(token);
                case "apps": return InstalledApps(token);
                case "network": return NetworkReport(token);
                case "reliability": return ReliabilityReport(token);
                case "boot": return BootHistory(token);
                case "power": return PowerReport(token);
                default: throw new ArgumentException("Неизвестная операция.");
            }
        }
    }
}
