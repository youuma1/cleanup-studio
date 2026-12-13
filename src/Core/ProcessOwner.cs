using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    internal static class ProcessOwner {
        [DllImport("advapi32.dll",SetLastError=true)]
        static extern bool OpenProcessToken(IntPtr process,uint access,out SafeAccessTokenHandle token);
        delegate bool EnumWindowsProc(IntPtr hwnd,IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback,IntPtr data);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder title,int size);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);

        const int RmErrorMoreData=234;
        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct RM_PROCESS_INFO {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]
            public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]
            public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bRestartable;
        }
        [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]
        static extern int RmStartSession(out uint pSessionHandle,int dwSessionFlags,StringBuilder strSessionKey);
        [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]
        static extern int RmRegisterResources(uint pSessionHandle,uint nFiles,string[] rgsFileNames,
            uint nApplications,IntPtr rgApplications,uint nServices,string[] rgsServiceNames);
        [DllImport("rstrtmgr.dll",CharSet=CharSet.Unicode)]
        static extern int RmGetList(uint dwSessionHandle,out uint pnProcInfoNeeded,ref uint pnProcInfo,
            [In,Out] RM_PROCESS_INFO[] rgAffectedApps,ref uint lpdwRebootReasons);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint pSessionHandle);

        internal static bool IsLockError(Exception error) {
            if(error==null)return false;
            var current=error;
            while(current!=null) {
                var win=current as Win32Exception;
                if(win!=null && (win.NativeErrorCode==32 || win.NativeErrorCode==33))return true;
                if(((uint)current.HResult>>16)==0x8007) {
                    int code=current.HResult & 0xffff;
                    if(code==32 || code==33)return true;
                }
                current=current.InnerException;
            }
            return false;
        }

        internal record Owner(int Pid,long Start,string Name,string Exe,bool Allowed);
        [DllImport("kernel32.dll")] static extern bool IsProcessCritical(IntPtr process,out bool critical);
        internal static bool CanClose(Process p)=>p.Id>4 && p.Id!=Environment.ProcessId && p.SessionId!=0 &&
            IsProcessCritical(p.Handle,out bool critical)&&!critical&&p.MainWindowHandle!=IntPtr.Zero;
        internal static void Close(string path,Owner owner){
            using var p=Process.GetProcessById(owner.Pid);
            if(!owner.Allowed||p.StartTime.ToFileTime()!=owner.Start||!Array.Exists(Owners(path),x=>x==owner)||
                !CanClose(p)||!p.CloseMainWindow())throw new InvalidOperationException();
        }
        internal static string[] FindLockingProcesses(string path,int maxCount=3){
            try{return Array.ConvertAll(Owners(path,maxCount),x=>x.Name+" (PID "+x.Pid+")");}
            catch(System.IO.IOException){return [];}
        }
        internal static Owner[] Owners(string path,int maxCount=1000) {
            if(String.IsNullOrWhiteSpace(path) || maxCount<=0)throw new System.IO.IOException();
            string target=FileGuard.StripExtendedPrefix(path);
            uint handle=0;
            var key=new StringBuilder(64);
            try {
                if(RmStartSession(out handle,0,key)!=0)throw new System.IO.IOException();
            } catch(DllNotFoundException) {throw new System.IO.IOException();}
            catch(EntryPointNotFoundException) {throw new System.IO.IOException();}
            try {
                if(RmRegisterResources(handle,1,new[]{target},0,IntPtr.Zero,0,null)!=0)throw new System.IO.IOException();
                uint needed=0;
                uint count=0;
                uint reasons=0;
                int status=RmGetList(handle,out needed,ref count,null,ref reasons);
                RM_PROCESS_INFO[] infos=null;
                int attempts=0;
                while(status==RmErrorMoreData && needed>0 && attempts++<3) {
                    count=needed;
                    infos=new RM_PROCESS_INFO[count];
                    status=RmGetList(handle,out needed,ref count,infos,ref reasons);
                }
                if(status==0 && count==0)return []; if(status!=0||infos==null)throw new System.IO.IOException();
                var result=new List<Owner>();
                var seen=new HashSet<int>();
                for(int i=0;i<count && i<infos.Length && result.Count<maxCount;i++) {
                    int pid=infos[i].Process.dwProcessId;
                    if(pid<=0 || !seen.Add(pid))continue;
                    string name=ResolveProcessDisplayName(pid,infos[i].strAppName,infos[i].strServiceShortName);
                    var t=infos[i].Process.ProcessStartTime;
                    long start=((long)t.dwHighDateTime<<32)|(uint)t.dwLowDateTime;
                    string exe=null;
                    bool allowed=false;
                    try{
                        using var process=Process.GetProcessById(pid);
                        using var identity=WindowsIdentity.GetCurrent();
                        exe=process.MainModule.FileName;
                        allowed=infos[i].ApplicationType is 1 or 2 && String.IsNullOrEmpty(infos[i].strServiceShortName)
                            && !exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase)
                            && process.StartTime.ToFileTime()==start && Matches(process,identity.User)
                            && CanClose(process);
                    }catch(Exception){allowed=false;}
                    result.Add(new(pid,start,name,exe,allowed));
                }
                return result.ToArray();
            } catch(Win32Exception) {throw new System.IO.IOException();}
            catch(InvalidOperationException) {throw new System.IO.IOException();}
            finally {
                try {RmEndSession(handle);} catch {}
            }
        }

        static string ResolveProcessDisplayName(int pid,string appName,string serviceName) {
            try {
                using(var process=Process.GetProcessById(pid)) {
                    if(!String.IsNullOrWhiteSpace(process.ProcessName))return process.ProcessName+".exe";
                }
            } catch(ArgumentException) {}
            catch(InvalidOperationException) {}
            catch(Win32Exception) {}
            if(!String.IsNullOrWhiteSpace(appName))return appName.Trim();
            if(!String.IsNullOrWhiteSpace(serviceName))return serviceName.Trim();
            return "process";
        }

        internal static string FormatLockReason(string path,int maxCount=3) {
            var owners=FindLockingProcesses(path,maxCount);
            return owners.Length==0?null:"Занят процессом: "+String.Join(", ",owners);
        }

        internal static bool Matches(Process process,SecurityIdentifier owner) {
            SafeAccessTokenHandle token;
            bool opened=OpenProcessToken(process.Handle,8,out token);
            using(token) {
                if(!opened)return false;
                using(var identity=new WindowsIdentity(token.DangerousGetHandle()))return owner.Equals(identity.User);
            }
        }
        internal static bool IsSharedHost(string name) {
            return String.Equals(name,"ApplicationFrameHost",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name,"ApplicationFrameHost.exe",StringComparison.OrdinalIgnoreCase);
        }
        internal static IntPtr SelectWindow(IntPtr main,Func<IntPtr,bool> suitable,Func<IntPtr> fallback) {
            return main!=IntPtr.Zero && suitable(main)?main:fallback();
        }
        static bool BelongsTo(IntPtr window,int pid) {
            uint owner;
            return GetWindowThreadProcessId(window,out owner)!=0 && owner==(uint)pid;
        }
        static string WindowTitle(IntPtr hwnd) {
            var title=new StringBuilder(1024);
            return GetWindowText(hwnd,title,title.Capacity)>0?title.ToString():"";
        }
        static IntPtr FindWindow(Process process,IntPtr excluded=default(IntPtr)) {
            int pid=process.Id;
            Func<IntPtr,bool> suitable=w=>w!=excluded && BelongsTo(w,pid) && IsWindowVisible(w) &&
                GetWindow(w,4)==IntPtr.Zero && WindowTitle(w).Length!=0;
            return SelectWindow(process.MainWindowHandle,suitable,()=>{
                IntPtr found=IntPtr.Zero;
                EnumWindows((window,data)=>{
                    if(!suitable(window))return true;
                    found=window;
                    return false;
                },IntPtr.Zero);
                return found;
            });
        }
        static int SendClose(Process process,IntPtr window,out bool sent) {
            sent=false;
            if(window==IntPtr.Zero || !BelongsTo(window,process.Id) || process.HasExited)return 1400;
            sent=PostMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero);
            return sent?0:Marshal.GetLastWin32Error();
        }
        internal static string CloseStatus(bool sent,bool exited,int error) {
            if(exited)return (sent?"Запрос отправлен. ":"")+"Процесс завершился.";
            if(sent)return "Запрос отправлен. Процесс остался активен: возможно, он в трее или ждёт подтверждения сохранения.";
            if(error==5)return "Доступ запрещён (Win32 5, возможна блокировка UIPI). Закройте приложение вручную.";
            return error!=0?"Запрос отклонён (Win32 "+error+").":"Видимое окно не найдено. Закройте приложение через трей или его меню.";
        }
        sealed class Attempt {
            internal Process Process;
            internal string Label,Status;
            internal bool Sent,Exited;
        }
        internal static string[] RequestClose(string[] names,CancellationToken cancel) {
            var attempts=new List<Attempt>();
            var processes=new List<Process[]>();
            try {
                using(var current=Process.GetCurrentProcess())
                using(var identity=WindowsIdentity.GetCurrent()) {
                    foreach(string name in names) {
                        cancel.ThrowIfCancellationRequested();
                        var matches=Process.GetProcessesByName(name);
                        processes.Add(matches);
                        foreach(var process in matches) {
                            cancel.ThrowIfCancellationRequested();
                            if(process.Id==current.Id)continue;
                            Attempt attempt=null;
                            try {
                                if(process.HasExited || process.SessionId!=current.SessionId)continue;
                                attempt=new Attempt{Process=process,Label=name+" · PID "+process.Id};
                                if(!Matches(process,identity.User))continue;
                                attempts.Add(attempt);
                                if(IsSharedHost(process.ProcessName)) {
                                    attempt.Status="Общий хост UWP. Закройте нужное приложение вручную.";
                                    continue;
                                }
                                var window=FindWindow(process);
                                string title=window==IntPtr.Zero?"":WindowTitle(window);
                                if(window!=IntPtr.Zero) {
                                    int error=SendClose(process,window,out attempt.Sent);
                                    if(error==1400) {
                                        var fallback=FindWindow(process,window);
                                        if(fallback!=IntPtr.Zero) {
                                            title=WindowTitle(fallback);
                                            error=SendClose(process,fallback,out attempt.Sent);
                                        }
                                    }
                                    if(!attempt.Sent)attempt.Status=CloseStatus(false,false,error);
                                }
                                attempt.Label+=title.Length==0?" · без видимого окна":" · «"+title+"»";
                            } catch(Win32Exception error) {
                                if(attempt!=null) {
                                    attempt.Status=CloseStatus(false,false,error.NativeErrorCode);
                                    if(!attempts.Contains(attempt))attempts.Add(attempt);
                                }
                            } catch(InvalidOperationException) {
                                if(attempt!=null && attempts.Contains(attempt))attempt.Status="Процесс больше недоступен.";
                            }
                        }
                    }
                }
                var watch=Stopwatch.StartNew();
                foreach(var attempt in attempts) {
                    if(!attempt.Sent)continue;
                    try {
                        while(!(attempt.Exited=attempt.Process.HasExited) && watch.ElapsedMilliseconds<3500) {
                            cancel.ThrowIfCancellationRequested();
                            if(attempt.Process.WaitForExit(100)){attempt.Exited=true;break;}
                        }
                    } catch(Win32Exception error) {
                        attempt.Status="Запрос отправлен. Не удалось подтвердить выход (Win32 "+error.NativeErrorCode+").";
                    } catch(InvalidOperationException) {
                        attempt.Status="Запрос отправлен. Процесс больше недоступен.";
                    }
                }
                return attempts.ConvertAll(a=>a.Label+": "+(a.Status??CloseStatus(a.Sent,a.Exited,0))).ToArray();
            } finally {
                foreach(var batch in processes)
                    foreach(var process in batch)process.Dispose();
            }
        }
    }
    internal sealed class ChildProcessJob : IDisposable {
        const uint LimitKillOnJobClose=0x00002000;
        const int ExtendedLimitInformation=9;
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters {
            public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount;
            public ulong ReadTransferCount,WriteTransferCount,OtherTransferCount;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimitInformation {
            public long PerProcessUserTimeLimit,PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass,SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimitInformationStruct {
            public BasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr CreateJobObject(IntPtr attributes,string name);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetInformationJobObject(IntPtr job,int infoType,ref ExtendedLimitInformationStruct info,uint length);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool CloseHandle(IntPtr handle);

        IntPtr handle;
        ChildProcessJob(IntPtr handle) {this.handle=handle;}
        internal static ChildProcessJob Attach(Process process) {
            if(process==null)return null;
            IntPtr job=CreateJobObject(IntPtr.Zero,null);
            if(job==IntPtr.Zero)return null;
            try {
                var info=new ExtendedLimitInformationStruct();
                info.BasicLimitInformation.LimitFlags=LimitKillOnJobClose;
                uint size=(uint)Marshal.SizeOf(typeof(ExtendedLimitInformationStruct));
                if(!SetInformationJobObject(job,ExtendedLimitInformation,ref info,size) ||
                    !AssignProcessToJobObject(job,process.Handle)) {
                    CloseHandle(job);
                    return null;
                }
                return new ChildProcessJob(job);
            } catch(Win32Exception) {
                CloseHandle(job);
                return null;
            } catch(InvalidOperationException) {
                CloseHandle(job);
                return null;
            }
        }
        public void Dispose() {
            var current=Interlocked.Exchange(ref handle,IntPtr.Zero);
            if(current!=IntPtr.Zero)CloseHandle(current);
        }
    }
}
