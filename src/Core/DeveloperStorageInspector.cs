using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

internal sealed class DeveloperStorageOptions {
    internal string UserProfile {get;set;}
    internal string LocalAppData {get;set;}
    internal string AppData {get;set;}
    internal string ProgramFiles {get;set;}
    internal string HfHomeEnv {get;set;}
    internal string GoPathEnv {get;set;}
    internal string BunInstallEnv {get;set;}
    internal string CargoHomeEnv {get;set;}
    internal string NuGetPackagesEnv {get;set;}
    internal string GradleUserHomeEnv {get;set;}
    internal string PnpmStoreDirEnv {get;set;}
    internal string NpmCacheEnv {get;set;}
    internal string UvCacheDirEnv {get;set;}
    internal string PipCacheDirEnv {get;set;}
    internal string PlaywrightBrowsersEnv {get;set;}
    internal string VcpkgBinaryCacheEnv {get;set;}
    internal string DenoDirEnv {get;set;}
    internal string ZigCacheEnv {get;set;}
    internal string PubCacheEnv {get;set;}
    internal string SccacheDirEnv {get;set;}
    internal string[] ExtraVhdxPaths {get;set;}=[];
    internal bool IncludeRegistryWsl {get;set;}=true;
    internal bool RunDockerDf {get;set;}
}

internal sealed class DeveloperStorageItem {
    internal Guid Id {get;set;}=Guid.NewGuid();
    internal string Category {get;set;} // "vhdx" | "developer" | "engine" | "shader"
    internal string Platform {get;set;}
    internal string Name {get;set;}
    internal string Path {get;set;}
    internal long SizeBytes {get;set;}
    internal long? AllocatedBytes {get;set;}
    internal string Availability {get;set;}
    internal int FileCount {get;set;}
    internal bool ReadOnly {get;set;}
    internal bool CanQuarantine {get;set;}
    internal string ReasonCode {get;set;} // "vhdx-growth" | "build-cache" | "engine-ddc" | "shader-recompile"
    internal string[] MaintenanceCommands {get;set;}=[];
    internal string[] SampleFiles {get;set;}=[];
    internal ScanEntry Expected;
    internal string DisplayLabel(bool privacy)=>privacy&&string.Equals(Category,"vhdx",StringComparison.OrdinalIgnoreCase)?"••••":Name;
}

internal sealed class DockerDfRow(string type,string total,string active,string size,string reclaimable,long reclaimableBytes){
    public string Type=>type;
    public string Total=>total;
    public string Active=>active;
    public string Size=>size;
    public string Reclaimable=>reclaimable;
    public long ReclaimableBytes=>reclaimableBytes;
}

internal sealed class DeveloperStorageResult {
    internal List<DeveloperStorageItem> Items {get;}=[];
    internal string DockerSummary {get;set;}
    internal DockerDfRow[] DockerRows {get;set;}=[];
    internal long TotalVhdxBytes {get;set;}
    internal long TotalCacheBytes {get;set;}
    internal long Skipped {get;set;}
    internal long Errors {get;set;}
}

internal sealed record DeveloperStorageOutcome(long FreedBytes,int QuarantinedCount,int Skipped);

internal static class DeveloperStorageInspector {
    sealed record CacheTarget(string Full,string Category,string Platform,string Name,string ReasonCode,bool ForceReadOnly,bool ExcludeFromTotal){
        internal bool OverlapsOther {get;set;}
    }

    static readonly HashSet<string> ProtectedSubfolders=new(StringComparer.OrdinalIgnoreCase){
        "saves","savegames","savedgames","mods","assets","content","source","projectsettings"
    };

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetCompressedFileSizeW(string path,out uint high);

    internal static long? DiskUsage(string path){
        uint low=GetCompressedFileSizeW(FileGuard.NativePath(path),out uint high);
        if(low==uint.MaxValue&&Marshal.GetLastWin32Error()!=0)return null;
        return ((long)high<<32)|low;
    }

    // Only probe the sharing mode. Never read sectors, mount or modify the disk.
    static string ProbeAvailability(string path){
        try{
            using var probe=File.OpenHandle(FileGuard.NativePath(path),FileMode.Open,FileAccess.Read,FileShare.None);
            return "available";
        }catch(IOException e) when((e.HResult&0xffff) is 32 or 33){return "busy";}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return "unknown";}
    }

    internal static bool IsVhdxPath(string path){
        return ProtectedPaths.IsVirtualDiskPath(path);
    }

    static bool Overlaps(string a,string b)=>ProtectedPaths.IsUnderRoot(a,b)||ProtectedPaths.IsUnderRoot(b,a);

    internal static bool IsQuarantineAllowed(DeveloperStorageItem item){
        if(item==null)return false;
        if(item.ReadOnly||!item.CanQuarantine)return false;
        if(string.Equals(item.Category,"vhdx",StringComparison.OrdinalIgnoreCase))return false;
        if(IsVhdxPath(item.Path))return false;
        if(ProtectedPaths.IsInProtectedVirtualDiskRoot(item.Path))return false;
        return true;
    }

    internal static Task<DeveloperStorageResult> InspectDefault(CancellationToken token){
        var options=new DeveloperStorageOptions{
            UserProfile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            LocalAppData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ProgramFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            HfHomeEnv=Environment.GetEnvironmentVariable("HF_HOME"),
            GoPathEnv=Environment.GetEnvironmentVariable("GOPATH"),
            BunInstallEnv=Environment.GetEnvironmentVariable("BUN_INSTALL"),
            CargoHomeEnv=Environment.GetEnvironmentVariable("CARGO_HOME"),
            NuGetPackagesEnv=Environment.GetEnvironmentVariable("NUGET_PACKAGES"),
            GradleUserHomeEnv=Environment.GetEnvironmentVariable("GRADLE_USER_HOME"),
            PnpmStoreDirEnv=Environment.GetEnvironmentVariable("PNPM_STORE_DIR"),
            NpmCacheEnv=Environment.GetEnvironmentVariable("NPM_CONFIG_CACHE"),
            UvCacheDirEnv=Environment.GetEnvironmentVariable("UV_CACHE_DIR"),
            PipCacheDirEnv=Environment.GetEnvironmentVariable("PIP_CACHE_DIR"),
            PlaywrightBrowsersEnv=Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH"),
            VcpkgBinaryCacheEnv=Environment.GetEnvironmentVariable("VCPKG_DEFAULT_BINARY_CACHE"),
            DenoDirEnv=Environment.GetEnvironmentVariable("DENO_DIR"),
            ZigCacheEnv=Environment.GetEnvironmentVariable("ZIG_GLOBAL_CACHE_DIR"),
            PubCacheEnv=Environment.GetEnvironmentVariable("PUB_CACHE"),
            SccacheDirEnv=Environment.GetEnvironmentVariable("SCCACHE_DIR"),
            RunDockerDf=true
        };
        return Inspect(options,token);
    }

    internal static async Task<DeveloperStorageResult> Inspect(DeveloperStorageOptions options,CancellationToken token){
        var result=InspectLocal(options,token,out var dockerTask);
        if(dockerTask!=null){
            result.DockerSummary=await dockerTask;
            result.DockerRows=ParseDockerDf(result.DockerSummary);
        }
        result.Items.Sort((a,b)=>{
            int cmp=b.SizeBytes.CompareTo(a.SizeBytes);
            return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(a.Path,b.Path);
        });
        return result;
    }

    static DeveloperStorageResult InspectLocal(DeveloperStorageOptions options,CancellationToken token,out Task<string> dockerTask){
        token.ThrowIfCancellationRequested();
        var result=new DeveloperStorageResult();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddVhdx(string path,string platform,string label,string[] commands){
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(path)||!FileGuard.IsAbsoluteDrivePath(path))return;
            string full;
            try{full=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path));}
            catch{return;}
            if(!IsVhdxPath(full))return;
            string parent=Path.GetDirectoryName(full);
            if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent)){result.Skipped++;return;}
            string nativeFull=FileGuard.NativePath(full);
            if(!File.Exists(nativeFull))return;
            try{
                var info=new FileInfo(nativeFull);
                if(FileGuard.IsCloud((uint)info.Attributes)||info.Attributes.HasFlag(FileAttributes.ReparsePoint)||info.Attributes.HasFlag(FileAttributes.Directory)){
                    result.Skipped++;
                    return;
                }
                if(!seen.Add(full))return;
                result.Items.Add(new DeveloperStorageItem{
                    Category="vhdx",
                    Platform=platform,
                    Name=label,
                    Path=full,
                    SizeBytes=info.Length,
                    AllocatedBytes=DiskUsage(full),
                    Availability=ProbeAvailability(full),
                    FileCount=1,
                    ReadOnly=true,
                    CanQuarantine=false,
                    ReasonCode="vhdx-growth",
                    MaintenanceCommands=commands
                });
                result.TotalVhdxBytes+=info.Length;
            }catch{result.Errors++;}
        }

        // 1. Read-only WSL2 & Docker Desktop virtual disks (.vhdx)
        if(options.IncludeRegistryWsl){
            try{
                using var lx=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                if(lx!=null)foreach(string key in lx.GetSubKeyNames()){
                    using var distro=lx.OpenSubKey(key);
                    string distroName=distro?.GetValue("DistributionName") as string??"WSL2";
                    if(distro?.GetValue("BasePath") is string dir){
                        bool isDocker=distroName.Contains("docker",StringComparison.OrdinalIgnoreCase);
                        AddVhdx(
                            Path.Combine(FileGuard.StripExtendedPrefix(dir),"ext4.vhdx"),
                            isDocker?"Docker Desktop":"WSL2",
                            $"{distroName} · ext4.vhdx",
                            isDocker
                                ?["docker system df","docker builder prune","wsl --shutdown"]
                                :["wsl --shutdown","wsl --list --verbose","diskpart (manual: select vdisk -> compact vdisk)"]
                        );
                    }
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){
                System.Diagnostics.Debug.WriteLine("LxssInspect: "+e.GetType().Name);
                result.Errors++;
            }
        }

        if(!string.IsNullOrWhiteSpace(options.LocalAppData)){
            string packages=Path.Combine(options.LocalAppData,"Packages");
            if(Directory.Exists(packages)&&FileGuard.SafeDirectory(packages)){
                try{
                    foreach(var dir in Directory.EnumerateDirectories(packages)){
                        token.ThrowIfCancellationRequested();
                        string state=Path.Combine(dir,"LocalState");
                        if(!FileGuard.SafeDirectory(dir)||!Directory.Exists(state))continue;
                        AddVhdx(Path.Combine(state,"ext4.vhdx"),"WSL2",Path.GetFileName(dir)+" · ext4.vhdx",
                            ["wsl --list --verbose","wsl --shutdown"]);
                    }
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException){result.Errors++;}
            }
            foreach(var (suffix,label) in new[]{
                (@"Docker\wsl\ext4.vhdx","Docker Desktop · ext4.vhdx"),
                (@"Docker\wsl\data\ext4.vhdx","Docker Desktop · data\\ext4.vhdx"),
                (@"Docker\wsl\disk\docker_data.vhdx","Docker Desktop · docker_data.vhdx"),
                (@"Docker\wsl\distro\ext4.vhdx","Docker Desktop · distro\\ext4.vhdx")
            }){
                AddVhdx(
                    Path.Combine(options.LocalAppData,suffix),
                    "Docker Desktop",
                    label,
                    ["docker system df","wsl --shutdown"]
                );
            }
        }

        foreach(var extra in options.ExtraVhdxPaths??[]){
            bool isDocker=(extra??"").Contains("docker",StringComparison.OrdinalIgnoreCase);
            AddVhdx(
                extra,
                isDocker?"Docker Desktop":"WSL2",
                Path.GetFileName(extra??"disk.vhdx"),
                isDocker
                    ?["docker system df","wsl --shutdown"]
                    :["wsl --shutdown","wsl --list --verbose"]
            );
        }

        dockerTask=options.RunDockerDf?QueryDockerDf(options.ProgramFiles,token):null;

        // 2. Rebuildable Developer, Engine, and Shader Caches (never saves/projects/mods, never .vhdx)
        var cacheTargets=new List<CacheTarget>(48);
        var cacheIndices=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var protectedRoots=ProtectedPaths.ProtectedVirtualDiskRoots();
        string[] profileRoots=[options.UserProfile,options.LocalAppData,options.AppData,options.ProgramFiles];
        void ScanCache(string path,string category,string platform,string name,string reasonCode,bool forceReadOnly=false,bool excludeFromTotal=false){
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(path))return;
            string full;
            try{
                if(!FileGuard.IsAbsoluteDrivePath(path))return;
                full=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)));
                if(!FileGuard.ExistsForRecovery(full))return;
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException){
                result.Errors++;
                return;
            }
            if(full.Length<=3||profileRoots.Any(root=>ProtectedPaths.IsUnderRoot(root,full))||
               ProtectedPaths.IsInProtectedVirtualDiskRoot(full,protectedRoots)||!FileGuard.SafeDirectory(full)){
                result.Skipped++;
                return;
            }
            var target=new CacheTarget(full,category,platform,name,reasonCode,forceReadOnly,excludeFromTotal);
            if(cacheIndices.TryGetValue(full,out int index)){
                var previous=cacheTargets[index];
                // An explicit read-only reference takes priority over an alias from a tool setting.
                var preferred=excludeFromTotal&&!previous.ExcludeFromTotal?target:previous;
                cacheTargets[index]=preferred with{
                    ForceReadOnly=forceReadOnly||previous.ForceReadOnly,
                    ExcludeFromTotal=excludeFromTotal||previous.ExcludeFromTotal
                };
                return;
            }
            cacheIndices.Add(full,cacheTargets.Count);
            cacheTargets.Add(target);
        }

        static (DeveloperStorageItem Item,long Skipped,long Errors,bool ExcludeFromTotal) ScanOneCache(
            CacheTarget target,FileGuard.IdentityReader identityReader,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            var totals=new ScanTotals();
            long bytes=0;
            int files=0;
            bool hasProtected=target.ForceReadOnly||target.OverlapsOther;
            var samples=new List<string>(8);
            foreach(var entry in FastScanner.Walk(target.Full,totals,ct,false,false,DateTime.MinValue,true)){
                if(entry.Directory){
                    if(ProtectedSubfolders.Contains(entry.Name))hasProtected=true;
                    continue;
                }
                if(IsVhdxPath(entry.Path)){hasProtected=true;continue;}
                if(!hasProtected&&(!identityReader.TryReadLinkCount(entry.Path,out var links)||links!=1))
                    hasProtected=true;
                files++;
                bytes+=entry.Length;
                if(samples.Count<8)samples.Add(entry.Path);
            }
            if(files==0||bytes<=0)return (null,totals.Skipped,totals.Errors,target.ExcludeFromTotal);
            hasProtected|=totals.Errors!=0||totals.Skipped!=0;

            ScanEntry rootEntry=null;
            if(!hasProtected){
                try{rootEntry=FileGuard.Capture(target.Full,true);}
                catch{hasProtected=true;}
            }

            var item=new DeveloperStorageItem{
                Category=target.Category,
                Platform=target.Platform,
                Name=target.Name,
                Path=target.Full,
                SizeBytes=bytes,
                FileCount=files,
                ReadOnly=hasProtected,
                CanQuarantine=!hasProtected,
                ReasonCode=target.OverlapsOther&&!target.ExcludeFromTotal?"overlapping-cache":target.ReasonCode,
                SampleFiles=samples.ToArray(),
                Expected=rootEntry
            };
            return (item,totals.Skipped,totals.Errors,target.ExcludeFromTotal);
        }

        if(!string.IsNullOrWhiteSpace(options.CargoHomeEnv)){
            ScanCache(Path.Combine(options.CargoHomeEnv,"registry","cache"),"developer","Cargo","Cargo Registry Cache","build-cache");
            ScanCache(Path.Combine(options.CargoHomeEnv,"registry","src"),"developer","Cargo","Cargo Registry Sources","build-cache");
        }
        if(!string.IsNullOrWhiteSpace(options.NuGetPackagesEnv))
            ScanCache(options.NuGetPackagesEnv,"developer","NuGet","NuGet Packages","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.GradleUserHomeEnv))
            ScanCache(Path.Combine(options.GradleUserHomeEnv,"caches"),"developer","Gradle","Gradle Caches","build-cache");
        if(!string.IsNullOrWhiteSpace(options.PnpmStoreDirEnv))
            ScanCache(options.PnpmStoreDirEnv,"developer","pnpm","pnpm Store","build-cache");
        if(!string.IsNullOrWhiteSpace(options.NpmCacheEnv))
            ScanCache(options.NpmCacheEnv,"developer","npm","npm Cache","build-cache");
        if(!string.IsNullOrWhiteSpace(options.UvCacheDirEnv))
            ScanCache(options.UvCacheDirEnv,"developer","uv","uv Cache","build-cache");
        if(!string.IsNullOrWhiteSpace(options.PipCacheDirEnv))
            ScanCache(options.PipCacheDirEnv,"developer","pip","pip Cache","build-cache");
        if(!string.IsNullOrWhiteSpace(options.AppData))
            ScanCache(Path.Combine(options.AppData,"npm-cache"),"developer","npm","npm Roaming Cache","build-cache");
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            ScanCache(Path.Combine(options.UserProfile,".cargo","registry","cache"),"developer","Cargo","Cargo Registry Cache","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".cargo","registry","src"),"developer","Cargo","Cargo Registry Sources","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".nuget","packages"),"developer","NuGet","NuGet Packages","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".gradle","caches"),"developer","Gradle","Gradle Caches","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".android","cache"),"developer","Android SDK","Android SDK Cache","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".android","build-cache"),"developer","Android SDK","Android Build Cache","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".m2","repository"),"developer","Maven","Maven Repository Cache","build-cache",forceReadOnly:true);
        }
        // Env-aware & additional strictly read-only developer caches (rebuildable)
        if(!string.IsNullOrWhiteSpace(options.GoPathEnv))
            ScanCache(Path.Combine(options.GoPathEnv,"pkg","mod"),"developer","Go","Go Module Cache","build-cache",forceReadOnly:true);
        else if(!string.IsNullOrWhiteSpace(options.UserProfile))
            ScanCache(Path.Combine(options.UserProfile,"go","pkg","mod"),"developer","Go","Go Module Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.BunInstallEnv))
            ScanCache(Path.Combine(options.BunInstallEnv,"install","cache"),"developer","Bun","Bun Install Cache","build-cache",forceReadOnly:true);
        else if(!string.IsNullOrWhiteSpace(options.UserProfile))
            ScanCache(Path.Combine(options.UserProfile,".bun","install","cache"),"developer","Bun","Bun Install Cache","build-cache",forceReadOnly:true);

        if(!string.IsNullOrWhiteSpace(options.PlaywrightBrowsersEnv))
            ScanCache(options.PlaywrightBrowsersEnv,"developer","Playwright","Playwright Browsers","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.VcpkgBinaryCacheEnv))
            ScanCache(options.VcpkgBinaryCacheEnv,"developer","vcpkg","vcpkg Binary Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.DenoDirEnv))
            ScanCache(options.DenoDirEnv,"developer","Deno","Deno Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.ZigCacheEnv))
            ScanCache(options.ZigCacheEnv,"developer","Zig","Zig Global Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.PubCacheEnv))
            ScanCache(options.PubCacheEnv,"developer","Flutter / Dart","Dart Pub Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.UserProfile)){
            ScanCache(Path.Combine(options.UserProfile,".cache","puppeteer"),"developer","Puppeteer","Puppeteer Browsers","build-cache");
            ScanCache(Path.Combine(options.UserProfile,".conda","pkgs"),"developer","Conda / Mamba","Conda Package Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.UserProfile,".triton","cache"),"developer","Triton","Triton Kernel Cache","build-cache");
            // PyTorch Hub: read-only reference only, excluded from TotalCacheBytes to avoid double-counting with AI Radar
            ScanCache(Path.Combine(options.UserProfile,".cache","torch","hub"),"developer","PyTorch","PyTorch Hub (see AI Radar)","ai-radar-ref",forceReadOnly:true,excludeFromTotal:true);
            ScanCache(Path.Combine(options.UserProfile,".cache","pre-commit"),"developer","pre-commit","pre-commit Cache","build-cache");
        }
        if(!string.IsNullOrWhiteSpace(options.SccacheDirEnv))
            ScanCache(options.SccacheDirEnv,"developer","sccache","sccache Build Cache","build-cache",forceReadOnly:true);
        if(!string.IsNullOrWhiteSpace(options.AppData)){
            // Only V8 bytecode cache (CachedData); never touch User/ or workspaceStorage.
            ScanCache(Path.Combine(options.AppData,"Cursor","CachedData"),"developer","Cursor","Cursor CachedData","build-cache");
            ScanCache(Path.Combine(options.AppData,"Windsurf","CachedData"),"developer","Windsurf","Windsurf CachedData","build-cache");
            ScanCache(Path.Combine(options.AppData,"Code","CachedData"),"developer","VS Code","VS Code CachedData","build-cache");
        }

        if(!string.IsNullOrWhiteSpace(options.LocalAppData)){
            ScanCache(Path.Combine(options.LocalAppData,"NuGet","v3-cache"),"developer","NuGet","NuGet v3 Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"Yarn","Cache"),"developer","Yarn","Yarn Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"go-build"),"developer","Go","Go Build Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"uv","cache"),"developer","uv","uv Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"pip","cache"),"developer","pip","pip Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"npm-cache"),"developer","npm","npm Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"pnpm","store"),"developer","pnpm","pnpm Store","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"ms-playwright"),"developer","Playwright","Playwright Browsers","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"vcpkg","archives"),"developer","vcpkg","vcpkg Binary Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"deno"),"developer","Deno","Deno Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"zig"),"developer","Zig","Zig Global Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Pub","Cache"),"developer","Flutter / Dart","Dart Pub Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"electron","Cache"),"developer","Electron","Electron Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Cypress","Cache"),"developer","Cypress","Cypress Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Unity","cache"),"engine","Unity","Unity Package & GI Cache","engine-ddc");
            ScanCache(Path.Combine(options.LocalAppData,"UnrealEngine","Common","DerivedDataCache"),"engine","Unreal Engine","Unreal DerivedDataCache (DDC)","engine-ddc");
            ScanCache(Path.Combine(options.LocalAppData,"D3DSCache"),"shader","DirectX","DirectX Shader Cache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"NVIDIA","DXCache"),"shader","NVIDIA","NVIDIA DXCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"NVIDIA","GLCache"),"shader","NVIDIA","NVIDIA GLCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"NVIDIA","OptixCache"),"shader","NVIDIA","NVIDIA OptixCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"AMD","DxCache"),"shader","AMD","AMD DxCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"AMD","GLCache"),"shader","AMD","AMD GLCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"AMD","VkCache"),"shader","AMD","AMD VkCache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"Intel","ShaderCache"),"shader","Intel","Intel Shader Cache","shader-recompile");
            ScanCache(Path.Combine(options.LocalAppData,"conda","conda","pkgs"),"developer","Conda / Mamba","Conda Package Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"pypoetry","Cache"),"developer","Poetry","Poetry Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"ruff","cache"),"developer","Ruff","Ruff Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Composer"),"developer","Composer","Composer Cache","build-cache",forceReadOnly:true);
            ScanCache(Path.Combine(options.LocalAppData,"JetBrains","Toolbox","download"),"developer","JetBrains","JetBrains Toolbox Downloads","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Mozilla","sccache","cache"),"developer","sccache","sccache Build Cache","build-cache");
            ScanCache(Path.Combine(options.LocalAppData,"Godot","shader_cache"),"engine","Godot","Godot Shader Cache","engine-ddc");
        }
        // HuggingFace Hub: read-only reference only, excluded from TotalCacheBytes to avoid double-counting with AI Radar
        string hfHub=!string.IsNullOrWhiteSpace(options.HfHomeEnv)
            ?Path.Combine(options.HfHomeEnv,"hub")
            :(!string.IsNullOrWhiteSpace(options.UserProfile)?Path.Combine(options.UserProfile,".cache","huggingface","hub"):null);
        if(!string.IsNullOrWhiteSpace(hfHub))
            ScanCache(hfHub,"developer","Hugging Face","HuggingFace Hub (see AI Radar)","ai-radar-ref",forceReadOnly:true,excludeFromTotal:true);

        // A parent and its separately discovered children cannot be moved independently.
        for(int i=0;i<cacheTargets.Count;i++)
        for(int j=i+1;j<cacheTargets.Count;j++){
            var first=cacheTargets[i];
            var second=cacheTargets[j];
            if(Overlaps(first.Full,second.Full)){
                first.OverlapsOther=true;
                second.OverlapsOther=true;
            }
        }

        if(cacheTargets.Count>0){
            var scanned=new (DeveloperStorageItem Item,long Skipped,long Errors,bool ExcludeFromTotal)[cacheTargets.Count];
            if(cacheTargets.Count==1){
                using var reader=new FileGuard.IdentityReader();
                scanned[0]=ScanOneCache(cacheTargets[0],reader,token);
            }else{
                Parallel.For(0,cacheTargets.Count,
                    new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount,2,8)},
                    ()=>new FileGuard.IdentityReader(),
                    (idx,_,reader)=>{
                        scanned[idx]=ScanOneCache(cacheTargets[idx],reader,token);
                        return reader;
                    },
                    reader=>reader.Dispose());
            }
            var references=cacheTargets.Where(t=>t.ExcludeFromTotal).Select(t=>t.Full).ToArray();
            var included=new List<DeveloperStorageItem>();
            foreach(var entry in scanned){
                result.Skipped+=entry.Skipped;
                result.Errors+=entry.Errors;
                if(entry.Item is not {} item)continue;
                result.Items.Add(item);
                // Leave AI Radar references out of both enclosing and nested cache totals.
                if(!entry.ExcludeFromTotal&&!references.Any(path=>Overlaps(path,item.Path)))included.Add(item);
            }
            foreach(var item in included){
                if(!included.Any(parent=>parent.Path.Length<item.Path.Length&&ProtectedPaths.IsUnderRoot(item.Path,parent.Path)))
                    result.TotalCacheBytes+=item.SizeBytes;
            }
        }

        return result;
    }

    internal static long ParseDockerSizeBytes(string token){
        if(string.IsNullOrWhiteSpace(token))return 0;
        var m=System.Text.RegularExpressions.Regex.Match(token.Trim(),@"^(?<num>\d+(?:\.\d+)?)\s*(?<unit>TiB|GiB|MiB|KiB|TB|GB|MB|kB|KB|B)\b",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if(!m.Success||!double.TryParse(m.Groups["num"].Value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double val)||val<0)return 0;
        double mult=m.Groups["unit"].Value.ToLowerInvariant() switch{
            "b"=>1d,
            "kb"=>1e3,"kib"=>1024d,
            "mb"=>1e6,"mib"=>1024d*1024d,
            "gb"=>1e9,"gib"=>1024d*1024d*1024d,
            "tb"=>1e12,"tib"=>1024d*1024d*1024d*1024d,
            _=>1d
        };
        double scaled=val*mult;
        return double.IsFinite(scaled)&&scaled<=long.MaxValue?(long)Math.Round(scaled):0;
    }

    internal static DockerDfRow[] ParseDockerDf(string raw){
        if(string.IsNullOrWhiteSpace(raw)||string.Equals(raw,"unavailable",StringComparison.OrdinalIgnoreCase))return [];
        var rows=new List<DockerDfRow>(4);
        foreach(var line in raw.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)){
            string trimmed=line.Trim();
            if(trimmed.StartsWith("TYPE",StringComparison.OrdinalIgnoreCase))continue;
            var cols=trimmed.Contains('\t')
                ?trimmed.Split('\t')
                :System.Text.RegularExpressions.Regex.Split(trimmed,@"\s{2,}");
            if(cols.Length<5)continue;
            string type=cols[0].Trim();
            if(type is not ("Images" or "Containers" or "Local Volumes" or "Build Cache"))continue;
            string reclaim=cols[4].Trim();
            rows.Add(new DockerDfRow(type,cols[1].Trim(),cols[2].Trim(),cols[3].Trim(),reclaim,ParseDockerSizeBytes(reclaim)));
        }
        return rows.ToArray();
    }

    static async Task<string> QueryDockerDf(string programFiles,CancellationToken token){
        if(string.IsNullOrWhiteSpace(programFiles))return null;
        string exe=Path.Combine(programFiles,@"Docker\Docker\resources\bin\docker.exe");
        if(!Path.IsPathFullyQualified(exe)||!File.Exists(exe)||!FileGuard.SafeDirectory(Path.GetDirectoryName(exe))||
            File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint))return null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(6000);
        var psi=new ProcessStartInfo(exe){
            WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add("npipe:////./pipe/docker_engine");
        psi.ArgumentList.Add("system");
        psi.ArgumentList.Add("df");
        psi.Environment.Clear();
        psi.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        using var p=new Process{StartInfo=psi};
        try{
            p.Start();
            var stdout=p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            await stderr;
            var text=await stdout;
            return p.ExitCode==0&&text.Length<=4096?text.Trim():"unavailable";
        }catch(OperationCanceledException){
            if(!p.HasExited)try{p.Kill();}catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){ System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            token.ThrowIfCancellationRequested();
            return "unavailable";
        }catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception){
            return "unavailable";
        }
    }

    internal static DeveloperStorageOutcome QuarantineSelected(
        DeveloperStorageItem[] selected,
        Exclusions rules,
        QuarantineStore store,
        CancellationToken token){
        if(selected==null||selected.Length==0)return new(0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        foreach(var item in selected){
            if(!IsQuarantineAllowed(item))throw new InvalidOperationException("vhdxForbidden");
            string guarded=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)));
            ProtectedPaths.EnsureDirectoryAllowed(guarded);
        }

        long freed=0;
        int moved=0,skipped=0;
        using var batch=store.BeginBatch();
        foreach(var item in selected){
            token.ThrowIfCancellationRequested();
            string target=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path)));
            if(IsVhdxPath(target))throw new InvalidOperationException("vhdxForbidden");
            if(rules.Matches(target)||!FileGuard.SafeDirectory(target)){skipped++;continue;}
            if(item.Expected==null){skipped++;continue;}
            var rec=store.QuarantineDirectory(item.Expected,entry=>{
                if(IsVhdxPath(entry.Path))throw new InvalidOperationException("vhdxForbidden");
                if(!entry.Directory&&(!FileGuard.TryGetFileIdentity(entry.Path,out _,out var links)||links!=1))
                    throw new IOException("protectedContent");
                ProtectedPaths.EnsureEntryAllowed(entry.Path,entry.Directory);
                if(entry.Directory&&ProtectedSubfolders.Contains(entry.Name))throw new IOException("protectedContent");
                if(rules.Matches(entry.Path))throw new IOException("Excluded file inside target.");
            },token,QuarantineKind.Leftover);
            freed+=rec.SizeBytes;
            moved++;
        }
        return new(freed,moved,skipped);
    }
}
