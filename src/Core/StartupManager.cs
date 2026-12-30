using System.Diagnostics;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32;

namespace CleanupStudio {
    internal enum StartupSource {
        HkcuRun,
        HklmRun,
        HklmRun32,
        UserStartupFolder,
        CommonStartupFolder,
        HkcuRunOnce,
        HklmRunOnce,
        ScheduledTask,
        BrowserExtension,
        ShellExtension
    }

    internal sealed class StartupItem {
        internal string Name {get;set;}
        internal string ApprovedValueName {get;set;}
        internal StartupSource Source {get;set;}
        internal string Location {get;set;}
        internal string Command {get;set;}
        internal string ExecutablePath {get;set;}
        internal string ResolvedPath {get;set;}
        internal string Publisher {get;set;}
        internal string SignatureStatus {get;set;}="unchecked";
        internal string ImpactHeuristic {get;set;}="";
        internal string[] PermissionTags {get;set;}=[];
        internal string PermissionRisk {get;set;}="";
        internal bool Enabled {get;set;}
        internal bool FileExists {get;set;}
        internal bool RequiresAdmin {get;set;}
        internal bool IsCritical {get;set;}
        internal bool IsUserTask {get;set;}
        internal string TaskXmlPath {get;set;}
        internal string CriticalReason {get;set;}
        internal bool CanToggle=>Source is StartupSource.HkcuRun or StartupSource.HklmRun or StartupSource.HklmRun32
            or StartupSource.UserStartupFolder or StartupSource.CommonStartupFolder ||
            (Source==StartupSource.ScheduledTask && IsUserTask && !IsCritical);
        internal bool IsMicrosoft=>
            (string.Equals(SignatureStatus,"signed",StringComparison.Ordinal) &&
             !string.IsNullOrEmpty(Publisher) &&
             Publisher.Contains("Microsoft",StringComparison.OrdinalIgnoreCase)) ||
            (Source==StartupSource.ScheduledTask &&
             !string.IsNullOrEmpty(Location) &&
             Location.StartsWith(@"\Microsoft\Windows\",StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class StartupSourceConfig {
        internal RegistryHive Hive;
        internal RegistryView View;
        internal string RunSubKey;
        internal string ApprovedSubKey;
        internal RegistryView ApprovedView;
        internal string FolderPath;
        internal string TasksRootPath;
        internal string BrowserKind;
        internal string BrowserRootPath;
        internal bool InspectShellExtensions;
        internal StartupSource Source;
        internal bool RequiresAdmin;
    }

    internal sealed class StartupManager {
        const string RunKeyPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunOnceKeyPath=@"Software\Microsoft\Windows\CurrentVersion\RunOnce";
        const string ApprovedRunPath=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const string ApprovedRun32Path=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
        const string ApprovedFolderPath=@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

        static readonly string[] KnownExtensions=new[]{
            ".exe",".com",".bat",".cmd",".lnk",".msc",".vbs",".vbe",".js",".jse",".ps1",".scr",".dll",".cpl",".msi"
        };

        static readonly HashSet<string> ShellInterpreters=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "cmd.exe","powershell.exe","pwsh.exe","wscript.exe","cscript.exe","mshta.exe","rundll32.exe","regsvr32.exe"
        };

        readonly StartupSourceConfig[] configs;
        readonly Func<bool> elevationCheck;

        internal StartupManager() : this(BuildDefaultConfigs(),IsCurrentProcessElevated) {}

        internal StartupManager(StartupSourceConfig[] customConfigs,Func<bool> customElevationCheck) {
            configs=customConfigs??[];
            elevationCheck=customElevationCheck??IsCurrentProcessElevated;
        }

        internal static bool IsCurrentProcessElevated() {
            try {
                using(var identity=WindowsIdentity.GetCurrent()) {
                    return identity!=null && new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            } catch {
                return false;
            }
        }

        internal static StartupSourceConfig[] BuildDefaultConfigs() {
            var nativeView=Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Default;
            var list=new List<StartupSourceConfig>();
            list.Add(new StartupSourceConfig {
                Hive=RegistryHive.CurrentUser,
                View=nativeView,
                RunSubKey=RunKeyPath,
                ApprovedSubKey=ApprovedRunPath,
                ApprovedView=nativeView,
                Source=StartupSource.HkcuRun,
                RequiresAdmin=false
            });
            list.Add(new StartupSourceConfig {
                Hive=RegistryHive.LocalMachine,
                View=nativeView,
                RunSubKey=RunKeyPath,
                ApprovedSubKey=ApprovedRunPath,
                ApprovedView=nativeView,
                Source=StartupSource.HklmRun,
                RequiresAdmin=true
            });
            if(Environment.Is64BitOperatingSystem) {
                list.Add(new StartupSourceConfig {
                    Hive=RegistryHive.LocalMachine,
                    View=RegistryView.Registry32,
                    RunSubKey=RunKeyPath,
                    ApprovedSubKey=ApprovedRun32Path,
                    ApprovedView=RegistryView.Registry64,
                    Source=StartupSource.HklmRun32,
                    RequiresAdmin=true
                });
            }
            string userStartup=Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if(!String.IsNullOrEmpty(userStartup)) {
                list.Add(new StartupSourceConfig {
                    Hive=RegistryHive.CurrentUser,
                    View=nativeView,
                    ApprovedSubKey=ApprovedFolderPath,
                    ApprovedView=nativeView,
                    FolderPath=userStartup,
                    Source=StartupSource.UserStartupFolder,
                    RequiresAdmin=false
                });
            }
            string commonStartup=Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
            if(!String.IsNullOrEmpty(commonStartup)) {
                list.Add(new StartupSourceConfig {
                    Hive=RegistryHive.LocalMachine,
                    View=nativeView,
                    ApprovedSubKey=ApprovedFolderPath,
                    ApprovedView=nativeView,
                    FolderPath=commonStartup,
                    Source=StartupSource.CommonStartupFolder,
                    RequiresAdmin=true
                });
            }
            list.Add(new StartupSourceConfig {
                Hive=RegistryHive.CurrentUser,
                View=nativeView,
                RunSubKey=RunOnceKeyPath,
                Source=StartupSource.HkcuRunOnce,
                RequiresAdmin=false
            });
            list.Add(new StartupSourceConfig {
                Hive=RegistryHive.LocalMachine,
                View=nativeView,
                RunSubKey=RunOnceKeyPath,
                Source=StartupSource.HklmRunOnce,
                RequiresAdmin=true
            });
            string tasksRoot=Path.Combine(Environment.SystemDirectory,"Tasks");
            if(!String.IsNullOrEmpty(tasksRoot)) {
                list.Add(new StartupSourceConfig {
                    TasksRootPath=tasksRoot,
                    Source=StartupSource.ScheduledTask,
                    RequiresAdmin=true
                });
            }
            string localAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if(!String.IsNullOrEmpty(localAppData)) {
                list.Add(new StartupSourceConfig {
                    BrowserKind="Chrome",
                    BrowserRootPath=Path.Combine(localAppData,"Google","Chrome","User Data"),
                    Source=StartupSource.BrowserExtension,
                    RequiresAdmin=false
                });
                list.Add(new StartupSourceConfig {
                    BrowserKind="Edge",
                    BrowserRootPath=Path.Combine(localAppData,"Microsoft","Edge","User Data"),
                    Source=StartupSource.BrowserExtension,
                    RequiresAdmin=false
                });
            }
            if(!String.IsNullOrEmpty(appData)) {
                list.Add(new StartupSourceConfig {
                    BrowserKind="Firefox",
                    BrowserRootPath=Path.Combine(appData,"Mozilla","Firefox","Profiles"),
                    Source=StartupSource.BrowserExtension,
                    RequiresAdmin=false
                });
            }
            list.Add(new StartupSourceConfig {
                InspectShellExtensions=true,
                Source=StartupSource.ShellExtension,
                RequiresAdmin=false
            });
            return list.ToArray();
        }

        // Windows StartupApproved binary value: missing or even first byte (e.g. 0x02, 0x06) => enabled;
        // odd first byte (e.g. 0x03, 0x07) => disabled.
        internal static bool IsApprovedEnabled(byte[] raw) {
            if(raw==null || raw.Length==0)return true;
            return (raw[0] & 1)==0;
        }

        // Builds a 12-byte StartupApproved value:
        // byte 0: 0x02 (enabled) or 0x03 (disabled), bytes 1..3: 0x00,
        // bytes 4..11: 0x00 when enabled, or 64-bit little-endian FILETIME when disabled.
        internal static byte[] BuildApprovedBytes(bool enabled,DateTime utcNow) {
            var data=new byte[12];
            data[0]=enabled?(byte)0x02:(byte)0x03;
            if(!enabled) {
                DateTime utc=utcNow.Kind==DateTimeKind.Local
                    ?utcNow.ToUniversalTime()
                    :DateTime.SpecifyKind(utcNow,DateTimeKind.Utc);
                long fileTime=utc.Year>=1601?utc.ToFileTimeUtc():0L;
                for(int i=0;i<8;i++) {
                    data[4+i]=(byte)((fileTime >> (i*8)) & 0xFF);
                }
            }
            return data;
        }

        internal static string ExtractExecutablePath(string command) {
            if(String.IsNullOrWhiteSpace(command))return "";
            string trimmed=command.Trim();
            if(trimmed[0]=='"') {
                int closing=trimmed.IndexOf('"',1);
                if(closing>1) {
                    string quoted=trimmed.Substring(1,closing-1).Trim();
                    return ExpandEnvSafe(quoted);
                }
                trimmed=trimmed.Substring(1).Trim();
            }

            string expanded=ExpandEnvSafe(trimmed);
            if(String.IsNullOrWhiteSpace(expanded))return "";

            // Bare interpreters may be followed by a script or DLL with its own extension.
            int space=expanded.AsSpan().IndexOfAny(' ','\t');
            string token=space>0?expanded[..space]:expanded;
            if(ShellInterpreters.Contains(token)||ShellInterpreters.Contains(token+".exe"))return token;

            // Look for a known executable/shortcut extension followed by end of string or whitespace.
            string foundByExt=MatchByKnownExtension(expanded);
            if(!String.IsNullOrEmpty(foundByExt))return foundByExt;

            // If the whole string has no argument switches and looks like a file path (e.g., .lnk with spaces), keep it intact.
            if(!expanded.Contains('\t',StringComparison.Ordinal) && Path.IsPathRooted(expanded)) {
                string fullCandidate=expanded.Trim('"');
                if(FileExistsSafe(fullCandidate))return fullCandidate;
            }

            // Fallback: take first whitespace-delimited token.
            return token.Trim('"');
        }

        static string MatchByKnownExtension(string expanded) {
            int earliestEnd=-1;
            int existingEnd=-1;
            for(int i=0;i<KnownExtensions.Length;i++) {
                string ext=KnownExtensions[i];
                int searchFrom=0;
                while(searchFrom<expanded.Length) {
                    int pos=expanded.IndexOf(ext,searchFrom,StringComparison.OrdinalIgnoreCase);
                    if(pos<0)break;
                    int end=pos+ext.Length;
                    bool boundary=end==expanded.Length || expanded[end]==' ' || expanded[end]=='\t' || expanded[end]=='"' || expanded[end]==',';
                    if(boundary) {
                        if(earliestEnd<0 || end<earliestEnd)earliestEnd=end;
                        string candidate=expanded.Substring(0,end).Trim().Trim('"');
                        if(Path.IsPathRooted(candidate) && FileExistsSafe(candidate) && (existingEnd<0 || end>existingEnd))
                            existingEnd=end;
                    }
                    searchFrom=pos+1;
                }
            }
            int chosen=existingEnd>0?existingEnd:earliestEnd;
            if(chosen>0)return expanded.Substring(0,chosen).Trim().Trim('"');
            return null;
        }

        static string ExpandEnvSafe(string value) {
            if(String.IsNullOrEmpty(value))return "";
            try {return Environment.ExpandEnvironmentVariables(value).Trim();}
            catch {return value.Trim();}
        }

        internal static bool TryResolveTarget(string executablePath,out string resolvedPath) {
            resolvedPath=executablePath??"";
            if(String.IsNullOrWhiteSpace(executablePath))return false;
            string cleaned=executablePath.Trim().Trim('"');
            if(cleaned.Length==0)return false;

            if(cleaned.Contains('\\') || cleaned.Contains('/') || (cleaned.Length>=2 && cleaned[1]==':')) {
                if(FileExistsSafe(cleaned)) {
                    resolvedPath=cleaned;
                    return true;
                }
                if(!Path.HasExtension(cleaned) && FileExistsSafe(cleaned+".exe")) {
                    resolvedPath=cleaned+".exe";
                    return true;
                }
                resolvedPath=cleaned;
                return false;
            }

            // Bare filename (e.g. ctfmon.exe or SecurityHealthSystray.exe): search standard Windows paths without executing anything.
            var probeDirs=new List<string>();
            string sysDir=Environment.SystemDirectory;
            string winDir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(!String.IsNullOrEmpty(sysDir))probeDirs.Add(sysDir);
            if(!String.IsNullOrEmpty(winDir)) {
                probeDirs.Add(winDir);
                probeDirs.Add(Path.Combine(winDir,"SysWOW64"));
            }
            string pathEnv=Environment.GetEnvironmentVariable("PATH");
            if(!String.IsNullOrEmpty(pathEnv)) {
                foreach(string rawDir in pathEnv.Split(';')) {
                    string dir=rawDir==null?"":rawDir.Trim().Trim('"');
                    if(dir.Length>0)probeDirs.Add(dir);
                }
            }

            bool hasExt=Path.HasExtension(cleaned);
            foreach(string dir in probeDirs) {
                try {
                    string candidate=Path.Combine(dir,cleaned);
                    if(FileExistsSafe(candidate)) {
                        resolvedPath=candidate;
                        return true;
                    }
                    if(!hasExt && FileExistsSafe(candidate+".exe")) {
                        resolvedPath=candidate+".exe";
                        return true;
                    }
                } catch(ArgumentException ex){Debug.WriteLine(ex.GetType().Name);}
            }
            resolvedPath=cleaned;
            return false;
        }

        static bool FileExistsSafe(string path) {
            if(String.IsNullOrWhiteSpace(path))return false;
            try {
                if(FileGuard.IsAbsoluteDrivePath(path)) {
                    return File.Exists(FileGuard.NativePath(path));
                }
                return File.Exists(path);
            } catch {
                return false;
            }
        }

        static readonly HashSet<string> KnownSecurityExecutables=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "SecurityHealthSystray.exe","MSASCuiL.exe","MpCmdRun.exe"
        };

        static readonly HashSet<string> KnownDriverExecutables=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "RtkAudUService64.exe","RAVCpl64.exe","RtkNGUI64.exe","igfxTray.exe",
            "igfxHK.exe","igfxEM.exe","SynTPEnh.exe","ETDCtrl.exe","VBoxTray.exe","vmtoolsd.exe"
        };

        internal static bool IsCriticalSystemEntry(string name,string command,string executablePath,out string reason) {
            reason=null;
            string rawExe=(executablePath??"").Trim().Trim('"');
            if(rawExe.Length==0)return false;
            string normalizedExe;
            try {
                string clean=FileGuard.StripExtendedPrefix(rawExe);
                if(!Path.IsPathFullyQualified(clean))return false;
                normalizedExe=Path.GetFullPath(clean);
            } catch(Exception e) when(e is ArgumentException or NotSupportedException or PathTooLongException) {
                return false;
            }
            string exeName;
            try {exeName=Path.GetFileName(normalizedExe);}
            catch(ArgumentException) {return false;}

            // Never mark generic shell/script interpreters as protected system components.
            if(String.IsNullOrEmpty(exeName) || ShellInterpreters.Contains(exeName))return false;

            string winDir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(!String.IsNullOrEmpty(winDir)) {
                string winTemp=Path.Combine(winDir,"Temp")+Path.DirectorySeparatorChar;
                if(normalizedExe.StartsWith(winTemp,StringComparison.OrdinalIgnoreCase))return false;

                string sys32=Path.Combine(winDir,"System32")+Path.DirectorySeparatorChar;
                string sysWow=Path.Combine(winDir,"SysWOW64")+Path.DirectorySeparatorChar;
                if(normalizedExe.StartsWith(sys32,StringComparison.OrdinalIgnoreCase) ||
                    normalizedExe.StartsWith(sysWow,StringComparison.OrdinalIgnoreCase)) {
                    if(KnownSecurityExecutables.Contains(exeName)) {
                        reason="Компонент безопасности Windows";
                        return true;
                    }
                    if(exeName.Equals("ctfmon.exe",StringComparison.OrdinalIgnoreCase)) {
                        reason="Системная служба текстового ввода Windows";
                        return true;
                    }
                    if(KnownDriverExecutables.Contains(exeName)) {
                        reason="Системный драйвер устройства";
                        return true;
                    }
                    reason="Компонент системного каталога Windows";
                    return true;
                }
            }

            foreach(var pf in new[]{
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}) {
                if(String.IsNullOrEmpty(pf))continue;
                string defenderDir=Path.Combine(pf,"Windows Defender")+Path.DirectorySeparatorChar;
                string securityDir=Path.Combine(pf,"Windows Security")+Path.DirectorySeparatorChar;
                string secHealthPrefix=Path.Combine(pf,"WindowsApps","Microsoft.SecHealthUI_");
                if((normalizedExe.StartsWith(defenderDir,StringComparison.OrdinalIgnoreCase) ||
                    normalizedExe.StartsWith(securityDir,StringComparison.OrdinalIgnoreCase) ||
                    normalizedExe.StartsWith(secHealthPrefix,StringComparison.OrdinalIgnoreCase)) &&
                    KnownSecurityExecutables.Contains(exeName)) {
                    reason="Компонент безопасности Windows";
                    return true;
                }
                string pfPrefix=pf.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(normalizedExe.StartsWith(pfPrefix,StringComparison.OrdinalIgnoreCase) &&
                    KnownDriverExecutables.Contains(exeName)) {
                    reason="Системный драйвер устройства";
                    return true;
                }
            }
            return false;
        }

        internal StartupItem[] LoadAll() {
            var items=new List<StartupItem>();
            for(int i=0;i<configs.Length;i++) {
                var cfg=configs[i];
                if(cfg==null)continue;
                if(!String.IsNullOrEmpty(cfg.RunSubKey)) {
                    LoadRegistrySource(cfg,items);
                } else if(!String.IsNullOrEmpty(cfg.FolderPath)) {
                    LoadFolderSource(cfg,items);
                } else if(!String.IsNullOrEmpty(cfg.TasksRootPath)) {
                    LoadScheduledTasksSource(cfg,items);
                } else if(!String.IsNullOrEmpty(cfg.BrowserRootPath)) {
                    LoadBrowserExtensionsSource(cfg,items);
                } else if(cfg.InspectShellExtensions) {
                    LoadShellExtensionsSource(items);
                }
            }

            PopulatePublishers(items);
            for(int i=0;i<items.Count;i++)items[i].ImpactHeuristic=ComputeImpactHeuristic(items[i]);

            return items
                .OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item=>item.Source)
                .ToArray();
        }

        static void PopulatePublishers(List<StartupItem> items) {
            if(items.Count==0)return;
            var uniquePaths=new List<string>();
            var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<items.Count;i++) {
                var item=items[i];
                if(!item.FileExists) {
                    item.SignatureStatus="missing";
                    continue;
                }
                if(String.IsNullOrWhiteSpace(item.ResolvedPath))continue;
                string ext=Path.GetExtension(item.ResolvedPath);
                if(!ext.Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
                   !ext.Equals(".dll",StringComparison.OrdinalIgnoreCase) &&
                   !ext.Equals(".msi",StringComparison.OrdinalIgnoreCase) &&
                   !ext.Equals(".ps1",StringComparison.OrdinalIgnoreCase))continue;
                if(seenPaths.Add(item.ResolvedPath))uniquePaths.Add(item.ResolvedPath);
            }
            if(uniquePaths.Count==0)return;

            var safeParents=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<uniquePaths.Count;i++) {
                string path=uniquePaths[i];
                if(!FileGuard.IsAbsoluteDrivePath(path))continue;
                string parent=Path.GetDirectoryName(path);
                if(!String.IsNullOrEmpty(parent) && !safeParents.ContainsKey(parent))
                    safeParents[parent]=FileGuard.SafeDirectory(parent);
            }

            (string Pub,string Sig) InspectPath(string path,bool parentOk) {
                if(!parentOk)return ("","unchecked");
                string pub=ReadPublisherVerifiedParent(path);
                string sig=ReadSignatureVerifiedParent(path);
                return (pub,sig);
            }

            if(uniquePaths.Count<4) {
                var meta=new Dictionary<string, (string Pub,string Sig)>(StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<uniquePaths.Count;i++) {
                    string p=uniquePaths[i];
                    string parent=FileGuard.IsAbsoluteDrivePath(p)?Path.GetDirectoryName(p):null;
                    bool ok=!String.IsNullOrEmpty(parent) && safeParents.TryGetValue(parent,out bool s) && s;
                    meta[p]=InspectPath(p,ok);
                }
                for(int i=0;i<items.Count;i++) {
                    if(items[i].FileExists && meta.TryGetValue(items[i].ResolvedPath??"",out var info)) {
                        if(String.IsNullOrEmpty(items[i].Publisher))items[i].Publisher=info.Pub;
                        items[i].SignatureStatus=info.Sig;
                    }
                }
                return;
            }

            var parallelMeta=new ConcurrentDictionary<string,(string Pub,string Sig)>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(uniquePaths,new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount,2,6)},path=>{
                string parent=FileGuard.IsAbsoluteDrivePath(path)?Path.GetDirectoryName(path):null;
                bool parentOk=!String.IsNullOrEmpty(parent) && safeParents.TryGetValue(parent,out bool ok) && ok;
                parallelMeta[path]=InspectPath(path,parentOk);
            });
            for(int i=0;i<items.Count;i++) {
                if(items[i].FileExists && parallelMeta.TryGetValue(items[i].ResolvedPath??"",out var info)) {
                    if(String.IsNullOrEmpty(items[i].Publisher))items[i].Publisher=info.Pub;
                    items[i].SignatureStatus=info.Sig;
                }
            }
        }

        static string ReadSignatureVerifiedParent(string resolvedPath) {
            try {
                string nativePath=FileGuard.NativePath(resolvedPath);
                var attrs=File.GetAttributes(nativePath);
                if(!attrs.HasFlag(FileAttributes.Directory) && !attrs.HasFlag(FileAttributes.ReparsePoint) && !FileGuard.IsCloud((uint)attrs)) {
                    return AuthenticodeVerifier.VerifyOffline(resolvedPath);
                }
            } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            return "unchecked";
        }

        internal static bool TryParseScheduledTaskXml(string xmlPath,string taskName,out StartupItem item,string currentUserSidOverride=null,string currentUserNameOverride=null) {
            item=null;
            try {
                using var opened=FileGuard.OpenRegularRead(xmlPath,allowHardLinks:true);
                if(opened.Stream.Length<=0 || opened.Stream.Length>256*1024)return false;
                var settings=new XmlReaderSettings {
                    DtdProcessing=DtdProcessing.Prohibit,
                    XmlResolver=null,
                    IgnoreComments=true,
                    IgnoreWhitespace=true,
                    MaxCharactersInDocument=256*1024
                };
                bool hasBootOrLogon=false;
                bool enabled=true;
                string execCommand="",execArgs="",author="",userId="",runLevel="";
                bool inTriggers=false,inExec=false,inSettings=false,inRegInfo=false,inPrincipals=false;

                using var reader=XmlReader.Create(opened.Stream,settings);
                while(reader.Read()) {
                    if(reader.NodeType==XmlNodeType.Element) {
                        string local=reader.LocalName;
                        if(local=="Triggers")inTriggers=true;
                        else if(local=="Exec")inExec=true;
                        else if(local=="Settings")inSettings=true;
                        else if(local=="RegistrationInfo")inRegInfo=true;
                        else if(local=="Principals")inPrincipals=true;
                        else if(inTriggers && (local=="LogonTrigger" || local=="BootTrigger")) {
                            hasBootOrLogon=true;
                        } else if(inExec && local=="Command" && string.IsNullOrEmpty(execCommand)) {
                            execCommand=reader.ReadElementContentAsString().Trim();
                        } else if(inExec && local=="Arguments" && string.IsNullOrEmpty(execArgs)) {
                            execArgs=reader.ReadElementContentAsString().Trim();
                        } else if(inSettings && local=="Enabled") {
                            string val=reader.ReadElementContentAsString().Trim();
                            if(val.Equals("false",StringComparison.OrdinalIgnoreCase))enabled=false;
                        } else if(inRegInfo && local=="Author" && string.IsNullOrEmpty(author)) {
                            author=reader.ReadElementContentAsString().Trim();
                        } else if(inPrincipals && local=="UserId" && string.IsNullOrEmpty(userId)) {
                            userId=reader.ReadElementContentAsString().Trim();
                        } else if(inPrincipals && local=="RunLevel" && string.IsNullOrEmpty(runLevel)) {
                            runLevel=reader.ReadElementContentAsString().Trim();
                        }
                    } else if(reader.NodeType==XmlNodeType.EndElement) {
                        string local=reader.LocalName;
                        if(local=="Triggers")inTriggers=false;
                        else if(local=="Exec")inExec=false;
                        else if(local=="Settings")inSettings=false;
                        else if(local=="RegistrationInfo")inRegInfo=false;
                        else if(local=="Principals")inPrincipals=false;
                    }
                }
                if(!hasBootOrLogon || string.IsNullOrWhiteSpace(execCommand))return false;
                string fullCmd=string.IsNullOrWhiteSpace(execArgs)?execCommand:execCommand+" "+execArgs;
                string exePath=ExtractExecutablePath(execCommand);
                bool exists=TryResolveTarget(exePath,out string resolved);
                bool critical=IsCriticalSystemEntry(taskName,fullCmd,resolved,out string critReason) ||
                    taskName.StartsWith(@"\Microsoft\Windows\",StringComparison.OrdinalIgnoreCase);
                string shortName=taskName.Contains('\\')?taskName[(taskName.LastIndexOf('\\')+1)..]:taskName;
                string cleanAuthor=author.StartsWith("$(@",StringComparison.Ordinal)?"":author;
                string mySid=currentUserSidOverride??FileGuard.CurrentUser().Value;
                string myName=currentUserNameOverride??Environment.UserName;
                bool isSystemPrincipal=userId is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" ||
                    userId.Equals("SYSTEM",StringComparison.OrdinalIgnoreCase) ||
                    userId.Equals(@"NT AUTHORITY\SYSTEM",StringComparison.OrdinalIgnoreCase);
                bool matchesCurrentUser=!string.IsNullOrEmpty(userId) && !isSystemPrincipal &&
                    (string.Equals(userId,mySid,StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(userId,myName,StringComparison.OrdinalIgnoreCase) ||
                     userId.EndsWith("\\"+myName,StringComparison.OrdinalIgnoreCase));
                bool highestLevel=runLevel.Equals("HighestAvailable",StringComparison.OrdinalIgnoreCase);
                bool userTask=!critical && !highestLevel && matchesCurrentUser &&
                    !taskName.StartsWith(@"\Microsoft\",StringComparison.OrdinalIgnoreCase) &&
                    !taskName.Contains("CleanupStudio",StringComparison.OrdinalIgnoreCase);
                item=new StartupItem {
                    Name=shortName,
                    ApprovedValueName=taskName,
                    Source=StartupSource.ScheduledTask,
                    Location=taskName,
                    Command=fullCmd,
                    ExecutablePath=exePath,
                    ResolvedPath=resolved,
                    Publisher=cleanAuthor,
                    Enabled=enabled,
                    FileExists=exists,
                    RequiresAdmin=!userTask,
                    IsCritical=critical,
                    IsUserTask=userTask,
                    TaskXmlPath=xmlPath,
                    CriticalReason=critReason
                };
                return true;
            } catch {
                return false;
            }
        }

        static void LoadScheduledTasksSource(StartupSourceConfig cfg,List<StartupItem> target) {
            if(String.IsNullOrEmpty(cfg.TasksRootPath))return;
            string root=cfg.TasksRootPath.TrimEnd('\\');
            if(!Directory.Exists(root))return;
            const int MaxTasks=400;
            int found=0;
            var stack=new Stack<(string Dir,int Depth)>();
            stack.Push((root,0));
            while(stack.Count>0 && found<MaxTasks) {
                var (dir,depth)=stack.Pop();
                if(depth>5)continue;
                try {
                    if(!FileGuard.SafeDirectory(dir))continue;
                    foreach(string file in Directory.EnumerateFiles(dir)) {
                        if(found>=MaxTasks)break;
                        try {
                            var attr=File.GetAttributes(file);
                            if((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint))!=0)continue;
                            string rel=file.Length>root.Length?"\\"+file[(root.Length+1)..]:"\\"+Path.GetFileName(file);
                            if(TryParseScheduledTaskXml(file,rel,out var taskItem)) {
                                target.Add(taskItem);
                                found++;
                            }
                        } catch { /* skip unreadable task */ }
                    }
                    foreach(string sub in Directory.EnumerateDirectories(dir)) {
                        string subName=Path.GetFileName(sub);
                        // Skip massive Windows servicing/telemetry internal trees under \Microsoft\Windows
                        // unless at top level; third-party tasks live at root or vendor subfolders.
                        if(depth==0 && subName.Equals("Microsoft",StringComparison.OrdinalIgnoreCase))continue;
                        stack.Push((sub,depth+1));
                    }
                } catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException) {
                    Debug.WriteLine(ex.GetType().Name);
                }
            }
        }

        static string ReadPublisherVerifiedParent(string resolvedPath) {
            try {
                string nativePath=FileGuard.NativePath(resolvedPath);
                var attrs=File.GetAttributes(nativePath);
                if(!attrs.HasFlag(FileAttributes.Directory) && !attrs.HasFlag(FileAttributes.ReparsePoint) && !FileGuard.IsCloud((uint)attrs)) {
                    var info=System.Diagnostics.FileVersionInfo.GetVersionInfo(resolvedPath.Length>=248?nativePath:resolvedPath);
                    if(!String.IsNullOrWhiteSpace(info.CompanyName))return info.CompanyName.Trim();
                }
            } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            return "";
        }

        internal static string ReadPublisher(string resolvedPath,Dictionary<string,string> cache=null,Dictionary<string,bool> safeParents=null) {
            if(String.IsNullOrWhiteSpace(resolvedPath))return "";
            if(cache!=null && cache.TryGetValue(resolvedPath,out string cached))return cached;
            string publisher="";
            try {
                if(FileGuard.IsAbsoluteDrivePath(resolvedPath)) {
                    string ext=Path.GetExtension(resolvedPath);
                    if(ext.Equals(".exe",StringComparison.OrdinalIgnoreCase) || ext.Equals(".dll",StringComparison.OrdinalIgnoreCase)) {
                        string parent=Path.GetDirectoryName(resolvedPath);
                        bool parentOk=false;
                        if(!String.IsNullOrEmpty(parent)) {
                            if(safeParents==null || !safeParents.TryGetValue(parent,out parentOk)) {
                                parentOk=FileGuard.SafeDirectory(parent);
                                if(safeParents!=null)safeParents[parent]=parentOk;
                            }
                        }
                        if(parentOk) {
                            publisher=ReadPublisherVerifiedParent(resolvedPath);
                        }
                    }
                }
            } catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            if(cache!=null)cache[resolvedPath]=publisher;
            return publisher;
        }

        static void LoadRegistrySource(StartupSourceConfig cfg,List<StartupItem> target) {
            var approved=ReadApprovedMap(cfg.Hive,cfg.ApprovedView,cfg.ApprovedSubKey);
            try {
                using(var baseKey=RegistryKey.OpenBaseKey(cfg.Hive,cfg.View))
                using(var runKey=baseKey.OpenSubKey(cfg.RunSubKey,false)) {
                    if(runKey==null)return;
                    string location=(cfg.Hive==RegistryHive.CurrentUser?"HKCU\\":"HKLM\\")+
                        (cfg.View==RegistryView.Registry32 && cfg.Hive==RegistryHive.LocalMachine && Environment.Is64BitOperatingSystem
                            ?@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"
                            :cfg.RunSubKey);
                    foreach(string valueName in runKey.GetValueNames()) {
                        if(String.IsNullOrEmpty(valueName))continue;
                        object rawObj=runKey.GetValue(valueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                        string command=rawObj as string;
                        if(String.IsNullOrWhiteSpace(command))continue;

                        byte[] approvedBytes;
                        approved.TryGetValue(valueName,out approvedBytes);
                        bool enabled=IsApprovedEnabled(approvedBytes);
                        string exePath=ExtractExecutablePath(command);
                        string resolved;
                        bool exists=TryResolveTarget(exePath,out resolved);
                        string critReason;
                        bool critical=IsCriticalSystemEntry(valueName,command,resolved,out critReason);

                        target.Add(new StartupItem {
                            Name=valueName,
                            ApprovedValueName=valueName,
                            Source=cfg.Source,
                            Location=location,
                            Command=command,
                            ExecutablePath=exePath,
                            ResolvedPath=resolved,
                            Publisher="",
                            Enabled=enabled,
                            FileExists=exists,
                            RequiresAdmin=cfg.RequiresAdmin,
                            IsCritical=critical,
                            CriticalReason=critReason
                        });
                    }
                }
            } catch(SecurityException ex){Debug.WriteLine(ex.GetType().Name);} catch(UnauthorizedAccessException ex){Debug.WriteLine(ex.GetType().Name);} catch(IOException ex){Debug.WriteLine(ex.GetType().Name);}
        }

        static void LoadFolderSource(StartupSourceConfig cfg,List<StartupItem> target) {
            if(String.IsNullOrEmpty(cfg.FolderPath))return;
            var approved=ReadApprovedMap(cfg.Hive,cfg.ApprovedView,cfg.ApprovedSubKey);
            try {
                string nativeFolder=FileGuard.IsAbsoluteDrivePath(cfg.FolderPath)?FileGuard.NativePath(cfg.FolderPath):cfg.FolderPath;
                if(!Directory.Exists(nativeFolder))return;
                string[] files=Directory.GetFiles(nativeFolder);
                foreach(string rawFile in files) {
                    string fullPath=FileGuard.StripExtendedPrefix(rawFile);
                    string fileName=Path.GetFileName(fullPath);
                    if(String.IsNullOrEmpty(fileName))continue;
                    if(fileName.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase))continue;
                    try {
                        var attrs=File.GetAttributes(FileGuard.IsAbsoluteDrivePath(fullPath)?FileGuard.NativePath(fullPath):fullPath);
                        if((attrs & FileAttributes.Directory)!=0 || (attrs & FileAttributes.ReparsePoint)!=0)continue;
                    } catch {continue;}

                    byte[] approvedBytes;
                    approved.TryGetValue(fileName,out approvedBytes);
                    bool enabled=IsApprovedEnabled(approvedBytes);
                    string displayName=Path.GetFileNameWithoutExtension(fileName);
                    if(String.IsNullOrEmpty(displayName))displayName=fileName;
                    string exePath=fullPath;
                    string resolved;
                    bool exists=TryResolveTarget(exePath,out resolved);
                    string critReason;
                    bool critical=IsCriticalSystemEntry(displayName,fullPath,resolved,out critReason);

                    target.Add(new StartupItem {
                        Name=displayName,
                        ApprovedValueName=fileName,
                        Source=cfg.Source,
                        Location=cfg.FolderPath,
                        Command=fullPath,
                        ExecutablePath=exePath,
                        ResolvedPath=resolved,
                        Publisher="",
                        Enabled=enabled,
                        FileExists=exists,
                        RequiresAdmin=cfg.RequiresAdmin,
                        IsCritical=critical,
                        CriticalReason=critReason
                    });
                }
            } catch(SecurityException ex){Debug.WriteLine(ex.GetType().Name);} catch(UnauthorizedAccessException ex){Debug.WriteLine(ex.GetType().Name);} catch(IOException ex){Debug.WriteLine(ex.GetType().Name);}
        }

        static Dictionary<string,byte[]> ReadApprovedMap(RegistryHive hive,RegistryView view,string subKeyPath) {
            var map=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            if(String.IsNullOrEmpty(subKeyPath))return map;
            try {
                using(var baseKey=RegistryKey.OpenBaseKey(hive,view))
                using(var key=baseKey.OpenSubKey(subKeyPath,false)) {
                    if(key==null)return map;
                    foreach(string name in key.GetValueNames()) {
                        var bytes=key.GetValue(name) as byte[];
                        if(bytes!=null)map[name]=bytes;
                    }
                }
            } catch(SecurityException ex){Debug.WriteLine(ex.GetType().Name);} catch(UnauthorizedAccessException ex){Debug.WriteLine(ex.GetType().Name);} catch(IOException ex){Debug.WriteLine(ex.GetType().Name);}
            return map;
        }

        // Safely toggles startup item strictly via StartupApproved without deleting Run keys or Startup files.
        internal void SetEnabled(StartupItem item,bool enabled) {
            SetEnabled(item,enabled,DateTime.UtcNow);
        }

        internal void SetEnabled(StartupItem item,bool enabled,DateTime utcNow) {
            ArgumentNullException.ThrowIfNull(item);
            if(String.IsNullOrWhiteSpace(item.ApprovedValueName))
                throw new ArgumentException("Не указано имя записи автозагрузки.");
            var cfg=configs.FirstOrDefault(c=>c!=null && c.Source==item.Source);
            if(cfg==null || String.IsNullOrEmpty(cfg.ApprovedSubKey))
                throw new InvalidOperationException("Источник автозагрузки не поддерживается для переключения.");
            if(item.RequiresAdmin && !elevationCheck())
                throw new UnauthorizedAccessException("Для изменения системной записи автозагрузки требуются права администратора.");

            byte[] payload=BuildApprovedBytes(enabled,utcNow);
            using(var baseKey=RegistryKey.OpenBaseKey(cfg.Hive,cfg.ApprovedView))
            using(var key=baseKey.CreateSubKey(cfg.ApprovedSubKey,RegistryKeyPermissionCheck.ReadWriteSubTree)) {
                if(key==null)throw new IOException("Не удалось открыть ключ StartupApproved для записи.");
                key.SetValue(item.ApprovedValueName,payload,RegistryValueKind.Binary);
            }
            item.Enabled=enabled;
        }

        // Read-only inspection of Chrome, Edge and Firefox extension metadata (never reads cookies, passwords or tokens).
        static void LoadBrowserExtensionsSource(StartupSourceConfig cfg,List<StartupItem> target) {
            if(String.IsNullOrEmpty(cfg.BrowserRootPath) || !Directory.Exists(cfg.BrowserRootPath))return;
            if(String.Equals(cfg.BrowserKind,"Firefox",StringComparison.OrdinalIgnoreCase)) {
                ScanFirefoxExtensions(cfg.BrowserRootPath,target);
            } else {
                ScanChromiumExtensions(cfg.BrowserKind??"Browser",cfg.BrowserRootPath,target);
            }
        }

        internal static StartupItem[] ScanBrowserExtensions(string chromeUserData,string edgeUserData,string firefoxProfiles,string preferredLocale=null) {
            var list=new List<StartupItem>();
            if(!String.IsNullOrEmpty(chromeUserData))ScanChromiumExtensions("Chrome",chromeUserData,list,preferredLocale);
            if(!String.IsNullOrEmpty(edgeUserData))ScanChromiumExtensions("Edge",edgeUserData,list,preferredLocale);
            if(!String.IsNullOrEmpty(firefoxProfiles))ScanFirefoxExtensions(firefoxProfiles,list);
            return list.OrderBy(x=>x.Publisher,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static void ScanChromiumExtensions(string browser,string userDataDir,List<StartupItem> target,string preferredLocale=null) {
            if(!Directory.Exists(userDataDir) || !FileGuard.SafeDirectory(userDataDir))return;
            const int MaxPerBrowser=120;
            int found=0;
            try {
                foreach(string profileDir in Directory.EnumerateDirectories(userDataDir)) {
                    string profileName=Path.GetFileName(profileDir);
                    if(!profileName.Equals("Default",StringComparison.OrdinalIgnoreCase) &&
                       !profileName.StartsWith("Profile ",StringComparison.OrdinalIgnoreCase))continue;
                    string extRoot=Path.Combine(profileDir,"Extensions");
                    if(!Directory.Exists(extRoot) || !FileGuard.SafeDirectory(extRoot))continue;
                    foreach(string extDir in Directory.EnumerateDirectories(extRoot)) {
                        if(found>=MaxPerBrowser)return;
                        string extId=Path.GetFileName(extDir);
                        if(String.IsNullOrEmpty(extId) || !FileGuard.SafeDirectory(extDir))continue;
                        string latestVerDir=null;
                        try {
                            latestVerDir=Directory.EnumerateDirectories(extDir).OrderByDescending(Path.GetFileName,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                        } catch {continue;}
                        if(String.IsNullOrEmpty(latestVerDir))continue;
                        string manifestPath=Path.Combine(latestVerDir,"manifest.json");
                        if(!File.Exists(manifestPath))continue;
                        try {
                            using var opened=FileGuard.OpenRegularRead(manifestPath,allowHardLinks:true);
                            if(opened.Stream.Length is <=0 or >262144)continue;
                            using var doc=System.Text.Json.JsonDocument.Parse(opened.Stream,new System.Text.Json.JsonDocumentOptions{MaxDepth=8});
                            var root=doc.RootElement;
                            if(root.ValueKind!=System.Text.Json.JsonValueKind.Object)continue;
                            string name=root.TryGetProperty("name",out var n) && n.ValueKind==System.Text.Json.JsonValueKind.String ? n.GetString()?.Trim() : "";
                            string version=root.TryGetProperty("version",out var v) && v.ValueKind==System.Text.Json.JsonValueKind.String ? v.GetString()?.Trim() : "";
                            string defaultLocale=root.TryGetProperty("default_locale",out var dl) && dl.ValueKind==System.Text.Json.JsonValueKind.String ? dl.GetString()?.Trim() : null;
                            if(!String.IsNullOrEmpty(name) && name.StartsWith("__MSG_",StringComparison.Ordinal) && name.EndsWith("__",StringComparison.Ordinal)) {
                                string resolved=ResolveChromiumMsg(latestVerDir,name[6..^2],defaultLocale,preferredLocale??L.Code);
                                if(!String.IsNullOrEmpty(resolved))name=resolved;
                            }
                            if(String.IsNullOrEmpty(name))name=extId;
                            ClassifyExtensionPermissions(root,out var permTags,out var permRisk);
                            target.Add(new StartupItem {
                                Name=name,
                                ApprovedValueName=extId,
                                Source=StartupSource.BrowserExtension,
                                Location=$"{browser} · {profileName}",
                                Command=$"{extId}{(String.IsNullOrEmpty(version)?"":" · v"+version)}",
                                ExecutablePath="",
                                ResolvedPath="",
                                Publisher=browser,
                                SignatureStatus="unchecked",
                                PermissionTags=permTags,
                                PermissionRisk=permRisk,
                                Enabled=true,
                                FileExists=true,
                                RequiresAdmin=false,
                                IsCritical=false
                            });
                            found++;
                        } catch { /* skip unreadable manifest */ }
                    }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
                Debug.WriteLine(ex.GetType().Name);
            }
        }

        static bool IsSafeLocaleToken(string loc)=>
            !String.IsNullOrWhiteSpace(loc) && loc.Length<=16 &&
            !loc.Contains("..",StringComparison.Ordinal) &&
            loc.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        internal static string ResolveChromiumMsg(string versionDir,string key,string defaultLocale=null,string preferredLocale=null) {
            var candidates=new List<string>();
            void Add(string raw){
                if(!IsSafeLocaleToken(raw))return;
                string under=raw.Replace('-','_');
                if(!candidates.Contains(under,StringComparer.OrdinalIgnoreCase))candidates.Add(under);
                if(!candidates.Contains(raw,StringComparer.OrdinalIgnoreCase))candidates.Add(raw);
                int sep=under.IndexOf('_');
                if(sep>0){
                    string baseLang=under[..sep];
                    if(!candidates.Contains(baseLang,StringComparer.OrdinalIgnoreCase))candidates.Add(baseLang);
                }
            }
            Add(preferredLocale);
            Add(defaultLocale);
            Add("en");
            Add("en_US");
            Add("en-US");
            foreach(string loc in candidates) {
                string msgPath=Path.Combine(versionDir,"_locales",loc,"messages.json");
                if(!File.Exists(msgPath))continue;
                try {
                    using var opened=FileGuard.OpenRegularRead(msgPath,allowHardLinks:true);
                    if(opened.Stream.Length is <=0 or >262144)continue;
                    using var doc=System.Text.Json.JsonDocument.Parse(opened.Stream,new System.Text.Json.JsonDocumentOptions{MaxDepth=6});
                    if(doc.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object)continue;
                    foreach(var prop in doc.RootElement.EnumerateObject()) {
                        if(prop.Name.Equals(key,StringComparison.OrdinalIgnoreCase) &&
                           prop.Value.ValueKind==System.Text.Json.JsonValueKind.Object &&
                           prop.Value.TryGetProperty("message",out var msg) &&
                           msg.ValueKind==System.Text.Json.JsonValueKind.String) {
                            string val=msg.GetString()?.Trim();
                            if(!String.IsNullOrEmpty(val))return val;
                        }
                    }
                } catch {continue;}
            }
            return null;
        }

        internal static void ClassifyExtensionPermissions(System.Text.Json.JsonElement root,out string[] tags,out string risk) {
            var set=new HashSet<string>(StringComparer.Ordinal);
            void InspectArray(string propName){
                if(!root.TryGetProperty(propName,out var arr) || arr.ValueKind!=System.Text.Json.JsonValueKind.Array)return;
                foreach(var el in arr.EnumerateArray()){
                    if(el.ValueKind!=System.Text.Json.JsonValueKind.String)continue;
                    string p=el.GetString()?.Trim()??"";
                    if(p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*" || p.StartsWith("*://*.",StringComparison.Ordinal))
                        set.Add("all-sites");
                    else if(p is "nativeMessaging" or "debugger" or "proxy" or "webRequestBlocking" or "declarativeNetRequestWithHostAccess")
                        set.Add("native");
                    else if(p is "tabs" or "history" or "bookmarks" or "topSites" or "webNavigation" or "cookies")
                        set.Add("tabs-history");
                    else if(p is "clipboardRead" or "clipboardWrite")
                        set.Add("clipboard");
                    else if(p is "downloads")
                        set.Add("downloads");
                }
            }
            InspectArray("permissions");
            InspectArray("host_permissions");
            InspectArray("optional_permissions");
            if(set.Count==0){tags=["low"];risk="low";return;}
            tags=set.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            risk=(set.Contains("all-sites")||set.Contains("native"))?"high":"medium";
        }

        internal static string ComputeImpactHeuristic(StartupItem item) {
            if(item==null || !item.Enabled || !item.FileExists)return "";
            if(item.Source is StartupSource.BrowserExtension or StartupSource.ShellExtension)return "";
            string exeName=Path.GetFileName(item.ResolvedPath??item.ExecutablePath??"").ToLowerInvariant();
            string cmd=(item.Command??"").ToLowerInvariant();
            if(item.IsMicrosoft && (item.IsCritical || exeName is "ctfmon.exe" or "securityhealthsystray.exe"))return "low";
            long sizeBytes=0;
            try{
                if(!String.IsNullOrEmpty(item.ResolvedPath) && FileExistsSafe(item.ResolvedPath))
                    sizeBytes=new FileInfo(FileGuard.IsAbsoluteDrivePath(item.ResolvedPath)?FileGuard.NativePath(item.ResolvedPath):item.ResolvedPath).Length;
            }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            if(sizeBytes>=30L*1024*1024 ||
               cmd.Contains("electron") || cmd.Contains("discord") || cmd.Contains("teams") ||
               cmd.Contains("slack") || cmd.Contains("steam") || cmd.Contains("epicgames") ||
               cmd.Contains("onedrive") || cmd.Contains("docker") || cmd.Contains("jetbrains"))
                return "high";
            if(sizeBytes>0 && sizeBytes<=2L*1024*1024 && item.Source is StartupSource.HkcuRun or StartupSource.UserStartupFolder)
                return "low";
            return "medium";
        }

        static void LoadShellExtensionsSource(List<StartupItem> target) {
            const int MaxHandlers=120;
            var seenClsid=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scopes=new[] {
                (Hive:RegistryHive.ClassesRoot,Path:@"*\shellex\ContextMenuHandlers",Label:"Explorer · *"),
                (Hive:RegistryHive.ClassesRoot,Path:@"Directory\shellex\ContextMenuHandlers",Label:"Explorer · Directory"),
                (Hive:RegistryHive.ClassesRoot,Path:@"Directory\Background\shellex\ContextMenuHandlers",Label:"Explorer · Background"),
                (Hive:RegistryHive.CurrentUser,Path:@"Software\Classes\*\shellex\ContextMenuHandlers",Label:"HKCU · *")
            };
            int added=0;
            var nativeView=Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Default;
            foreach(var scope in scopes) {
                if(added>=MaxHandlers)break;
                try {
                    using var baseKey=RegistryKey.OpenBaseKey(scope.Hive,nativeView);
                    using var root=baseKey.OpenSubKey(scope.Path,false);
                    if(root==null)continue;
                    foreach(string handlerName in root.GetSubKeyNames()) {
                        if(added>=MaxHandlers)break;
                        try {
                            using var sub=root.OpenSubKey(handlerName,false);
                            string rawVal=(sub?.GetValue(null) as string)?.Trim();
                            string clsid=!String.IsNullOrEmpty(rawVal) && rawVal.StartsWith('{') ? rawVal :
                                         handlerName.StartsWith('{') ? handlerName : null;
                            if(String.IsNullOrEmpty(clsid) || !Guid.TryParse(clsid,out _) || !seenClsid.Add(clsid))continue;
                            string dllPath=ResolveClsidInprocServer(clsid,nativeView);
                            if(String.IsNullOrWhiteSpace(dllPath))continue;
                            var item=BuildShellExtensionItem(handlerName,scope.Label,clsid,dllPath);
                            if(item!=null){target.Add(item);added++;}
                        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                    }
                }catch(Exception ex) when(ex is SecurityException or UnauthorizedAccessException or IOException) {
                    Debug.WriteLine(ex.GetType().Name);
                }
            }
        }

        static string ResolveClsidInprocServer(string clsid,RegistryView view) {
            foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.ClassesRoot}) {
                string sub=hive==RegistryHive.CurrentUser?$@"Software\Classes\CLSID\{clsid}\InprocServer32":$@"CLSID\{clsid}\InprocServer32";
                try {
                    using var b=RegistryKey.OpenBaseKey(hive,view);
                    using var k=b.OpenSubKey(sub,false);
                    string raw=k?.GetValue(null,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if(!String.IsNullOrWhiteSpace(raw))return ExpandEnvSafe(raw).Trim('"');
                }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
            return null;
        }

        internal static StartupItem BuildShellExtensionItem(string handlerName,string scopeLabel,string clsid,string dllPath) {
            if(String.IsNullOrWhiteSpace(dllPath))return null;
            string cleanName=handlerName.StartsWith('{')?Path.GetFileNameWithoutExtension(dllPath):handlerName;
            if(String.IsNullOrWhiteSpace(cleanName))cleanName=clsid;
            bool exists=TryResolveTarget(dllPath,out string resolved);
            return new StartupItem {
                Name=cleanName,
                ApprovedValueName=clsid,
                Source=StartupSource.ShellExtension,
                Location=scopeLabel,
                Command=dllPath,
                ExecutablePath=dllPath,
                ResolvedPath=resolved,
                Publisher="",
                Enabled=true,
                FileExists=exists,
                RequiresAdmin=true,
                IsCritical=IsCriticalSystemEntry(cleanName,dllPath,resolved,out string crit),
                CriticalReason=crit
            };
        }

        static void ScanFirefoxExtensions(string profilesDir,List<StartupItem> target) {
            if(!Directory.Exists(profilesDir) || !FileGuard.SafeDirectory(profilesDir))return;
            const int MaxPerBrowser=120;
            int found=0;
            try {
                foreach(string profileDir in Directory.EnumerateDirectories(profilesDir)) {
                    if(found>=MaxPerBrowser)return;
                    if(!FileGuard.SafeDirectory(profileDir))continue;
                    string extFile=Path.Combine(profileDir,"extensions.json");
                    if(!File.Exists(extFile))continue;
                    try {
                        using var opened=FileGuard.OpenRegularRead(extFile,allowHardLinks:true);
                        if(opened.Stream.Length is <=0 or >4194304)continue;
                        using var doc=System.Text.Json.JsonDocument.Parse(opened.Stream,new System.Text.Json.JsonDocumentOptions{MaxDepth=12});
                        if(!doc.RootElement.TryGetProperty("addons",out var addons) || addons.ValueKind!=System.Text.Json.JsonValueKind.Array)continue;
                        foreach(var addon in addons.EnumerateArray()) {
                            if(found>=MaxPerBrowser)return;
                            if(addon.ValueKind!=System.Text.Json.JsonValueKind.Object)continue;
                            if(!addon.TryGetProperty("type",out var tp) || tp.GetString()!="extension")continue;
                            string loc=addon.TryGetProperty("location",out var l) && l.ValueKind==System.Text.Json.JsonValueKind.String ? l.GetString() : "";
                            if(loc is "app-builtin" or "app-system-defaults")continue;
                            string id=addon.TryGetProperty("id",out var idProp) && idProp.ValueKind==System.Text.Json.JsonValueKind.String ? idProp.GetString() : "";
                            string ver=addon.TryGetProperty("version",out var vProp) && vProp.ValueKind==System.Text.Json.JsonValueKind.String ? vProp.GetString() : "";
                            bool active=!addon.TryGetProperty("active",out var aProp) || aProp.ValueKind!=System.Text.Json.JsonValueKind.False;
                            string name=id;
                            if(addon.TryGetProperty("defaultLocale",out var dl) && dl.ValueKind==System.Text.Json.JsonValueKind.Object &&
                               dl.TryGetProperty("name",out var nm) && nm.ValueKind==System.Text.Json.JsonValueKind.String && !String.IsNullOrWhiteSpace(nm.GetString())) {
                                name=nm.GetString().Trim();
                            }
                            if(String.IsNullOrWhiteSpace(name))continue;
                            target.Add(new StartupItem {
                                Name=name,
                                ApprovedValueName=id,
                                Source=StartupSource.BrowserExtension,
                                Location="Firefox · "+Path.GetFileName(profileDir),
                                Command=$"{id}{(String.IsNullOrEmpty(ver)?"":" · v"+ver)}",
                                ExecutablePath="",
                                ResolvedPath="",
                                Publisher="Firefox",
                                SignatureStatus="unchecked",
                                Enabled=active,
                                FileExists=true,
                                RequiresAdmin=false,
                                IsCritical=false
                            });
                            found++;
                        }
                    } catch { /* skip unreadable profile */ }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
                Debug.WriteLine(ex.GetType().Name);
            }
        }

        internal static bool IsSafeUserTaskName(string taskName) {
            if(String.IsNullOrWhiteSpace(taskName) || !taskName.StartsWith('\\') || taskName.EndsWith('\\') || taskName.Length>200)return false;
            if(taskName.Contains(@"\\",StringComparison.Ordinal) || taskName.StartsWith(@"\Microsoft\",StringComparison.OrdinalIgnoreCase))return false;
            if(taskName.Contains("..",StringComparison.Ordinal) || taskName.Any(c=>char.IsControl(c) || c is '"' or '&' or '|' or ';' or '<' or '>'))return false;
            foreach(var seg in taskName.Split('\\',StringSplitOptions.RemoveEmptyEntries)) {
                if(seg.Trim()!=seg || seg.StartsWith('-') || seg.StartsWith('/'))return false;
            }
            return true;
        }

        internal static (string BackupFile,string Sha256) ToggleUserTaskCore(
            StartupItem item,bool targetEnabled,string backupDir,
            Func<string,string> exportXml,Action<string,bool> applyChange,Func<string,bool> verifyState) {
            if(item is not {Source:StartupSource.ScheduledTask,IsUserTask:true,IsCritical:false} || !IsSafeUserTaskName(item.Location))
                throw new InvalidOperationException("taskNotEligible");
            string xml=exportXml(item.Location);
            if(String.IsNullOrWhiteSpace(xml) || xml.Length>256*1024)throw new InvalidDataException("taskXmlEmpty");
            // Validate well-formed XML with DTD prohibited before saving backup.
            using(var sr=new StringReader(xml))
            using(var xr=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=256*1024})) {
                bool sawTask=false;
                while(xr.Read()) {
                    if(xr.NodeType==XmlNodeType.Element && xr.LocalName=="Task")sawTask=true;
                }
                if(!sawTask)throw new InvalidDataException("taskXmlInvalid");
            }
            Directory.CreateDirectory(backupDir);
            string id=Guid.NewGuid().ToString("N");
            string backupPath=Path.Combine(backupDir,"task-backup-"+id+".xml");
            FileGuard.WriteNewText(backupPath,".xml",xml);
            byte[] saved=File.ReadAllBytes(backupPath);
            string sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(saved));
            if(saved.Length==0)throw new IOException("taskBackupFailed");
            applyChange(item.Location,targetEnabled);
            if(verifyState!=null && verifyState(item.Location)!=targetEnabled)throw new IOException("taskVerifyFailed");
            item.Enabled=targetEnabled;
            return (backupPath,sha);
        }

        internal static string ExportTaskXml(string taskName) {
            if(!IsSafeUserTaskName(taskName))throw new InvalidOperationException("taskInvalidName");
            string schtasks=Path.Combine(Environment.SystemDirectory,"schtasks.exe");
            var psi=new ProcessStartInfo(schtasks){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.Unicode};
            psi.ArgumentList.Add("/Query");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(taskName);
            psi.ArgumentList.Add("/XML");
            using var p=Process.Start(psi)??throw new IOException("schtasksUnavailable");
            string stdout=p.StandardOutput.ReadToEnd();
            if(!p.WaitForExit(10000)){try{p.Kill();}catch{}throw new TimeoutException();}
            if(p.ExitCode!=0)throw new IOException("schtasksQueryFailed");
            return stdout;
        }

        internal static void ChangeTaskState(string taskName,bool enable) {
            if(!IsSafeUserTaskName(taskName))throw new InvalidOperationException("taskInvalidName");
            string schtasks=Path.Combine(Environment.SystemDirectory,"schtasks.exe");
            var psi=new ProcessStartInfo(schtasks){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            psi.ArgumentList.Add("/Change");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(taskName);
            psi.ArgumentList.Add(enable?"/ENABLE":"/DISABLE");
            using var p=Process.Start(psi)??throw new IOException("schtasksUnavailable");
            if(!p.WaitForExit(10000)){try{p.Kill();}catch{}throw new TimeoutException();}
            if(p.ExitCode!=0)throw new IOException("schtasksChangeFailed");
        }
    }
}
