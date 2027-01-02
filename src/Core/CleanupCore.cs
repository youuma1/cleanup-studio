using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;


namespace CleanupStudio {
    internal enum CleanupOutcome { Completed, Partial, Cancelled }
    internal sealed class CleanupPlan {
        public string Id {get;set;}
        public string Name {get;set;}
        public string Group {get;set;}
        public string Mode {get;set;}
        public CleanupProfile Profile {get;set;}
        public string[] Process {get;set;}
        public string[] Roots {get;set;}
        public ScanEntry[] Items {get;set;}
        public string[] Blocking {get;set;}
        public string[] SkippedRoots {get;set;}
        public string[] Details {get;set;}
        public long Bytes {get;set;}
        public int FileCount {get;set;}
        public long Errors {get;set;}
        public bool Busy {get;set;}
        public bool Limited {get;set;}
        public bool Recommended {get;set;}
        public bool SystemCache {get;set;}
        public DateTime Cutoff {get;set;}
    }
    internal sealed class CategoryResult {
        public string Category {get;set;}
        public int DeletedFiles {get;set;}
        public int DeletedDirectories {get;set;}
        public int Deleted {get{return DeletedFiles+DeletedDirectories;}}
        public int Skipped {get;set;}
        public int Failed {get;set;}
        public long Bytes {get;set;}
        public string FirstError {get;set;}
        public bool IncompleteScan {get;set;}
    }
    internal sealed class CleanupResult {
        public DateTime TimestampUtc {get;set;}
        public bool Cancelled {get;set;}
        public List<CategoryResult> Categories {get;set;}
        public long FreeBytesBefore {get;set;}
        public long FreeBytesAfter {get;set;}
        public bool HasDiskDelta {get;set;}
        internal long DiskDeltaBytes {get{return HasDiskDelta?FreeBytesAfter-FreeBytesBefore:0;}}
        public string LogStatus {get;set;}
        internal bool LogFailed {get;set;}
        internal CleanupOutcome Outcome {get{return Cancelled?CleanupOutcome.Cancelled:
            Categories.Any(x=>x.Skipped>0 || x.Failed>0 || x.IncompleteScan)?CleanupOutcome.Partial:CleanupOutcome.Completed;}}
        public string State {get{return Outcome==CleanupOutcome.Cancelled?"Отменено":
            Outcome==CleanupOutcome.Partial?"Очищено частично":"Очистка завершена";}}
    }
    internal sealed class CleanupCore {
        readonly string local, roaming, profile, catalogProfile;
        readonly Func<string,IEnumerable<string>> enumerateProfiles;
        sealed class Category {
            internal string Id, Name, Group, Mode;
            internal CleanupProfile Profile;
            internal string[] Roots, Processes, Extensions;
            internal readonly List<string> SkippedRoots=new List<string>();
            internal string DiscoveryError;
            internal int Days;
            internal bool Recommended;
            internal bool SystemCache;
        }
        internal CleanupCore(string localPath,string roamingPath,Func<string,IEnumerable<string>> enumerateProfiles=null,string userProfile=null) {
            local=localPath;roaming=roamingPath;
            this.enumerateProfiles=enumerateProfiles??Directory.EnumerateDirectories;
            string realProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string realLocal=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            profile=String.IsNullOrEmpty(userProfile)?realProfile:userProfile;
            if(!String.IsNullOrEmpty(userProfile))catalogProfile=userProfile;
            else if(!String.IsNullOrEmpty(localPath) && !String.IsNullOrEmpty(realLocal) &&
                String.Equals(localPath.TrimEnd('\\'),realLocal.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                catalogProfile=realProfile;
            else catalogProfile=null;
        }
        static readonly string[] NoNames=[];
        static readonly string[] TempExts=[".tmp",".temp"];
        internal static bool Inside(string path,string folder) {
            if(String.IsNullOrEmpty(path) || String.IsNullOrEmpty(folder))return false;
            string cleanPath=FileGuard.StripExtendedPrefix(path);
            string cleanFolder=FileGuard.StripExtendedPrefix(folder).TrimEnd('\\')+"\\";
            return cleanPath.StartsWith(cleanFolder,StringComparison.OrdinalIgnoreCase);
        }
        internal static HashSet<string> CaptureSessionProcessNames() {
            var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int sessionId;
            using(var current=Process.GetCurrentProcess())sessionId=current.SessionId;
            Process[] all;
            try {all=Process.GetProcesses();}
            catch(Win32Exception) {return active;}
            catch(InvalidOperationException) {return active;}
            foreach(var process in all) {
                try {
                    if(process.SessionId==sessionId && !String.IsNullOrEmpty(process.ProcessName))
                        active.Add(process.ProcessName);
                } catch(Win32Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                catch(InvalidOperationException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                finally {process.Dispose();}
            }
            return active;
        }
        static string[] MatchBlockingNames(string[] names,HashSet<string> activeSessionProcesses) {
            if(names==null || names.Length==0 || activeSessionProcesses==null || activeSessionProcesses.Count==0)return NoNames;
            List<string> matched=null;
            for(int i=0;i<names.Length;i++) {
                string name=names[i];
                if(!String.IsNullOrEmpty(name) && activeSessionProcesses.Contains(name)) {
                    matched??=new List<string>(names.Length);
                    matched.Add(name);
                }
            }
            return matched==null?NoNames:matched.ToArray();
        }
        internal static string[] BlockingNames(string[] names) {
            var result=new List<string>();
            int sessionId;
            using(var current=Process.GetCurrentProcess())sessionId=current.SessionId;
            foreach(string name in names) {
                var processes=Process.GetProcessesByName(name);
                try {
                    foreach(var process in processes) {
                        try {
                            if(process.SessionId==sessionId) {result.Add(name);break;}
                        } catch(Win32Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                        catch(InvalidOperationException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                    }
                } finally {foreach(var process in processes)process.Dispose();}
            }
            return result.ToArray();
        }
        IEnumerable<Category> Categories(CancellationToken token) {
            foreach(var rule in CleanupCatalog.Rules) {
                var resolved=CleanupCatalog.Resolve(rule,local,roaming,catalogProfile,enumerateProfiles,token);
                var category=new Category {
                    Id=rule.Id,
                    Name=rule.Name,
                    Group=rule.Group,
                    Profile=rule.Profile,
                    Roots=resolved.Roots,
                    Processes=rule.BlockingProcesses??NoNames,
                    Extensions=rule.Extensions??NoNames,
                    Days=rule.Days,
                    Mode=rule.Mode??"",
                    Recommended=rule.DefaultChecked,
                    DiscoveryError=resolved.DiscoveryError
                };
                if(resolved.SkippedRoots.Count>0)category.SkippedRoots.AddRange(resolved.SkippedRoots);
                yield return category;
            }
        }
        static string WindowsCacheRoot(string relative) {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),relative);
        }
        static bool IsSystemCacheRoot(string path) {
            return Elevated() && SystemCache(path);
        }
        static bool SystemCache(string path) {
            return String.Equals(path,WindowsCacheRoot("Temp"),StringComparison.OrdinalIgnoreCase) ||
                String.Equals(path,WindowsCacheRoot(@"SoftwareDistribution\Download"),StringComparison.OrdinalIgnoreCase);
        }
        static bool Elevated() {
            using(var identity=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        static bool WindowsUpdateActive() {
            foreach(var name in new[]{"wuauserv","BITS","DoSvc"}) {
                if(UpdateServiceActive(name))return true;
            }
            return false;
        }
        [StructLayout(LayoutKind.Sequential,Size=28)]
        struct SERVICE_STATUS {
            internal uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
        }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern IntPtr OpenSCManagerW(string machine,string database,uint access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern IntPtr OpenServiceW(IntPtr manager,string name,uint access);
        [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true)]
        static extern bool QueryServiceStatus(IntPtr service,out SERVICE_STATUS status);
        [DllImport("advapi32.dll",ExactSpelling=true,SetLastError=true)]
        static extern bool CloseServiceHandle(IntPtr handle);

        internal static int ServiceStatusStructSize=>Marshal.SizeOf<SERVICE_STATUS>();

        internal static bool UpdateServiceActive(string name) {
            if(String.IsNullOrEmpty(name))return true;
            try {
                IntPtr scm=OpenSCManagerW(null,null,0x0001u); // SC_MANAGER_CONNECT
                if(scm==IntPtr.Zero)return true;
                try {
                    IntPtr svc=OpenServiceW(scm,name,0x0004u); // SERVICE_QUERY_STATUS
                    if(svc==IntPtr.Zero)return Marshal.GetLastWin32Error()!=1060; // ERROR_SERVICE_DOES_NOT_EXIST
                    try {
                        if(!QueryServiceStatus(svc,out var status))return true;
                        return status.CurrentState!=1u; // SERVICE_STOPPED
                    } finally {CloseServiceHandle(svc);}
                } finally {CloseServiceHandle(scm);}
            } catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException) {
                return true;
            }
        }
        internal CleanupPlan[] Scan(Func<string,bool> protectedPath,CancellationToken cancel,bool ignoreProcesses=false,
            bool includeSystem=false,bool cachesOnly=false,ISet<string> retainedCategories=null,CleanupProfile? profileFilter=null,Action<string> progress=null,Action<int,int,long,string> onStep=null) {
            var categories=Categories(cancel);
            if(includeSystem && Elevated())categories=categories.Concat(new[]{
                new Category{Id="windows-temp",Name="Временные файлы Windows",Group=CleanupGroups.System,Profile=CleanupProfile.Basic,
                    Roots=new[]{WindowsCacheRoot("Temp")},Processes=NoNames,Extensions=TempExts,Mode="",Days=14,SystemCache=true},
                new Category{Id="windows-update-cache",Name="Кэш загрузок Windows Update",Group=CleanupGroups.System,Profile=CleanupProfile.Basic,
                    Roots=new[]{WindowsCacheRoot(@"SoftwareDistribution\Download")},Processes=NoNames,Extensions=NoNames,Mode="",Days=30,SystemCache=true}
            });
            var eligible=new List<Category>();
            foreach(var category in categories) {
                if(cachesOnly && (category.SystemCache || category.Mode=="OldFolders" || category.Extensions.Contains(".dmp")))continue;
                if(profileFilter.HasValue && !category.SystemCache && !CleanupCatalog.MatchesProfile(category.Profile,profileFilter.Value))continue;
                if(category.Roots.Length==0 && category.SkippedRoots.Count==0 && category.DiscoveryError==null &&
                    (retainedCategories==null || !retainedCategories.Contains(category.Name)))continue;
                eligible.Add(category);
            }
            if(eligible.Count==0)return [];
            var activeProcesses=ignoreProcesses?null:CaptureSessionProcessNames();
            var sharedProtected=eligible.Any(c=>c.Mode=="OldFolders")?ProtectedPaths.DiscoverVirtualDiskRoots():null;
            var nowUtc=DateTime.UtcNow;
            var plans=new CleanupPlan[eligible.Count];
            object progressGate=(progress!=null||onStep!=null)?new object():null;
            int completed=0;
            long cumulativeBytes=0;
            if(onStep!=null)onStep(0,eligible.Count,0,eligible[0].Id);
            void ScanOne(int idx) {
                cancel.ThrowIfCancellationRequested();
                var category=eligible[idx];
                if(progress!=null&&progressGate!=null)lock(progressGate)progress(category.Id);
                var plan=CreatePlanCore(category.Name,category.Roots,category.Processes,category.Extensions,category.Mode,category.Recommended,
                    nowUtc.AddDays(-category.Days),50000,protectedPath,cancel,ignoreProcesses,activeProcesses,sharedProtected);
                plan.Id=category.Id;
                plan.Group=category.Group;
                plan.Profile=category.Profile;
                plan.SystemCache=category.SystemCache;
                if(category.SkippedRoots.Count>0)plan.SkippedRoots=category.SkippedRoots.Concat(plan.SkippedRoots).ToArray();
                if(category.DiscoveryError!=null) {
                    plan.Errors++;
                    plan.Details=new[]{category.DiscoveryError}.Concat(plan.Details).Take(20).ToArray();
                }
                if(plan.SystemCache && IsUpdatePlan(plan) && WindowsUpdateActive()) {
                    plan.Busy=true;
                    plan.Blocking=[];
                }
                plans[idx]=plan;
                if(onStep!=null&&progressGate!=null) {
                    int done=Interlocked.Increment(ref completed);
                    long bytes=Interlocked.Add(ref cumulativeBytes,plan.Bytes);
                    lock(progressGate)onStep(done,eligible.Count,bytes,category.Id);
                }
            }
            int workers=Math.Clamp(Environment.ProcessorCount,2,8);
            if(eligible.Count>=4 && workers>1) {
                System.Threading.Tasks.Parallel.For(0,eligible.Count,new System.Threading.Tasks.ParallelOptions {
                    CancellationToken=cancel,
                    MaxDegreeOfParallelism=Math.Min(workers,eligible.Count)
                },ScanOne);
            } else {
                for(int i=0;i<eligible.Count;i++)ScanOne(i);
            }
            return plans;
        }
        internal static CleanupPlan CreatePlan(string name,string[] roots,string[] processes,string[] extensions,string mode,bool recommended,
            DateTime cutoff,int limit,Func<string,bool> protectedPath,CancellationToken token,bool ignoreProcesses) {
            return CreatePlanCore(name,roots,processes,extensions,mode,recommended,cutoff,limit,protectedPath,token,ignoreProcesses,null,null);
        }
        static bool MatchesExtension(string fileName,string[] extensions) {
            if(String.IsNullOrEmpty(fileName))return false;
            var span=Path.GetExtension(fileName.AsSpan());
            if(span.IsEmpty)return false;
            for(int i=0;i<extensions.Length;i++) {
                if(span.Equals(extensions[i].AsSpan(),StringComparison.OrdinalIgnoreCase))return true;
            }
            return false;
        }
        static CleanupPlan CreatePlanCore(string name,string[] roots,string[] processes,string[] extensions,string mode,bool recommended,
            DateTime cutoff,int limit,Func<string,bool> protectedPath,CancellationToken token,bool ignoreProcesses,
            HashSet<string> activeProcesses,ProtectedPaths.ProtectedRootsSnapshot sharedProtected) {
            var blockers=ignoreProcesses?NoNames:(activeProcesses!=null?MatchBlockingNames(processes,activeProcesses):BlockingNames(processes));
            var files=new List<ScanEntry>();
            var directories=new List<ScanEntry>();
            var skipped=new List<string>();
            var details=new List<string>();
            long bytes=0,errors=0;
            bool limited=false;
            var protectedSnapshot=mode=="OldFolders"?(sharedProtected??ProtectedPaths.DiscoverVirtualDiskRoots()):null;
            bool protectedIncomplete=protectedSnapshot!=null && !protectedSnapshot.Complete;
            if(protectedIncomplete) {
                errors++;
                details.Add("Protected WSL/Docker root discovery incomplete ("+(protectedSnapshot?.FailureReason??"unknown")+").");
                skipped.AddRange(roots);
            }
            string[] protectedRoots=protectedSnapshot?.Roots;
            if(blockers.Length==0 && !protectedIncomplete)foreach(var root in roots) {
                token.ThrowIfCancellationRequested();
                var totals=new ScanTotals();
                int candidates=0;
                foreach(var entry in FastScanner.Walk(root,totals,token,mode=="Thumbnails",mode=="OldFolders",cutoff)) {
                    if(entry.Written>=cutoff || entry.Created>=cutoff ||
                        (entry.Attributes&(mode=="OldFolders"?0x7u:0x5u))!=0 || protectedPath(entry.Path) ||
                        (mode=="OldFolders" && (ProtectedPaths.IsVirtualDiskPath(entry.Path) || ProtectedPaths.IsInProtectedVirtualDiskRoot(entry.Path,protectedRoots))) ||
                        (mode=="OldFolders" && !entry.Directory && String.Equals(Path.GetDirectoryName(entry.Path),root,StringComparison.OrdinalIgnoreCase)) ||
                        (mode=="Thumbnails" && (!entry.Name.StartsWith("thumbcache_",StringComparison.OrdinalIgnoreCase) || !entry.Name.EndsWith(".db",StringComparison.OrdinalIgnoreCase))) ||
                        (!entry.Directory && extensions.Length>0 && !MatchesExtension(entry.Name,extensions)))continue;
                    if(candidates++==limit) {limited=true;break;}
                    entry.Root=root;
                    if(entry.Directory)directories.Add(entry);
                    else {files.Add(entry);bytes+=entry.Length;}
                }
                if(totals.RootUnavailable)skipped.Add(root);
                errors+=totals.Errors;
                details.AddRange(totals.Details.Take(Math.Max(0,20-details.Count)));
            }
            int fileCount=files.Count;
            files.AddRange(directories.OrderByDescending(x=>x.Path.Length));
            return new CleanupPlan{Name=name,Mode=mode??"",Process=processes,Roots=roots,Items=files.ToArray(),Recommended=recommended,Blocking=blockers,
                Busy=blockers.Length>0,SkippedRoots=skipped.ToArray(),Details=details.ToArray(),Errors=errors,Bytes=bytes,FileCount=fileCount,Limited=limited,Cutoff=cutoff};
        }
        internal static bool TryReadSystemFreeSpace(out long freeBytes) {
            freeBytes=0;
            try {
                var root=Path.GetPathRoot(Environment.SystemDirectory);
                if(String.IsNullOrEmpty(root))return false;
                var drive=new DriveInfo(root);
                if(!drive.IsReady)return false;
                freeBytes=drive.AvailableFreeSpace;
                return true;
            } catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
            catch(ArgumentException) {return false;}
        }
        bool IsAllowedUserProfileCacheRoot(string root) {
            if(String.IsNullOrEmpty(catalogProfile) || String.IsNullOrEmpty(root))return false;
            string cleanRoot=FileGuard.StripExtendedPrefix(root).TrimEnd('\\');
            foreach(var rule in CleanupCatalog.Rules) {
                foreach(var target in rule.Targets) {
                    if(target.Base!=CleanupRootBase.UserProfile || target.Kind!=CleanupTargetKind.StaticSubdir)continue;
                    string allowed=Path.Combine(catalogProfile,target.RelativePath).TrimEnd('\\');
                    if(String.Equals(cleanRoot,allowed,StringComparison.OrdinalIgnoreCase))return true;
                }
            }
            return false;
        }
        internal CleanupResult Clean(CleanupPlan[] plans,CancellationToken token,bool rotateLogs=false,Exclusions liveRules=null,
            Action<int,int> onProgress=null,QuarantineStore quarantine=null) {
            Exclusions.CompiledRules rulesSnapshot=null;
            bool rulesUnavailable=false;
            bool Remove(ScanEntry item,bool oldFolders,out long movedBytes){
                movedBytes=0;
                if(quarantine==null || (item.Directory && oldFolders)){
                    if(!FileGuard.TryRemoveCleanup(item))return false;
                    movedBytes=item.Directory?0:item.Length;
                    return true;
                }
                if(item.Directory){
                    var rec=quarantine.QuarantineDirectory(item,entry=>{
                        if(rulesUnavailable||(rulesSnapshot!=null&&rulesSnapshot.Matches(entry.Path)))
                            throw new IOException("Excluded file inside target.");
                    },token,QuarantineKind.Leftover);
                    movedBytes=rec.SizeBytes;
                    return true;
                }
                var fileRec=quarantine.QuarantineFile(item,null,QuarantineKind.Leftover,token,resolveLockOwner:false);
                movedBytes=fileRec.SizeBytes;
                return true;
            }
            using(var mutex=NamedMutex.Cleanup()) {
                bool acquired=false;
                try {
                    try {acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                    if(!acquired)throw new IOException("Другая операция очистки уже запущена.");
                    foreach(var plan in plans) {
                        foreach(var root in plan.Roots) {
                            if(plan.SystemCache?!IsSystemCacheRoot(root):
                                !Inside(root,profile) || (!Inside(root,local) && !Inside(root,roaming) && !IsAllowedUserProfileCacheRoot(root)))
                                throw new IOException("Каталог очистки вышел за пределы профиля: "+root);
                        }
                        foreach(var entry in plan.Items)
                            if(!plan.Roots.Contains(entry.Root,StringComparer.Ordinal) || !Inside(entry.Path,entry.Root))
                                throw new IOException("Файл находится за пределами выбранной категории: "+entry.Path);
                    }
                    // One immutable exclusions snapshot for the whole operation:
                    // no per-file reload, ACL validation or JSON parsing.
                    rulesSnapshot=liveRules==null?null:liveRules.CaptureSnapshot();
                    rulesUnavailable=liveRules!=null && liveRules.State==ExclusionStorageState.Recovery;
                    using var batch=quarantine?.BeginBatch();
                    var protectedSnapshot=ProtectedPaths.DiscoverVirtualDiskRoots();
                    string[] protectedRoots=protectedSnapshot.Roots;
                    long freeBefore=0;
                    bool hasBefore=TryReadSystemFreeSpace(out freeBefore);
                    int lockLookups=0;
                    const int MaxLockLookups=10;
                    var result=new CleanupResult{TimestampUtc=DateTime.UtcNow,Categories=new List<CategoryResult>()};
                    int processedPlans=0;
                    if(onProgress!=null && plans.Length>0)onProgress(0,plans.Length);
                    foreach(var plan in plans) {
                        var category=new CategoryResult{Category=plan.Name,
                            IncompleteScan=plan.Limited || plan.Errors>0 || plan.SkippedRoots.Length>0};
                        result.Categories.Add(category);
                        if(plan.Busy) {
                            category.IncompleteScan=true;
                            processedPlans++;
                            if(onProgress!=null)onProgress(processedPlans,plans.Length);
                            continue;
                        }
                        var movedDirs=new List<string>();
                        bool isOldFolders=String.Equals(plan.Mode,"OldFolders",StringComparison.Ordinal);
                        if(isOldFolders && !protectedSnapshot.Complete) {
                            category.Skipped+=plan.Items.Length;
                            category.IncompleteScan=true;
                            category.FirstError??="Protected WSL/Docker root discovery incomplete ("+(protectedSnapshot.FailureReason??"unknown")+").";
                            processedPlans++;
                            if(onProgress!=null)onProgress(processedPlans,plans.Length);
                            continue;
                        }
                        var ordered=quarantine==null || isOldFolders
                            ?plan.Items
                            :plan.Items.OrderBy(x=>x.Directory?0:1).ThenBy(x=>x.Directory?x.Path.Length:0).ToArray();
                        long lastGuardTick=Environment.TickCount64-500;
                        bool hasGuard=(plan.Process!=null && plan.Process.Length>0) || (plan.SystemCache && IsUpdatePlan(plan));
                        for(int i=0;i<ordered.Length;i++) {
                            if(token.IsCancellationRequested) {
                                category.Skipped+=ordered.Length-i;break;
                            }
                            if(hasGuard && Environment.TickCount64-lastGuardTick>=500) {
                                lastGuardTick=Environment.TickCount64;
                                if(BlockingNames(plan.Process).Length>0 || (plan.SystemCache && IsUpdatePlan(plan) && WindowsUpdateActive())) {
                                    category.Skipped+=ordered.Length-i;break;
                                }
                            }
                            var item=ordered[i];
                            try {
                                if(quarantine!=null&&movedDirs.Any(dir=>Inside(item.Path,dir)))continue;
                                if(item.Created>=plan.Cutoff || item.Written>=plan.Cutoff) {category.Skipped++;continue;}
                                if(isOldFolders && ((item.Attributes&0x7u)!=0 ||
                                    ProtectedPaths.IsVirtualDiskPath(item.Path) ||
                                    ProtectedPaths.IsInProtectedVirtualDiskRoot(item.Path,protectedRoots))) {
                                    category.Skipped++;continue;
                                }
                                if(isOldFolders && !item.Directory && (File.GetAttributes(FileGuard.NativePath(item.Path))&FileAttributes.Hidden)!=0) {
                                    category.Skipped++;continue;
                                }
                                string refusal=null;
                                bool removed=false;
                                long movedBytes=0;
                                if(rulesSnapshot==null)removed=Remove(item,isOldFolders,out movedBytes);
                                else if(rulesSnapshot.Matches(item.Path)) {
                                    refusal=rulesUnavailable?"Исключения недоступны: "+liveRules?.RecoveryError:
                                        "Объект добавлен в исключения.";
                                    removed=false;
                                } else if(!token.IsCancellationRequested) removed=Remove(item,isOldFolders,out movedBytes);
                                if(!removed) {
                                    category.Skipped++;
                                    if(refusal!=null && category.FirstError==null)category.FirstError=item.Path+": "+refusal;
                                    continue;
                                }
                                if(item.Directory){
                                    category.DeletedDirectories++;
                                    category.Bytes+=movedBytes;
                                    if(quarantine!=null && !isOldFolders)movedDirs.Add(item.Path);
                                } else {category.DeletedFiles++;category.Bytes+=movedBytes;}
                            } catch(Exception error) {
                                if(FileGuard.IsSkipped(error,emptyDirectory:item.Directory)) {
                                    category.Skipped++;
                                    if(!item.Directory && category.FirstError==null && ProcessOwner.IsLockError(error) && lockLookups<MaxLockLookups) {
                                        lockLookups++;
                                        string lockReason=ProcessOwner.FormatLockReason(item.Path);
                                        if(lockReason!=null)category.FirstError=item.Path+": "+lockReason;
                                    }
                                    continue;
                                }
                                if(!(error is IOException || error is Win32Exception || error is UnauthorizedAccessException))throw;
                                category.Failed++;
                                var win=error as Win32Exception;
                                if(category.FirstError==null) {
                                    string lockReason=null;
                                    if(!item.Directory && ProcessOwner.IsLockError(error) && lockLookups<MaxLockLookups) {
                                        lockLookups++;
                                        lockReason=ProcessOwner.FormatLockReason(item.Path);
                                    }
                                    category.FirstError=lockReason!=null
                                        ?item.Path+": "+lockReason
                                        :item.Path+": 0x"+(win!=null?win.NativeErrorCode:error.HResult).ToString("X8",System.Globalization.CultureInfo.InvariantCulture)+" "+error.Message;
                                }
                            }
                        }
                        processedPlans++;
                        if(onProgress!=null)onProgress(processedPlans,plans.Length);
                    }
                    long freeAfter=0;
                    if(hasBefore && TryReadSystemFreeSpace(out freeAfter)) {
                        result.FreeBytesBefore=freeBefore;
                        result.FreeBytesAfter=freeAfter;
                        result.HasDiskDelta=true;
                    }
                    result.Cancelled=token.IsCancellationRequested;
                    result.LogStatus=WriteLog(result,rotateLogs);
                    return result;
                } finally {if(acquired)mutex.ReleaseMutex();}
            }
        }
        static bool IsUpdatePlan(CleanupPlan plan) {
            return plan.Roots.Any(root=>String.Equals(root,WindowsCacheRoot(@"SoftwareDistribution\Download"),StringComparison.OrdinalIgnoreCase));
        }
        string WriteLog(CleanupResult report,bool rotateLogs) {
            string path=local;
            try {
                string folder=AppSettings.AppDataDirectory(local);
                string parent=Path.GetDirectoryName(folder);
                if(String.IsNullOrEmpty(parent))parent=local;
                string logsFolder;
                using(FileGuard.LockSettings(folder))
                using(FileGuard.HoldDirectory(parent)) {
                    FileGuard.CreateSettingsDirectory(folder);
                    using(FileGuard.HoldDirectory(folder)) {
                        FileGuard.ValidateSettingsDirectory(folder);
                        logsFolder=Path.Combine(folder,"logs");
                        FileGuard.CreateSettingsDirectory(logsFolder);
                        using(FileGuard.HoldDirectory(logsFolder)) {
                            FileGuard.ValidateSettingsDirectory(logsFolder);
                            path=Path.Combine(logsFolder,"run-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")+".json");
                            var json=LegacyJson.Serialize(new Dictionary<string,object>{["TimestampUtc"]=report.TimestampUtc.ToString("o",System.Globalization.CultureInfo.InvariantCulture),
                                ["Cancelled"]=report.Cancelled,["Categories"]=report.Categories});
                            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read))
                            using(var writer=new StreamWriter(file,new UTF8Encoding(false)))writer.WriteLine(json);
                        }
                    }
                }
                if(rotateLogs)RotateLogs(logsFolder,report.TimestampUtc);
                return "Отчёт сохранён.";
            } catch(Exception error) {
                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
                    error is InvalidOperationException))throw;
                report.LogFailed=true;
                return "Журнал не записан: "+path+" · 0x"+error.HResult.ToString("X8",System.Globalization.CultureInfo.InvariantCulture)+" · "+error.Message;
            }
        }
        internal static void RotateLogs(string folder,DateTime now) {
            var totals=new ScanTotals();
            var cutoff=now.AddDays(-14);
            foreach(var entry in FastScanner.Walk(folder,totals,CancellationToken.None,true,false,DateTime.MinValue)) {
                if(entry.Written>=cutoff || !System.Text.RegularExpressions.Regex.IsMatch(entry.Name,@"\Arun-\d{8}-\d{6}-[0-9a-f]{32}\.json\z"))continue;
                try {FileGuard.TryRemoveCleanup(entry);}
                catch(Win32Exception error) {if(!FileGuard.IsSkipped(error))throw;}
            }
        }
    }
}
