using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace CleanupStudio {
    internal sealed class LeftoverRecycleResult {
        readonly int selected;
        internal readonly List<string> Moved=new List<string>();
        internal readonly List<string> Reasons=new List<string>();
        internal bool Cancelled, ProgramDataDenied;

        internal LeftoverRecycleResult(int selected) {this.selected=selected;}

        internal string Text {
            get {
                var reasons=Reasons.Distinct().ToArray();
                return (reasons.Length==0?"":"Причины пропуска: "+String.Join("; ",reasons)+". ")+
                    (Cancelled?"Перенос остановлен. ":"")+
                    "Перенесено: "+Moved.Count+". Без переноса: "+(selected-Moved.Count)+"."+
                    (ProgramDataDenied?" Доступ к ProgramData запрещён. Запустите от имени администратора.":"");
            }
        }
    }

    internal sealed class LeftoverScanResult {
        internal readonly ScanEntry[] Candidates;
        internal readonly ScanTotals Totals;
        internal LeftoverScanResult(ScanEntry[] candidates,ScanTotals totals) {
            Candidates=candidates;
            Totals=totals;
        }
    }

    internal sealed record DeadShortcutEntry(ScanEntry Shortcut,string TargetPath);
    internal sealed record ShellNewRow(string extension,string kind,bool canDisable=false,string signature=null,string publisher=null,string reason=null);

        internal sealed record DeadAssociationEntry(string Kind,string Name,string SubKey,string TargetPath,string Command=null);

    internal static class LeftoverScanner {
        internal static ShellNewRow ClassifyShellNew(string extension,string[] values){
            if(extension is not {Length:>1 and <=17}||extension[0]!='.'||!extension.AsSpan(1).ToString().All(char.IsAsciiLetterOrDigit)||
                extension.ToLowerInvariant() is ".txt" or ".lnk" or ".url" or ".library-ms" or ".contact" or ".zip")return null;
            string kind=values.Contains("NullFile",StringComparer.OrdinalIgnoreCase)?"NullFile":
                values.Contains("FileName",StringComparer.OrdinalIgnoreCase)?"FileName":
                values.Contains("Command",StringComparer.OrdinalIgnoreCase)?"Command":
                values.Contains("Data",StringComparer.OrdinalIgnoreCase)?"Data":null;
            return kind==null?null:new(extension,kind);
        }

        internal const string ShellNewPrefix=@"Software\Classes\";
        internal const string ShellNewSuffix=@"\ShellNew";
        internal static bool ShellNewValueAllowed(string extension,bool machineRegistered,int values,int subkeys,bool emptyString)=>
            !machineRegistered&&values==1&&subkeys==0&&emptyString&&
            ClassifyShellNew(extension,["NullFile"])!=null&&
            extension.ToLowerInvariant() is not (".rtf" or ".bmp" or ".contact" or ".folder" or ".searchconnector" or ".website" or ".zip" or ".cab" or ".theme" or ".reg" or ".msc" or ".exe" or ".com" or ".bat" or ".cmd" or ".ps1");

        internal static string ShellDataLimit(int bytes)=>bytes>4096?"Exceeds 4 KiB safety limit":null;

        internal static bool SafeShellValue(string kind,string value)=>kind switch{
            "NullFile"=>value=="",
            "Data"=>value is {Length:>0 and <=8192}&&value.Length%2==0&&value.All(char.IsAsciiHexDigit),
            "FileName"=>value is {Length:>0 and <=255}&&value==value.Trim(' ','.')&&
                value.All(c=>char.IsLetterOrDigit(c)||c is '.' or '_' or '-' or ' '),
            "Command"=>IsSafeAssociationCommand(value,out var exe)&&FileGuard.IsAbsoluteDrivePath(exe)&&
                !exe.Contains('%')&&!exe.Contains("..",StringComparison.Ordinal)&&!exe.AsSpan(2).Contains(':')&&
                exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&value=="\""+exe+"\" \"%1\"",
            _=>false
        };

        internal static (string Kind,string Value)? ReadShellValue(RegistryKey key,string extension){
            if(key==null||!ShellNewValueAllowed(extension,ShellNewMachineRegistered(extension),key.ValueCount,key.SubKeyCount,true)||
                key.GetValueNames() is not [var kind])return null;
            var raw=key.GetValue(kind,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            string value=kind=="Data"&&raw is byte[] {Length:<=4096} bytes&&key.GetValueKind(kind)==RegistryValueKind.Binary
                ?Convert.ToHexString(bytes):kind!="Data"&&key.GetValueKind(kind)==RegistryValueKind.String?raw as string:null;
            return SafeShellValue(kind,value)?(kind,value):null;
        }

        internal static bool ShellNewMachineRegistered(string extension){
            using var key=Registry.LocalMachine.OpenSubKey(ShellNewPrefix+extension);
            return key!=null;
        }

        internal static ShellNewRow[] InspectShellNew(CancellationToken token){
            var rows=new List<ShellNewRow>();
            using var user=Registry.CurrentUser.OpenSubKey(@"Software\Classes");
            using var system=Registry.LocalMachine.OpenSubKey(@"Software\Classes");
            foreach(var name in (user?.GetSubKeyNames()??[]).Where(x=>x.StartsWith('.')).Take(2048)){
                token.ThrowIfCancellationRequested();
                if(ClassifyShellNew(name,["NullFile"])==null)continue;
                using var builtIn=system?.OpenSubKey(name+@"\ShellNew");
                if(builtIn!=null)continue;
                using var item=user.OpenSubKey(name+@"\ShellNew");
                var row=ClassifyShellNew(name,item?.GetValueNames()??[]);
                if(row!=null){
                    var sig=row.kind=="Command"&&item.GetValue("Command",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string command&&
                        TryExtractCommandExecutable(command,out var executable)?ShellTargetSignatures.Inspect(executable,token):default;
                    rows.Add(row with {canDisable=ReadShellValue(item,name)!=null,signature=sig.Status,publisher=sig.Publisher,
                        reason=row.kind=="Data"&&item.GetValue("Data",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is byte[] data?ShellDataLimit(data.Length):null});
                }
                if(rows.Count>=128)break;
            }
            return rows.ToArray();
        }

        internal sealed record SendToRow(string name,string signature,string publisher);
        internal static SendToRow[] InspectSendTo(string root,CancellationToken token){
            if(string.IsNullOrEmpty(root)||!FileGuard.IsAbsoluteDrivePath(root)||!IsFixedReadyDrive(root)||!FileGuard.SafeDirectory(root))return [];
            var rows=new List<SendToRow>();
            foreach(var path in Directory.EnumerateFiles(FileGuard.NativePath(root),"*.lnk").Take(128)){
                token.ThrowIfCancellationRequested();
                string name=SupportDiagnostics.DisplayLine(Path.GetFileName(path));
                try{
                    using var opened=FileGuard.OpenRegularRead(path);
                    if(opened.Stream.Length is <76 or >262144)continue;
                    var data=new byte[opened.Stream.Length];
                    opened.Stream.ReadExactly(data);
                    if(!TryResolveLocalShortcutTarget(data,out var target))continue;
                    var signature=ShellTargetSignatures.Inspect(target,token);
                    rows.Add(new(name,signature.Status,signature.Publisher));
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){
                    rows.Add(new(name,"Unknown",null));
                }
            }
            return rows.ToArray();
        }

        static readonly string[] Protected={
            "adobe","google","apple","claude","anthropic","openai","amneziavpn","amneziavpn.org",
            "unrealengine","jetbrains","valve","discord","telegram","steam","epic games","mozilla",
            "oracle","autodesk","github","dropbox","spotify","yandex","opera","brave","zoom","docker",
            "microsoft","windows","nvidia","amd","ati technologies","intel","realtek","qualcomm","broadcom",
            "synaptics","dell","hp","lenovo","asus","acer","logitech","displaylink","driverstore","drivers",
            "corsair","razer","steelseries","electronic arts","ubisoft","atlassian","vmware","cisco",
            "packages","package cache","programs","application data","apps","temp","cache","d3dscache","crashdumps",
            "cleanupstudio","connecteddevicesplatform","credentials","protect","system volume information",
            "documents","desktop","downloads","start menu","fonts","user data","virtualstore","windowsapps",
            "usoshared","usoprivate","softwaredistribution","appdata","internet explorer","default","common files"
        };
        const string Uninstall=@"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        static readonly string[] GenericInstallNames={
            "bin","app","apps","program files","program files (x86)","x64","x86","release","debug","install","setup","data","common","client","server",
            "adobe","google","apple","oracle","valve","mozilla","jetbrains","autodesk","electronic arts","ubisoft","epic games","steam"
        };
        static readonly HashSet<string> GenericInstallKeys=new HashSet<string>(GenericInstallNames.Select(Normal),StringComparer.Ordinal);
        internal static bool IsGenericOrProtectedKey(string key,string rawName) {
            return String.IsNullOrEmpty(key) || key.Length<3 || GenericInstallKeys.Contains(key) || IsProtected(rawName);
        }
        static string Normal(string text) {
            return new string((text??"").Where(Char.IsLetterOrDigit).Select(Char.ToLowerInvariant).ToArray());
        }
        static readonly string[] ProtectedKeys=Protected.Select(Normal).ToArray();
        internal static bool IsProtected(string name) {
            var key=Normal(name);
            return key.Length<3 || ProtectedKeys.Any(value=>key.StartsWith(value,StringComparison.Ordinal));
        }
        internal static bool IsCandidate(ScanEntry folder,ICollection<string> installedNames,ICollection<string> installedPaths,DateTime cutoff) {
            return CandidateRefusal(folder,installedNames,installedPaths,cutoff,false)==null;
        }
        static string CandidateRefusal(ScanEntry folder,ICollection<string> installedNames,ICollection<string> installedPaths,DateTime cutoff,bool allowRecent) {
            if(!folder.Directory || !folder.HasIdentity)return "не удалось подтвердить, что объект является каталогом";
            if(IsProtected(folder.Name))return "имя каталога входит в список защищённых";
            if(!allowRecent && (folder.Written>=cutoff || folder.Created>=cutoff))return "каталог создан или изменён менее 90 дней назад";
            string key=Normal(folder.Name),prefix=folder.Path.TrimEnd('\\')+"\\";
            if(installedNames.Any(name=>name.Length>=3 &&
                (name.Contains(key,StringComparison.Ordinal) || key.Contains(name,StringComparison.Ordinal))))
                return "имя каталога совпадает с зарегистрированной программой или издателем";
            if(installedPaths.Any(path=>String.Equals(path,folder.Path,StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
                folder.Path.StartsWith(path.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)))
                return "путь связан с установленной программой";
            return null;
        }
        internal static string PathKey(string path) {
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal) && path.Length>=7 && path[5]==':')
                path=path.Substring(4);
            return path.TrimEnd('\\','/');
        }
        sealed class Inventory {
            internal readonly HashSet<string> Names=new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> Paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        internal static string InstallPath(string value) {
            var path=(value??"").Trim().Trim('"');
            if(path.Length<=3 || path[1]!=':' || path[2]!='\\')return null;
            try {return Path.GetFullPath(path).TrimEnd('\\');}
            catch(ArgumentException error) {Trace.TraceWarning("Некорректный InstallLocation: {0}",error.Message);}
            catch(NotSupportedException error) {Trace.TraceWarning("Некорректный InstallLocation: {0}",error.Message);}
            catch(PathTooLongException error) {Trace.TraceWarning("Некорректный InstallLocation: {0}",error.Message);}
            catch(SecurityException error) {Trace.TraceWarning("Недоступный InstallLocation: {0}",error.Message);}
            return null;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
        static extern IntPtr OpenProcess(uint dwDesiredAccess,bool bInheritHandle,int dwProcessId);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern bool QueryFullProcessImageNameW(IntPtr hProcess,uint dwFlags,char[] lpExeName,ref int lpdwSize);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",ExactSpelling=true)]
        static extern bool CloseHandle(IntPtr hObject);

        static string TryReadProcessImagePath(int pid) {
            if(pid<=4)return null;
            IntPtr h=OpenProcess(0x1000u,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if(h==IntPtr.Zero)return null;
            try {
                var buf=System.Buffers.ArrayPool<char>.Shared.Rent(1024);
                try {
                    int len=buf.Length;
                    return QueryFullProcessImageNameW(h,0u,buf,ref len) && len>0
                        ?new string(buf,0,len)
                        :null;
                } finally {
                    System.Buffers.ArrayPool<char>.Shared.Return(buf);
                }
            } finally {
                CloseHandle(h);
            }
        }

        static void ActiveApps(Inventory inventory,CancellationToken token) {
            foreach(var process in Process.GetProcesses())using(process) {
                try {
                    string norm=Normal(process.ProcessName);
                    if(norm.Length>=3)inventory.Names.Add(norm);
                    var file=TryReadProcessImagePath(process.Id);
                    if(!String.IsNullOrEmpty(file))inventory.Paths.Add(PathKey(file));
                } catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            }
            var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
            foreach(var folder in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,
                Environment.SpecialFolder.StartMenu,Environment.SpecialFolder.CommonStartMenu}) {
                token.ThrowIfCancellationRequested();
                var dir=Environment.GetFolderPath(folder);
                if(!Directory.Exists(dir))continue;
                foreach(var link in Directory.EnumerateFiles(dir,"*.lnk",options)) {
                    token.ThrowIfCancellationRequested();
                    string norm=Normal(Path.GetFileNameWithoutExtension(link));
                    if(norm.Length>=3)inventory.Names.Add(norm);
                }
            }
        }
        static Inventory Installed(CancellationToken token,string excludeRegistryKey=null,string excludeScope=null) {
            var result=new Inventory();
            foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
                foreach(var view in Environment.Is64BitOperatingSystem?new[]{RegistryView.Registry64,RegistryView.Registry32}:new[]{RegistryView.Registry32}) {
                  string scopeLabel=hive==RegistryHive.CurrentUser?"HKCU":view==RegistryView.Registry64?"HKLM64":"HKLM32";
                  try {
                    using(var baseKey=RegistryKey.OpenBaseKey(hive,view))
                    using(var key=baseKey.OpenSubKey(Uninstall)) {
                        if(key==null)continue;
                        foreach(string name in key.GetSubKeyNames()) {
                            token.ThrowIfCancellationRequested();
                            if(!String.IsNullOrEmpty(excludeRegistryKey) &&
                                (String.IsNullOrEmpty(excludeScope) || String.Equals(excludeScope,scopeLabel,StringComparison.OrdinalIgnoreCase)) &&
                                String.Equals(name,excludeRegistryKey,StringComparison.OrdinalIgnoreCase))continue;
                            try {
                            using(var product=key.OpenSubKey(name)) {
                                if(product==null)continue;
                                foreach(var field in new[]{"DisplayName","Publisher"}) {
                                    string norm=Normal(product.GetValue(field) as string);
                                    if(norm.Length>=3)result.Names.Add(norm);
                                }
                                var path=InstallPath(product.GetValue("InstallLocation") as string);
                                if(path!=null)result.Paths.Add(path);
                            }
                            } catch(SecurityException error) {Trace.TraceWarning("Недоступный ключ Uninstall {0}: {1}",name,error.Message);}
                            catch(UnauthorizedAccessException error) {Trace.TraceWarning("Недоступный ключ Uninstall {0}: {1}",name,error.Message);}
                        }
                    }
                  } catch(SecurityException error) {Trace.TraceWarning("Недоступный раздел Uninstall {0}/{1}: {2}",hive,view,error.Message);}
                  catch(UnauthorizedAccessException error) {Trace.TraceWarning("Недоступный раздел Uninstall {0}/{1}: {2}",hive,view,error.Message);}
                }
            return result;
        }
        internal static void MeasureFolder(ScanEntry entry,CancellationToken token,int maxEntries=25000) {
            if(entry==null || String.IsNullOrWhiteSpace(entry.Path))return;
            long totalBytes=0;
            int fileCount=0;
            int visited=0;
            bool truncated=false;
            DateTime latest=entry.Written;
            var stats=new ScanTotals();
            try {
                foreach(var item in FastScanner.Walk(entry.Path,stats,token,false,false,DateTime.MinValue,true)) {
                    visited++;
                    if(visited>maxEntries) {
                        truncated=true;
                        break;
                    }
                    if(!item.Directory) {
                        totalBytes+=item.Length;
                        fileCount++;
                    }
                    if(item.Created>latest)latest=item.Created;
                    if(item.Written>latest) {
                        latest=item.Written;
                    }
                }
            } catch(OperationCanceledException) {
                throw;
            } catch(Exception error) {
                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                truncated=true;
                Trace.TraceWarning("MeasureFolder skipped {0}: {1}",entry.Path,error.Message);
            }
            entry.SizeBytes=totalBytes;
            entry.FileCount=fileCount;
            entry.LastWriteUtc=latest==DateTime.MinValue?entry.Written:latest;
            entry.SizeTruncated=truncated || stats.Skipped>0 || stats.Errors>0 || stats.RootUnavailable;
        }
        static string StripTrailingVersion(string name) {
            if(String.IsNullOrWhiteSpace(name))return "";
            string trimmed=name.Trim();
            int idx=trimmed.Length;
            while(idx>0) {
                char c=trimmed[idx-1];
                if(Char.IsDigit(c) || c=='.' || c=='-' || c=='_' || c==' ' || c=='v' || c=='V' || c=='(' || c==')')idx--;
                else break;
            }
            return idx>=3?trimmed.Substring(0,idx).Trim():trimmed;
        }
        static bool MatchesRemovedApp(string folderName,List<string> appTokens,string publisherToken,ICollection<string> otherInstalledNames) {
            string key=Normal(folderName);
            if(IsGenericOrProtectedKey(key,folderName))return false;
            foreach(string tok in appTokens) {
                if(tok.Length<3 || GenericInstallKeys.Contains(tok))continue;
                if(String.Equals(key,tok,StringComparison.Ordinal))return true;
                if(key.Length>=5 && tok.Length>=5 &&
                    (tok.StartsWith(key,StringComparison.Ordinal) || key.StartsWith(tok,StringComparison.Ordinal)))
                    return true;
            }
            if(!String.IsNullOrEmpty(publisherToken) && publisherToken.Length>=5 && !IsGenericOrProtectedKey(publisherToken,publisherToken)) {
                bool publisherStillUsed=otherInstalledNames!=null && otherInstalledNames.Any(n=>
                    n.Length>=4 && (n.Contains(publisherToken,StringComparison.Ordinal) || publisherToken.Contains(n,StringComparison.Ordinal)));
                if(!publisherStillUsed && String.Equals(key,publisherToken,StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
        internal static LeftoverScanResult ScanForRemovedApp(InstalledAppEntry app,CancellationToken token) {
            return ScanForRemovedApp(app,p=>false,token,null,null,null);
        }
        internal static LeftoverScanResult ScanForRemovedApp(InstalledAppEntry app,Func<string,bool> excluded,CancellationToken token,
            string[] rootsOverride=null,ICollection<string> otherInstalledNames=null,ICollection<string> otherInstalledPaths=null) {
            var totals=new ScanTotals();
            if(app==null)return new LeftoverScanResult([],totals);
            var appTokens=new List<string>();
            string fullDisp=Normal(app.DisplayName);
            if(!IsGenericOrProtectedKey(fullDisp,app.DisplayName))appTokens.Add(fullDisp);
            string baseDisp=Normal(StripTrailingVersion(app.DisplayName));
            if(!IsGenericOrProtectedKey(baseDisp,baseDisp) && !appTokens.Contains(baseDisp))appTokens.Add(baseDisp);
            if(!String.IsNullOrWhiteSpace(app.InstallLocation)) {
                string leaf=Path.GetFileName(app.InstallLocation.TrimEnd('\\','/'));
                string leafKey=Normal(leaf);
                if(leafKey.Length>=4 && !IsGenericOrProtectedKey(leafKey,leaf) && !appTokens.Contains(leafKey))
                    appTokens.Add(leafKey);
            }
            string pubToken=Normal(app.Publisher);
            if(IsGenericOrProtectedKey(pubToken,app.Publisher))pubToken="";
            if(appTokens.Count==0 && pubToken.Length<5)return new LeftoverScanResult([],totals);

            ICollection<string> names=otherInstalledNames;
            ICollection<string> paths=otherInstalledPaths;
            if(names==null || paths==null) {
                var inv=Installed(token,app.RegistryKeyName,app.Scope);
                ActiveApps(inv,token);
                if(names==null)names=inv.Names;
                if(paths==null)paths=inv.Paths;
            }
            var excludeFn=excluded??(p=>false);
            var roots=rootsOverride??Roots();
            var result=new List<ScanEntry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach(string root in roots) {
                if(String.IsNullOrWhiteSpace(root) || !Directory.Exists(root))continue;
                var rootTotals=new ScanTotals();
                foreach(var entry in FastScanner.Walk(root,rootTotals,token,true,false,DateTime.MinValue,true)) {
                    if(!entry.Directory || !entry.HasIdentity)continue;
                    if(excludeFn(entry.Path))continue;
                    if(IsProtected(entry.Name))continue;
                    if(CandidateRefusal(entry,names,paths,DateTime.MaxValue,true)!=null)continue;
                    if(!MatchesRemovedApp(entry.Name,appTokens,pubToken,names))continue;
                    if(!FileGuard.SafeDirectory(entry.Path))continue;
                    if(seen.Add(PathKey(entry.Path))) {
                        MeasureFolder(entry,token);
                        result.Add(entry);
                    }
                }
                totals.Visited+=rootTotals.Visited;
                totals.Skipped+=rootTotals.Skipped;
                totals.Errors+=rootTotals.Errors;
                if(rootTotals.RootUnavailable)totals.RootUnavailable=true;
                if(totals.FirstError==null && rootTotals.FirstError!=null)totals.FirstError=rootTotals.FirstError;
                foreach(string detail in rootTotals.Details)
                    if(totals.Details.Count<20)totals.Details.Add(detail);
            }
            return new LeftoverScanResult(result.OrderByDescending(x=>x.SizeBytes).ThenBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray(),totals);
        }
        static string[] Roots() {
            return new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.CommonApplicationData}.Select(x=>Environment.GetFolderPath(x))
                .Where(x=>!String.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal static ScanEntry[] Scan(Func<string,bool> excluded,CancellationToken token) {
            return ScanWithTotals(excluded,token).Candidates;
        }
        internal static LeftoverScanResult ScanWithTotals(Func<string,bool> excluded,CancellationToken token,string[] roots=null) {
            var inventory=Installed(token);
            ActiveApps(inventory,token);
            var cutoff=DateTime.UtcNow.AddDays(-90);
            var result=new List<ScanEntry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var totals=new ScanTotals();
            var candidates=new List<ScanEntry>();
            foreach(string root in roots??Roots()) {
                var rootTotals=new ScanTotals();
                foreach(var entry in FastScanner.Walk(root,rootTotals,token,true,false,DateTime.MinValue,true))
                    if(!excluded(entry.Path) && IsCandidate(entry,inventory.Names,inventory.Paths,cutoff) &&
                        seen.Add(PathKey(entry.Path))) {
                        candidates.Add(entry);
                    }
                totals.Visited+=rootTotals.Visited;
                totals.Skipped+=rootTotals.Skipped;
                totals.Errors+=rootTotals.Errors;
                if(rootTotals.RootUnavailable)totals.RootUnavailable=true;
                if(totals.FirstError==null && rootTotals.FirstError!=null)totals.FirstError=rootTotals.FirstError;
                foreach(string detail in rootTotals.Details)
                    if(totals.Details.Count<20)totals.Details.Add(detail);
            }
            if(candidates.Count>=3 && Environment.ProcessorCount>1) {
                System.Threading.Tasks.Parallel.ForEach(candidates,new System.Threading.Tasks.ParallelOptions {
                    CancellationToken=token,MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount,2,6)
                },entry=>MeasureFolder(entry,token));
            } else {
                foreach(var entry in candidates)MeasureFolder(entry,token);
            }
            foreach(var entry in candidates) {
                if(!entry.SizeTruncated && entry.LastWriteUtc<=cutoff)result.Add(entry);
                else totals.Skipped++;
            }
            return new LeftoverScanResult(result.OrderBy(x=>x.Path,StringComparer.OrdinalIgnoreCase).ToArray(),totals);
        }
        internal static LeftoverRecycleResult Quarantine(ScanEntry[] selected,Func<string,bool> excluded,CancellationToken token,
            Exclusions liveRules=null,QuarantineStore store=null,Action<int,int> onProgress=null,bool allowRecent=false) {
            using(var mutex=NamedMutex.Cleanup()) {
                bool acquired=false;
                try {
                    try {acquired=mutex.WaitOne(0);}
                    catch(AbandonedMutexException) {acquired=true;}
                    if(!acquired)throw new IOException("Другая операция очистки уже запущена.");
                    return QuarantineSelected(selected,excluded,token,liveRules,store??QuarantineStore.Default(),onProgress,allowRecent);
                } finally {if(acquired)mutex.ReleaseMutex();}
            }
        }
        internal static LeftoverRecycleResult Recycle(ScanEntry[] selected,Func<string,bool> excluded,CancellationToken token,Exclusions liveRules=null) {
            return Quarantine(selected,excluded,token,liveRules,QuarantineStore.Default());
        }
        static LeftoverRecycleResult QuarantineSelected(ScanEntry[] selected,Func<string,bool> excluded,CancellationToken token,
            Exclusions liveRules,QuarantineStore store,Action<int,int> onProgress,bool allowRecent) {
            var inventory=Installed(token);
            ActiveApps(inventory,token);
            var roots=new HashSet<string>(Roots(),StringComparer.OrdinalIgnoreCase);
            var programData=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var cutoff=DateTime.UtcNow.AddDays(-90);
            var result=new LeftoverRecycleResult(selected.Length);
            int processed=0;
            if(onProgress!=null && selected.Length>0)onProgress(0,selected.Length);
            foreach(var entry in selected) {
                if(token.IsCancellationRequested){result.Cancelled=true;break;}
                try {
                    string parent=Path.GetDirectoryName(entry.Path);
                    if(!roots.Contains(parent))throw new IOException("каталог находится за пределами проверяемых папок");
                    if(excluded(entry.Path))throw new IOException("каталог добавлен в исключения");
                    var refusal=CandidateRefusal(entry,inventory.Names,inventory.Paths,cutoff,allowRecent);
                    if(refusal!=null)throw new IOException(refusal);
                    if(!allowRecent && Directory.GetLastWriteTimeUtc(entry.Path)>=cutoff)
                        throw new IOException("каталог изменён менее 90 дней назад");
                    Func<Exclusions.CompiledRules,bool> move=rules=>{
                        int count=0;
                        store.QuarantineDirectory(entry,item=>{
                            count++;
                            if(count>50000)throw new IOException("превышен предел проверки в 50 000 объектов");
                            if(!allowRecent && (item.Written>=cutoff || item.Created>=cutoff))
                                throw new IOException("объект создан или изменён менее 90 дней назад: "+item.Path);
                            if(excluded(item.Path) || (rules!=null && rules.Matches(item.Path)))
                                throw new IOException("объект добавлен в исключения: "+item.Path);
                        },token);
                        return true;
                    };
                    string liveRefusal=null;
                    bool moved=liveRules==null?move(null):liveRules.Execute(entry.Path,move,out liveRefusal);
                    if(moved)result.Moved.Add(entry.Path);
                    else result.Reasons.Add("«"+entry.Path+"»: "+(liveRefusal??"Не удалось перенести папку в корзину приложения"));
                } catch(OperationCanceledException) {
                    if(!token.IsCancellationRequested)throw;
                    result.Cancelled=true;
                    break;
                } catch(Exception error) {
                    if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception))throw;
                    bool inProgramData=String.Equals(Path.GetDirectoryName(entry.Path),programData,StringComparison.OrdinalIgnoreCase);
                    RecordFailure(result,error,inProgramData,entry.Path);
                    System.Diagnostics.Trace.TraceWarning(error.Message);
                }
                processed++;
                if(onProgress!=null)onProgress(processed,selected.Length);
            }
            return result;
        }

        internal static void RecordFailure(LeftoverRecycleResult result,Exception error,bool inProgramData,string path=null) {
            var cause=error.GetBaseException();
            var win32=cause as Win32Exception;
            int code=win32==null?cause.HResult:win32.NativeErrorCode;
            string reason;
            switch(unchecked((uint)code)) {
                case 5: case 0x80070005: case 0x800702e4: case 0x80270002: case 0x80270021: case 0x80270022:
                    if(inProgramData)result.ProgramDataDenied=true;
                    reason=inProgramData?"отказ в доступе к ProgramData":"отказ в доступе";
                    break;
                case 32: case 33: case 0x80070020: case 0x80070021: case 0x80270027: case 0x80270028:
                    if(!String.IsNullOrEmpty(error.Message) && error.Message.Contains("Занят процессом:",StringComparison.Ordinal)) {
                        string lockMsg=error.Message.TrimEnd('.');
                        result.Reasons.Add(path==null?lockMsg:"«"+path+"»: "+lockMsg);
                        return;
                    }
                    reason="папка или файл заняты другим процессом";
                    break;
                case 2: case 3: case 0x80070002: case 0x80070003: case 0x80270023:
                    reason="папка или файл больше не найдены";
                    break;
                default:
                    reason=error.Message.TrimEnd('.');
                    result.Reasons.Add(path==null?reason:"«"+path+"»: "+reason);
                    return;
            }
            result.Reasons.Add(path==null?reason:"«"+path+"»: "+reason+" ("+cause.Message.TrimEnd('.')+")");
        }

        static readonly byte[] ShellLinkClsid=[0x01,0x14,0x02,0x00,0x00,0x00,0x00,0x00,0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46];

        static string ExpandSafeShortcutEnv(string raw) {
            if(string.IsNullOrWhiteSpace(raw)||!raw.Contains('%'))return raw;
            var map=new (string Token,string Value)[]{
                ("%ProgramFiles%",Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)),
                ("%ProgramFiles(x86)%",Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)),
                ("%LOCALAPPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                ("%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
                ("%SystemRoot%",Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
                ("%WINDIR%",Environment.GetFolderPath(Environment.SpecialFolder.Windows)),
                ("%USERPROFILE%",Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            };
            string s=raw;
            foreach(var (tok,val) in map) {
                if(!string.IsNullOrEmpty(val))s=s.Replace(tok,val,StringComparison.OrdinalIgnoreCase);
            }
            // Fail closed if unexpanded environment variables remain.
            return s.Contains('%')?null:s;
        }

        static string ReadNullTerminatedUnicode(ReadOnlySpan<byte> slice) {
            int end=0;
            while(end+1<slice.Length&&(slice[end]!=0||slice[end+1]!=0))end+=2;
            return end>0?System.Text.Encoding.Unicode.GetString(slice[..end]):null;
        }

        static string ReadNullTerminatedAsciiOnly(ReadOnlySpan<byte> slice) {
            int end=0;
            while(end<slice.Length&&slice[end]!=0) {
                // Fail closed on non-ASCII ANSI bytes when no Unicode path is present (avoid codepage false positives).
                if(slice[end]>=0x80)return null;
                end++;
            }
            return end>0?System.Text.Encoding.ASCII.GetString(slice[..end]):null;
        }

        internal static bool TryResolveLocalShortcutTarget(ReadOnlySpan<byte> data,out string targetPath) {
            targetPath=null;
            if(data.Length<76)return false;
            if(BitConverter.ToUInt32(data[..4])!=0x4Cu)return false;
            if(!data.Slice(4,16).SequenceEqual(ShellLinkClsid))return false;
            uint flags=BitConverter.ToUInt32(data.Slice(20,4));
            // Skip MSI advertised shortcuts (HasDarwinID).
            if((flags&0x1000u)!=0)return false;
            bool isUnicode=(flags&0x80u)!=0;
            int pos=76;
            if((flags&0x01u)!=0) { // HasLinkTargetIDList
                if(pos+2>data.Length)return false;
                ushort idListSize=BitConverter.ToUInt16(data.Slice(pos,2));
                if(pos+2+idListSize>data.Length)return false;
                pos+=2+idListSize;
            }

            string linkInfoPath=null;
            if((flags&0x02u)!=0) { // HasLinkInfo
                if(pos+28>data.Length)return false;
                int infoStart=pos;
                int infoSize=BitConverter.ToInt32(data.Slice(infoStart,4));
                int headerSize=BitConverter.ToInt32(data.Slice(infoStart+4,4));
                if(infoSize<28||headerSize<28||infoStart+infoSize>data.Length)return false;
                uint infoFlags=BitConverter.ToUInt32(data.Slice(infoStart+8,4));
                // Reject network/UNC shortcuts immediately.
                if((infoFlags&0x02u)!=0)return false;
                if((infoFlags&0x01u)!=0) {
                    // Check VolumeID.DriveType when present: require DRIVE_FIXED (3) so USB/CD-ROM never false-positive.
                    int volOff=BitConverter.ToInt32(data.Slice(infoStart+12,4));
                    if(volOff>=headerSize&&volOff+8<=infoSize) {
                        uint driveType=BitConverter.ToUInt32(data.Slice(infoStart+volOff+4,4));
                        if(driveType!=0&&driveType!=3)return false;
                    }
                    string basePath=null,suffix=null;
                    if(headerSize>=36&&infoSize>=36) {
                        int uniOff=BitConverter.ToInt32(data.Slice(infoStart+28,4));
                        if(uniOff>=headerSize&&uniOff<infoSize)basePath=ReadNullTerminatedUnicode(data.Slice(infoStart+uniOff,infoSize-uniOff));
                        int sufUniOff=BitConverter.ToInt32(data.Slice(infoStart+32,4));
                        if(sufUniOff>=headerSize&&sufUniOff<infoSize)suffix=ReadNullTerminatedUnicode(data.Slice(infoStart+sufUniOff,infoSize-sufUniOff));
                    }
                    if(string.IsNullOrEmpty(basePath)) {
                        int ansiOff=BitConverter.ToInt32(data.Slice(infoStart+16,4));
                        if(ansiOff>=headerSize&&ansiOff<infoSize)basePath=ReadNullTerminatedAsciiOnly(data.Slice(infoStart+ansiOff,infoSize-ansiOff));
                        int sufOff=BitConverter.ToInt32(data.Slice(infoStart+24,4));
                        if(sufOff>=headerSize&&sufOff<infoSize)suffix=ReadNullTerminatedAsciiOnly(data.Slice(infoStart+sufOff,infoSize-sufOff));
                    }
                    if(!string.IsNullOrWhiteSpace(basePath)) {
                        linkInfoPath=string.IsNullOrWhiteSpace(suffix)?basePath:Path.Combine(basePath,suffix.TrimStart('\\'));
                    }
                }
                pos=infoStart+infoSize;
            }

            // Walk StringData (NameString, RelativePath, WorkingDir, CommandLineArguments, IconLocation).
            static bool ReadStringData(ReadOnlySpan<byte> buf,ref int offset,uint linkFlags,uint bit,bool unicode,out string val) {
                val=null;
                if((linkFlags&bit)==0)return true;
                if(offset+2>buf.Length)return false;
                ushort chars=BitConverter.ToUInt16(buf.Slice(offset,2));
                offset+=2;
                int byteLen=unicode?chars*2:chars;
                if(offset+byteLen>buf.Length)return false;
                if(byteLen>0) {
                    val=unicode?System.Text.Encoding.Unicode.GetString(buf.Slice(offset,byteLen))
                        :ReadNullTerminatedAsciiOnly(buf.Slice(offset,byteLen));
                }
                offset+=byteLen;
                return true;
            }
            string relPath=null,workDir=null;
            bool stringDataOk=
                ReadStringData(data,ref pos,flags,0x04u,isUnicode,out _) &&
                ReadStringData(data,ref pos,flags,0x08u,isUnicode,out relPath) &&
                ReadStringData(data,ref pos,flags,0x10u,isUnicode,out workDir) &&
                ReadStringData(data,ref pos,flags,0x20u,isUnicode,out _) &&
                ReadStringData(data,ref pos,flags,0x40u,isUnicode,out _);

            // Walk ExtraData blocks to detect DarwinDataBlock (skip) or EnvironmentVariableDataBlock (0xA0000001).
            string envTarget=null;
            if(stringDataOk) {
                int blocks=0;
                while(pos+4<=data.Length&&blocks++<32) {
                    int blockSize=BitConverter.ToInt32(data.Slice(pos,4));
                    if(blockSize<4)break; // Terminal block
                    if(blockSize<8||pos+blockSize>data.Length)break;
                    uint sig=BitConverter.ToUInt32(data.Slice(pos+4,4));
                    if(sig==0xA0000006u)return false; // DarwinDataBlock (MSI advertised)
                    if(sig==0xA0000001u&&blockSize>=788) { // EnvironmentVariableDataBlock
                        string uni=ReadNullTerminatedUnicode(data.Slice(pos+268,520));
                        string ascii=string.IsNullOrEmpty(uni)?ReadNullTerminatedAsciiOnly(data.Slice(pos+8,260)):null;
                        envTarget=ExpandSafeShortcutEnv(uni??ascii);
                    }
                    pos+=blockSize;
                }
            }

            string candidate=envTarget??linkInfoPath;
            if(string.IsNullOrWhiteSpace(candidate)&&!string.IsNullOrWhiteSpace(workDir)&&!string.IsNullOrWhiteSpace(relPath)) {
                string expandedWork=ExpandSafeShortcutEnv(workDir);
                if(!string.IsNullOrWhiteSpace(expandedWork)&&FileGuard.IsAbsoluteDrivePath(expandedWork)&&
                   !relPath.StartsWith("\\\\",StringComparison.Ordinal)) {
                    try{candidate=Path.GetFullPath(Path.Combine(expandedWork,relPath));}catch{candidate=null;}
                }
            }
            if(string.IsNullOrWhiteSpace(candidate))return false;
            candidate=ExpandSafeShortcutEnv(candidate.Trim());
            if(string.IsNullOrWhiteSpace(candidate)||!FileGuard.IsAbsoluteDrivePath(candidate))return false;
            if(candidate.Any(char.IsControl))return false;
            targetPath=candidate;
            return true;
        }

        internal static bool IsFixedReadyDrive(string path) {
            if(string.IsNullOrWhiteSpace(path)||path.Length<3||path[1]!=':')return false;
            try {
                var d=new DriveInfo(path[..3]);
                return d.DriveType==DriveType.Fixed&&d.IsReady;
            } catch {return false;}
        }

        static bool IsProtectedTargetPath(string targetPath) {
            if(string.IsNullOrWhiteSpace(targetPath))return true;
            string win=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(!string.IsNullOrEmpty(win)&&ProtectedPaths.IsUnderRoot(targetPath,win))return true;
            string norm=targetPath.ToLowerInvariant();
            if(norm.Contains(@"\windowsapps\",StringComparison.Ordinal)||
               norm.Contains(@"\common files\",StringComparison.Ordinal))return true;
            foreach(var seg in targetPath.Split('\\',StringSplitOptions.RemoveEmptyEntries)) {
                if(seg.Length==2&&seg[1]==':')continue;
                if(IsProtected(seg))return true;
            }
            return false;
        }

        internal static DeadShortcutEntry[] ScanDeadShortcuts(Func<string,bool> excluded,CancellationToken token,
            string[] shortcutRootsOverride=null,Func<string,bool> targetExistsOverride=null,Func<string,bool> driveReadyOverride=null) {
            var roots=shortcutRootsOverride??new[]{
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            }.Where(x=>!string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var existsFn=targetExistsOverride??(p=>File.Exists(p)||Directory.Exists(p));
            var driveFn=driveReadyOverride??IsFixedReadyDrive;
            var results=new List<DeadShortcutEntry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach(var root in roots) {
                if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root)||!FileGuard.SafeDirectory(root))continue;
                var totals=new ScanTotals();
                foreach(var entry in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue,true)) {
                    token.ThrowIfCancellationRequested();
                    if(entry.Directory||!entry.HasIdentity||entry.CloudOnly)continue;
                    if(!entry.Name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))continue;
                    if(entry.Length is <76 or >262144)continue;
                    if(excluded!=null&&excluded(entry.Path))continue;
                    if(!seen.Add(PathKey(entry.Path)))continue;
                    try {
                        using var opened=FileGuard.OpenRegularRead(entry.Path);
                        if(opened.Stream.Length is <76 or >262144)continue;
                        var bytes=new byte[opened.Stream.Length];
                        opened.Stream.ReadExactly(bytes);
                        if(!TryResolveLocalShortcutTarget(bytes,out var target))continue;
                        if(!driveFn(target))continue;
                        if(IsProtectedTargetPath(target))continue;
                        if(existsFn(target))continue;
                        entry.SizeBytes=entry.Length;
                        entry.FileCount=1;
                        entry.LastWriteUtc=entry.Written;
                        results.Add(new DeadShortcutEntry(entry,target));
                    } catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception) {
                        continue;
                    }
                }
            }
            return results.OrderBy(x=>x.Shortcut.Path,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static readonly HashSet<string> SystemShellHosts=new(StringComparer.OrdinalIgnoreCase){
            "rundll32.exe","cmd.exe","powershell.exe","pwsh.exe","explorer.exe","mshta.exe","wscript.exe","cscript.exe","msiexec.exe","conhost.exe","svchost.exe"
        };

        internal static bool TryExtractCommandExecutable(string command,out string exePath) {
            exePath=null;
            if(string.IsNullOrWhiteSpace(command))return false;
            string s=command.Trim();
            if(s.StartsWith("\\\\",StringComparison.Ordinal)||s.Contains("://",StringComparison.Ordinal))return false;
            string raw;
            if(s[0]=='"') {
                int end=s.IndexOf('"',1);
                if(end<=1)return false;
                raw=s.Substring(1,end-1);
            } else {
                int exeIdx=s.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
                if(exeIdx<=0)return false;
                raw=s.Substring(0,exeIdx+4);
            }
            if(raw.Contains('%',StringComparison.Ordinal)) {
                try{raw=Environment.ExpandEnvironmentVariables(raw);}catch{return false;}
            }
            if(!FileGuard.IsAbsoluteDrivePath(raw))return false;
            if(!raw.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return false;
            string fileName=Path.GetFileName(raw);
            if(string.IsNullOrEmpty(fileName)||SystemShellHosts.Contains(fileName))return false;
            exePath=raw;
            return true;
        }

        internal static DeadAssociationEntry[] ScanDeadAssociations(
            IEnumerable<(string Kind,string Name,string SubKey,string Command)> entriesOverride=null,
            Func<string,bool> targetExistsOverride=null,
            Func<string,bool> driveReadyOverride=null) {
            var existsFn=targetExistsOverride??File.Exists;
            var driveFn=driveReadyOverride??IsFixedReadyDrive;
            var results=new List<DeadAssociationEntry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IEnumerable<(string Kind,string Name,string SubKey,string Command)> EnumerateHkcuClasses() {
                using var classes=Registry.CurrentUser.OpenSubKey(@"Software\Classes",false);
                if(classes==null)yield break;
                foreach(string name in classes.GetSubKeyNames().Take(2048)) {
                    if(string.IsNullOrWhiteSpace(name)||name.StartsWith("AppX",StringComparison.OrdinalIgnoreCase)||
                       name.StartsWith("ms-",StringComparison.OrdinalIgnoreCase)||name.StartsWith("CLSID",StringComparison.OrdinalIgnoreCase))continue;
                    using var sub=classes.OpenSubKey(name,false);
                    if(sub==null)continue;
                    bool isUrl=sub.GetValue("URL Protocol")!=null;
                    using var cmdKey=sub.OpenSubKey(@"shell\open\command",false);
                    string cmd=cmdKey?.GetValue(null,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if(string.IsNullOrWhiteSpace(cmd))continue;
                    string kind=isUrl?"url-protocol":name.StartsWith('.')?"file-extension":"open-with";
                    yield return (kind,name,@"Software\Classes\"+name,cmd);
                }
            }

            foreach(var item in entriesOverride??EnumerateHkcuClasses()) {
                if(string.IsNullOrWhiteSpace(item.Name)||string.IsNullOrWhiteSpace(item.SubKey))continue;
                if(item.Name.StartsWith("AppX",StringComparison.OrdinalIgnoreCase)||item.Name.StartsWith("ms-",StringComparison.OrdinalIgnoreCase))continue;
                if(IsProtected(item.Name))continue;
                if(!TryExtractCommandExecutable(item.Command,out var exePath))continue;
                if(!driveFn(exePath))continue;
                if(IsProtectedTargetPath(exePath))continue;
                if(existsFn(exePath))continue;
                if(!seen.Add(item.SubKey))continue;
                results.Add(new DeadAssociationEntry(item.Kind,SupportDiagnostics.DisplayLine(item.Name),item.SubKey,exePath,item.Command));
                if(results.Count>=256)break;
            }
            return results.OrderBy(x=>x.SubKey,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal sealed record AssociationRemovalOutcome(bool Removed,string Reason,string BackupPath,string Sha256);

        internal static bool IsAssociationCommandKey(string key){
            const string prefix=@"Software\Classes\";
            if(key==null||!key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return false;
            string name=key[prefix.Length..];
            // Extension mappings, GUIDs and system associations are intentionally read-only.
            return System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[\p{L}\d][\p{L}\d_.-]{2,95}\z")
                &&!name.StartsWith("AppX",StringComparison.OrdinalIgnoreCase)
                &&!name.StartsWith("ms-",StringComparison.OrdinalIgnoreCase)
                &&!IsProtected(name);
        }

        internal static bool IsSafeAssociationCommand(string command,out string exe){
            exe=null;
            return command is {Length:>0 and <=2048}&&!command.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)
                &&TryExtractCommandExecutable(command,out exe)&&!IsProtectedTargetPath(exe);
        }

        internal static string BuildAssociationRegBackup(string subKey,string defaultCommand,bool isUrlProtocol) {
            string Esc(string s)=>(s??"").Replace("\\","\\\\").Replace("\"","\\\"");
            var sb=new System.Text.StringBuilder(256);
            sb.Append("Windows Registry Editor Version 5.00\r\n\r\n");
            sb.Append("[HKEY_CURRENT_USER\\").Append(subKey).Append("\\shell\\open\\command]\r\n");
            sb.Append("@=\"").Append(Esc(defaultCommand)).Append("\"\r\n\r\n");
            return sb.ToString();
        }

        internal static bool VerifyAssociationRegBackup(string content,string subKey,string expectedSha256) {
            if(string.IsNullOrWhiteSpace(content)||string.IsNullOrWhiteSpace(subKey)||string.IsNullOrWhiteSpace(expectedSha256))return false;
            if(!content.StartsWith("Windows Registry Editor Version 5.00",StringComparison.Ordinal))return false;
            if(!content.Contains("[HKEY_CURRENT_USER\\"+subKey+"\\shell\\open\\command]",StringComparison.OrdinalIgnoreCase))return false;
            byte[] utf16=System.Text.Encoding.Unicode.GetBytes(content);
            string actual=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(utf16));
            return string.Equals(actual,expectedSha256,StringComparison.OrdinalIgnoreCase);
        }

        internal static AssociationRemovalOutcome RemoveDeadAssociationWithBackup(
            DeadAssociationEntry entry,
            string backupDir,
            Func<string,(bool Exists,string Command,bool IsUrl)> readCurrentState,
            Action<string> deleteKeyAction,
            Action<string,string> recordBackup=null,
            Func<string,bool> targetStillMissing=null) {
            if(entry==null||string.IsNullOrWhiteSpace(entry.SubKey)||string.IsNullOrWhiteSpace(backupDir)||readCurrentState==null||deleteKeyAction==null)
                return new(false,"invalid-input",null,null);
            if(!IsAssociationCommandKey(entry.SubKey)||IsProtected(entry.Name))
                return new(false,"protected-key",null,null);
            var cur=readCurrentState(entry.SubKey);
            if(!cur.Exists||string.IsNullOrWhiteSpace(cur.Command))return new(false,"stale-missing",null,null);
            if(!IsSafeAssociationCommand(cur.Command,out var curExe)||!string.Equals(curExe,entry.TargetPath,StringComparison.OrdinalIgnoreCase)||
                entry.Command!=null&&cur.Command!=entry.Command||targetStillMissing?.Invoke(curExe)==false)
                return new(false,"stale-changed",null,null);

            string regText=BuildAssociationRegBackup(entry.SubKey,cur.Command,cur.IsUrl);
            byte[] utf16=System.Text.Encoding.Unicode.GetBytes("\uFEFF"+regText);
            string sha=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(utf16.AsSpan(2)));
            FileGuard.CreateSettingsDirectory(backupDir);
            string backupPath=Path.Combine(backupDir,"restore-"+Guid.NewGuid().ToString("N")+".reg");
            FileGuard.WriteNewExport(backupPath,".reg",s=>s.Write(utf16));
            using var backup=FileGuard.OpenRegularRead(backupPath);
            var actual=new byte[utf16.Length];
            backup.Stream.ReadExactly(actual);
            if(backup.Stream.Length!=actual.Length||!actual.AsSpan().SequenceEqual(utf16)||
                !VerifyAssociationRegBackup(System.Text.Encoding.Unicode.GetString(actual.AsSpan(2)),entry.SubKey,sha))
                return new(false,"backup-verify-failed",backupPath,sha);

            recordBackup?.Invoke(backupPath,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actual)));
            if(readCurrentState(entry.SubKey)!=cur||targetStillMissing?.Invoke(curExe)==false)
                return new(false,"stale-changed",backupPath,sha);
            deleteKeyAction(entry.SubKey);
            return new(true,"ok",backupPath,sha);
        }
    }
}
