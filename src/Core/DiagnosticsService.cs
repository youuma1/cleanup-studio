using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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
            "apps"=>"ms-settings:appsfeatures",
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
        [StructLayout(LayoutKind.Sequential,Size=8)]
        struct SYSTEM_CODEINTEGRITY_INFORMATION {
            internal uint Length;
            internal uint CodeIntegrityOptions;
        }
        // Natural 8-byte alignment (matches winternl.h on x64 and ARM64).
        [StructLayout(LayoutKind.Sequential,Size=16)]
        struct SYSTEM_ISOLATED_USER_MODE_INFORMATION {
            internal byte Flags0;
            internal byte Flags1;
            internal ushort Spare0;
            internal uint Spare1;
            internal ulong Spare2;
        }
        [DllImport("ntdll.dll",ExactSpelling=true)]
        static extern int NtQuerySystemInformation(int infoClass,ref SYSTEM_CODEINTEGRITY_INFORMATION info,uint length,out uint returnLength);
        [DllImport("ntdll.dll",ExactSpelling=true)]
        static extern int NtQuerySystemInformation(int infoClass,ref SYSTEM_ISOLATED_USER_MODE_INFORMATION info,uint length,out uint returnLength);
        [DllImport("ntdll.dll",ExactSpelling=true)]
        static extern int NtQuerySystemInformation(int infoClass,ulong[] buffer,uint length,out uint returnLength);

        internal static int CodeIntegrityStructSize=>Marshal.SizeOf<SYSTEM_CODEINTEGRITY_INFORMATION>();
        internal static int IsolatedUserModeStructSize=>Marshal.SizeOf<SYSTEM_ISOLATED_USER_MODE_INFORMATION>();

        static bool TryQueryIsolatedUserMode(out byte flags) {
            flags=0;
            var info=new SYSTEM_ISOLATED_USER_MODE_INFORMATION();
            uint expected=(uint)Marshal.SizeOf<SYSTEM_ISOLATED_USER_MODE_INFORMATION>();
            int status=NtQuerySystemInformation(0xA5,ref info,expected,out uint retLen);
            if(status==0 && retLen>=2) {
                flags=info.Flags0;
                return true;
            }
            // Tolerate future Windows builds that expand the struct while keeping 8-byte alignment.
            if(status==unchecked((int)0xC0000004) && retLen is >=16 and <=256) {
                ulong[] grown=new ulong[(retLen+7)/8];
                uint bytes=(uint)(grown.Length*sizeof(ulong));
                if(NtQuerySystemInformation(0xA5,grown,bytes,out uint grownLen)==0 && grownLen>=2) {
                    flags=(byte)(grown[0]&0xFF);
                    return true;
                }
            }
            return false;
        }

        internal static (string vbs,string integrity) Security(object state,object running)=>(
            state switch {0u=>"Disabled",1u=>"Configured but inactive",2u=>"Enabled",_=>"Unknown"},
            running switch {uint[] ids=>Flag(ids.Contains(2u)),ushort[] ids=>Flag(ids.Contains((ushort)2)),_=>"Unknown"});

        internal static (string vbs,string integrity) SecurityFromKernel(bool iumOk,byte iumFlags,bool ciOk,uint ciOptions,object vbsConfig){
            bool hvciFromCi=ciOk&&(ciOptions&0x0400u)!=0; // CODEINTEGRITY_OPTION_HVCI_KMCI_ENABLED
            string vbs;
            if(iumOk&&(iumFlags&0x01)!=0)vbs="Enabled"; // SecureKernelRunning
            else if(iumOk){
                vbs=vbsConfig is 1 or 1u?"Configured but inactive":"Disabled";
            }else{
                vbs="Unknown";
            }
            string integrity=iumOk?Flag((iumFlags&0x02)!=0||hvciFromCi):ciOk?Flag(hvciFromCi):"Unknown";
            return (vbs,integrity);
        }

        internal static Item[] Check(){
            static string Probe(Func<string> read){try{return read();}catch{return "Unknown";}}
            var mode=Probe(()=>Setting(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar","AutoGameModeEnabled",null),false));
            var gpu=Probe(()=>Setting(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers","HwSchMode",null),true));
            string vbs="Unknown",integrity="Unknown";
            try{
                bool iumOk=TryQueryIsolatedUserMode(out byte iumFlags);
                uint ciSize=(uint)Marshal.SizeOf<SYSTEM_CODEINTEGRITY_INFORMATION>();
                var ci=new SYSTEM_CODEINTEGRITY_INFORMATION{Length=ciSize};
                bool ciOk=NtQuerySystemInformation(0x67,ref ci,ciSize,out uint ciLen)==0 && ciLen>=ciSize && ci.Length>=ciSize;
                object vbsConfig=null;
                if(iumOk&&(iumFlags&0x01)==0){
                    try{vbsConfig=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard","EnableVirtualizationBasedSecurity",null);}
                    catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException){ System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                }
                (vbs,integrity)=SecurityFromKernel(iumOk,iumFlags,ciOk,ci.CodeIntegrityOptions,vbsConfig);
            }catch(Exception e) when(e is COMException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException or DllNotFoundException or EntryPointNotFoundException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            int? count=null;
            try{count=new StartupManager().LoadAll().Count(x=>x.Enabled);}
            catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException){ System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            return [new("mode","Game Mode",mode),new("gpu","HAGS",gpu),new("power","Power plan",Probe(Power)),
                new("security","VBS",vbs),new("security","Memory integrity",integrity),new("startup","Startup","Unknown",count)];
        }
    }

    internal sealed class SpaceSample {
        internal DateTime Date;
        internal long Free;
    }

    internal sealed class SpaceHistory {
        internal readonly List<SpaceSample> Samples=new List<SpaceSample>();
        internal int Rejected;
    }

    internal static class DiagnosticsService {
        internal static T RunSta<T>(Func<T> work,TimeSpan timeout,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            T result=default(T);
            Exception failure=null;
            var thread=new Thread(()=>{
                try {result=work();}
                catch(Exception error) {failure=error;}
            }){IsBackground=true,Name="CleanupStudio STA"};
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var clock=Stopwatch.StartNew();
            while(!thread.Join(50)) {
                token.ThrowIfCancellationRequested();
                if(clock.Elapsed>timeout)throw new System.TimeoutException("STA operation timed out.");
            }
            if(failure!=null)ExceptionDispatchInfo.Capture(failure).Throw();
            return result;
        }

        // ---------- Space snapshots (FileGuard-only storage) ----------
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
                } catch(Exception ex) when(Recoverable(ex)) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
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
                            using(var handle=FileGuard.CreateExclusiveNewFile(temporary))
                            using(var stream=new FileStream(handle,FileAccess.Write,128)) {
                                stream.Write(data,0,data.Length);
                                stream.Flush(true);
                            }
                            try {FileGuard.PublishSettingsFile(temporary,path,null);}
                            catch(IOException) {
                                if(FileGuard.PathExists(path))return false;
                                throw;
                            }
                            return true;
                        } finally {
                            if(FileGuard.PathExists(temporary))try {FileGuard.RemoveFileSafe(temporary);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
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
        static bool UsableFolder(string folder,bool requireStrictAcl,ref int rejected) {
            try {
                if(requireStrictAcl)FileGuard.ValidateSettingsDirectory(folder);
                else using(FileGuard.HoldDirectory(folder)) {}
                return true;
            } catch(Exception error) {
                if(!Recoverable(error))throw;
                if(Missing(error))return false;
                rejected++;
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
                if(UsableFolder(candidate,entry.Item2,ref history.Rejected))folders.Add(Tuple.Create(candidate,entry.Item2));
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
    }
}
