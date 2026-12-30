using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanupStudio;

internal static class BrowserProfileInspector {
    internal sealed record ProfileInfo(
        string Browser,
        string ProfileName,
        bool Running,
        long CleanableCacheBytes,
        int CacheFiles,
        string[] CacheFoldersFound,
        string[] ProtectedDataPresent);

    static readonly string[] ChromiumProtectedFiles=["Cookies","Network\\Cookies","Login Data","History","Bookmarks","Extensions"];
    static readonly string[] FirefoxProtectedFiles=["cookies.sqlite","logins.json","places.sqlite","extensions.json"];
    internal static readonly string[] ChromiumCacheDirs=["Cache","Code Cache","GPUCache","DawnCache","ShaderCache",@"Service Worker\CacheStorage"];

    internal static ProfileInfo[] InspectDefault(CancellationToken token)=>Inspect(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        token);

    internal static ProfileInfo[] Inspect(string localAppData,string roamingAppData,CancellationToken token,Func<string,bool> runningCheck=null){
        var results=new List<ProfileInfo>();
        HashSet<string> runningSet=null;
        bool IsRunning(string proc){
            if(string.IsNullOrEmpty(proc))return false;
            if(runningCheck!=null)return runningCheck(proc);
            if(runningSet==null){
                runningSet=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try{
                    foreach(var p in Process.GetProcesses()){
                        try{runningSet.Add(p.ProcessName);}catch{}
                        finally{p.Dispose();}
                    }
                }catch{}
            }
            return runningSet.Contains(proc);
        }

        void ScanChromium(string browser,string proc,string userDataRoot){
            if(string.IsNullOrWhiteSpace(userDataRoot)||!FileGuard.SafeDirectory(userDataRoot))return;
            bool running=IsRunning(proc);
            IEnumerable<string> dirs;
            try{dirs=Directory.EnumerateDirectories(userDataRoot);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return;}
            foreach(string dir in dirs.Take(32)){
                token.ThrowIfCancellationRequested();
                string name=Path.GetFileName(dir);
                if(!string.Equals(name,"Default",StringComparison.OrdinalIgnoreCase)&&
                   !(name.StartsWith("Profile ",StringComparison.OrdinalIgnoreCase)&&name.Length>8&&name[8..].All(char.IsAsciiDigit)))
                    continue;
                if(!FileGuard.SafeDirectory(dir))continue;
                MeasureProfile(browser,name,running,dir,ChromiumCacheDirs,ChromiumProtectedFiles,token,results);
            }
        }

        void ScanFirefox(string browser,string proc,string localProfilesRoot,string roamingProfilesRoot){
            if(string.IsNullOrWhiteSpace(localProfilesRoot)||!FileGuard.SafeDirectory(localProfilesRoot))return;
            bool running=IsRunning(proc);
            IEnumerable<string> dirs;
            try{dirs=Directory.EnumerateDirectories(localProfilesRoot);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return;}
            foreach(string dir in dirs.Take(32)){
                token.ThrowIfCancellationRequested();
                if(!FileGuard.SafeDirectory(dir))continue;
                string name=Path.GetFileName(dir);
                string roamingDir=string.IsNullOrWhiteSpace(roamingProfilesRoot)?null:Path.Combine(roamingProfilesRoot,name);
                var foundCaches=new List<string>();
                long bytes=0;int files=0;
                string cache2=Path.Combine(dir,"cache2");
                if(FileGuard.SafeDirectory(cache2)){
                    var (b,c)=MeasureDir(cache2,token);
                    bytes+=b;files+=c;
                    if(b>0||c>0)foundCaches.Add("cache2");
                }
                var prot=new List<string>();
                string checkBase=roamingDir!=null&&FileGuard.SafeDirectory(roamingDir)?roamingDir:dir;
                foreach(string pf in FirefoxProtectedFiles){
                    if(File.Exists(Path.Combine(checkBase,pf)))prot.Add(FriendlyProtected(pf));
                }
                if(bytes>0||prot.Count>0)
                    results.Add(new ProfileInfo(browser,name,running,bytes,files,foundCaches.ToArray(),prot.Distinct().ToArray()));
            }
        }

        if(!string.IsNullOrWhiteSpace(localAppData)){
            ScanChromium("Chrome","chrome",Path.Combine(localAppData,@"Google\Chrome\User Data"));
            ScanChromium("Edge","msedge",Path.Combine(localAppData,@"Microsoft\Edge\User Data"));
            ScanChromium("Brave","brave",Path.Combine(localAppData,@"BraveSoftware\Brave-Browser\User Data"));
            ScanChromium("Vivaldi","vivaldi",Path.Combine(localAppData,@"Vivaldi\User Data"));
            // Opera stores single profile root directly under Opera Stable / Opera GX Stable
            foreach(var (label,rel) in new[]{("Opera",@"Opera Software\Opera Stable"),("Opera GX",@"Opera Software\Opera GX Stable")}){
                string op=Path.Combine(localAppData,rel);
                if(FileGuard.SafeDirectory(op))
                    MeasureProfile(label,"Default",IsRunning("opera"),op,ChromiumCacheDirs,ChromiumProtectedFiles,token,results);
            }
            ScanFirefox("Firefox","firefox",
                Path.Combine(localAppData,@"Mozilla\Firefox\Profiles"),
                string.IsNullOrWhiteSpace(roamingAppData)?null:Path.Combine(roamingAppData,@"Mozilla\Firefox\Profiles"));
        }
        return results.OrderByDescending(r=>r.CleanableCacheBytes).ThenBy(r=>r.Browser,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static void MeasureProfile(string browser,string name,bool running,string profileDir,string[] cacheDirs,string[] protectedRel,CancellationToken token,List<ProfileInfo> results){
        var foundCaches=new List<string>();
        long totalBytes=0;int totalFiles=0;
        foreach(string rel in cacheDirs){
            string sub=Path.Combine(profileDir,rel);
            if(!FileGuard.SafeDirectory(sub))continue;
            var (b,c)=MeasureDir(sub,token);
            totalBytes+=b;totalFiles+=c;
            if(b>0||c>0)foundCaches.Add(rel);
        }
        var prot=new List<string>();
        foreach(string pf in protectedRel){
            string full=Path.Combine(profileDir,pf);
            if(File.Exists(full)||Directory.Exists(full))prot.Add(FriendlyProtected(pf));
        }
        if(totalBytes>0||prot.Count>0)
            results.Add(new ProfileInfo(browser,name,running,totalBytes,totalFiles,foundCaches.ToArray(),prot.Distinct().ToArray()));
    }

    static string FriendlyProtected(string rel)=>rel switch{
        "Cookies" or "Network\\Cookies" or "cookies.sqlite"=>"Cookies",
        "Login Data" or "logins.json"=>"Passwords",
        "History" or "places.sqlite"=>"History",
        "Bookmarks"=>"Bookmarks",
        _=>"Extensions"
    };

    static (long Bytes,int Files) MeasureDir(string dir,CancellationToken token){
        long bytes=0;int files=0;
        var totals=new ScanTotals();
        int budget=50000;
        foreach(var entry in FastScanner.Walk(dir,totals,token,false,false,DateTime.MinValue,false,includeCloud:false)){
            token.ThrowIfCancellationRequested();
            if(--budget==0)break;
            if(!entry.Directory){bytes+=entry.Length;files++;}
        }
        return (bytes,files);
    }
}
