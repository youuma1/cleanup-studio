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

    internal static class LeftoverScanner {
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

        internal static bool TryResolveLocalShortcutTarget(ReadOnlySpan<byte> data,out string targetPath) {
            targetPath=null;
            if(data.Length<76)return false;
            if(BitConverter.ToUInt32(data[..4])!=0x4Cu)return false;
            if(!data.Slice(4,16).SequenceEqual(ShellLinkClsid))return false;
            uint flags=BitConverter.ToUInt32(data.Slice(20,4));
            // Skip MSI advertised shortcuts (HasDarwinID) and shortcuts without LinkInfo.
            if((flags&0x1000u)!=0||(flags&0x02u)==0)return false;
            int pos=76;
            if((flags&0x01u)!=0) { // HasLinkTargetIDList
                if(pos+2>data.Length)return false;
                ushort idListSize=BitConverter.ToUInt16(data.Slice(pos,2));
                pos+=2+idListSize;
            }
            if(pos+28>data.Length)return false;
            int infoStart=pos;
            int infoSize=BitConverter.ToInt32(data.Slice(infoStart,4));
            int headerSize=BitConverter.ToInt32(data.Slice(infoStart+4,4));
            if(infoSize<28||headerSize<28||infoStart+infoSize>data.Length)return false;
            uint infoFlags=BitConverter.ToUInt32(data.Slice(infoStart+8,4));
            // Only local volume paths; skip network/UNC targets.
            if((infoFlags&0x01u)==0||(infoFlags&0x02u)!=0)return false;

            string raw=null;
            if(headerSize>=36) {
                int uniOff=BitConverter.ToInt32(data.Slice(infoStart+28,4));
                if(uniOff>=headerSize&&uniOff<infoSize) {
                    int start=infoStart+uniOff;
                    int end=start;
                    while(end+1<infoStart+infoSize&&(data[end]!=0||data[end+1]!=0))end+=2;
                    if(end>start)raw=System.Text.Encoding.Unicode.GetString(data.Slice(start,end-start));
                }
            }
            if(string.IsNullOrEmpty(raw)) {
                int ansiOff=BitConverter.ToInt32(data.Slice(infoStart+16,4));
                if(ansiOff>=headerSize&&ansiOff<infoSize) {
                    int start=infoStart+ansiOff;
                    int end=start;
                    while(end<infoStart+infoSize&&data[end]!=0)end++;
                    if(end>start)raw=System.Text.Encoding.UTF8.GetString(data.Slice(start,end-start));
                }
            }
            if(string.IsNullOrWhiteSpace(raw)||!FileGuard.IsAbsoluteDrivePath(raw))return false;
            if(raw.Any(char.IsControl))return false;
            targetPath=raw.Trim();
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
    }
}
