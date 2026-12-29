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
                var currentUser=FileGuard.CurrentUser();
                string windowsPrefix=Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\";
                for(int i=0;i<count && i<infos.Length && result.Count<maxCount;i++) {
                    int pid=infos[i].Process.dwProcessId;
                    if(pid<=0 || !seen.Add(pid))continue;
                    var t=infos[i].Process.ProcessStartTime;
                    long start=((long)t.dwHighDateTime<<32)|(uint)t.dwLowDateTime;
                    string name=FallbackProcessDisplayName(infos[i].strAppName,infos[i].strServiceShortName);
                    string exe=null;
                    bool allowed=false;
                    try{
                        using var process=Process.GetProcessById(pid);
                        if(!String.IsNullOrWhiteSpace(process.ProcessName))name=process.ProcessName+".exe";
                        exe=process.MainModule?.FileName;
                        allowed=!String.IsNullOrEmpty(exe)
                            && infos[i].ApplicationType is 1 or 2 && String.IsNullOrEmpty(infos[i].strServiceShortName)
                            && !exe.StartsWith(windowsPrefix,StringComparison.OrdinalIgnoreCase)
                            && process.StartTime.ToFileTime()==start && Matches(process,currentUser)
                            && CanClose(process);
                    }catch(Exception){allowed=false;}
                    result.Add(new(pid,start,name,exe,allowed));
                }
                return result.ToArray();
            } catch(Win32Exception) {throw new System.IO.IOException();}
            catch(InvalidOperationException) {throw new System.IO.IOException();}
            finally {
                _=RmEndSession(handle);
            }
        }

        static string FallbackProcessDisplayName(string appName,string serviceName) {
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
                uint size=(uint)Marshal.SizeOf<ExtendedLimitInformationStruct>();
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
        ~ChildProcessJob() { Dispose(); }
        public void Dispose() {
            var current=Interlocked.Exchange(ref handle,IntPtr.Zero);
            if(current!=IntPtr.Zero)CloseHandle(current);
            GC.SuppressFinalize(this);
        }
    }
}
