using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

internal interface IUpdateProvider {
    string Name {get;}
    string Tier {get;} // "app" | "cli" | "ecosystem" | "system"
    bool IsNetworkBound {get;}
    UpdateSources.ProbeResult Probe(UpdateSources.ProbeEnv env,string[] scoopRoots);
    UpdateSources.Report Scan(UpdateSources.Tool tool,CancellationToken token);
}

internal static class UpdateProviderCatalog {
    static readonly JsonSerializerOptions CacheJson=new(){WriteIndented=false,PropertyNameCaseInsensitive=true};
    static readonly ConcurrentDictionary<string,string> NegativeProbeCache=new(StringComparer.OrdinalIgnoreCase);

    internal static void ClearNegativeCache()=>NegativeProbeCache.Clear();

    internal static string TierFor(string manager)=>manager switch{
        "WinGet" or "Scoop" or "Chocolatey" or "GitHub Releases"=>"app",
        "Windows Update" or "Drivers" or "Defender" or "WSL" or "Runtimes"=>"system",
        "uv" or "pipx" or ".NET" or "Cargo" or "rustup" or "GitHub CLI" or "Bun" or "Deno" or "Go" or "vcpkg" or "Poetry"=>"cli",
        _=>"ecosystem"
    };

    internal static bool IsNetworkBound(string manager)=>manager is
        "WinGet" or "pip" or "npm" or "pnpm" or "Yarn" or "uv" or "Chocolatey" or "Scoop" or
        "Composer" or "Cargo" or "Skills" or "rustup" or "RubyGems" or "GitHub Releases";

    internal static bool IsTransientNetworkError(string errorText,bool timedOut){
        if(timedOut)return false;
        if(string.IsNullOrWhiteSpace(errorText))return false;
        string low=errorText.ToLowerInvariant();
        return low.Contains("econnreset",StringComparison.Ordinal)||
               low.Contains("etimedout",StringComparison.Ordinal)||
               low.Contains("enotfound",StringComparison.Ordinal)||
               low.Contains("eai_again",StringComparison.Ordinal)||
               low.Contains("connection reset",StringComparison.Ordinal)||
               low.Contains("temporary failure",StringComparison.Ordinal);
    }

    internal static bool TryGetNegativeCached(string name,out string reason)=>NegativeProbeCache.TryGetValue(name,out reason);
    internal static void RecordNegative(string name,string reason){
        if(reason=="NotInstalled")NegativeProbeCache[name]=reason;
    }

    internal sealed record LocalMatchHint(string WinGetId,string Confidence);
    static readonly (string Token,string WinGetId,string Confidence)[] KnownArpHints=[
        ("aida64 extreme","FinalWire.AIDA64.Extreme","high"),
        ("aida64","FinalWire.AIDA64.Extreme","medium"),
        ("android sdk platform-tools","Google.PlatformTools","high"),
        ("7-zip","7zip.7zip","high"),
        ("vlc media player","VideoLAN.VLC","high"),
        ("notepad++","Notepad++.Notepad++","high"),
        ("obsidian","Obsidian.Obsidian","high"),
        ("everything","voidtools.Everything","medium"),
        ("powertoys","Microsoft.PowerToys","high"),
        ("visual studio code","Microsoft.VisualStudioCode","high"),
        ("git","Git.Git","medium"),
        ("firefox","Mozilla.Firefox","high"),
        ("google chrome","Google.Chrome","high"),
        ("telegram desktop","Telegram.TelegramDesktop","high"),
        ("discord","Discord.Discord","high"),
        ("steam","Valve.Steam","high"),
        ("qbittorrent","qBittorrent.qBittorrent","high"),
        ("keepassxc","KeePassXCTeam.KeePassXC","high"),
        ("sumatrapdf","SumatraPDF.SumatraPDF","high"),
        ("winrar","RARLab.WinRAR","high"),
        ("blender","BlenderFoundation.Blender","high"),
        ("obs studio","OBSProject.OBSStudio","high"),
        ("docker desktop","Docker.DockerDesktop","high"),
        ("postman","Postman.Postman","high"),
        ("insomnia","Insomnia.Insomnia","high"),
        ("cursor","Anysphere.Cursor","high"),
        ("windsurf","Codeium.Windsurf","high"),
        ("amd software","AMD.RyzenMaster","medium")
    ];

    internal static LocalMatchHint MatchLocalAppToWinGet(InstalledAppEntry app){
        if(app==null||string.IsNullOrWhiteSpace(app.DisplayName))return null;
        string name=app.DisplayName.Trim().ToLowerInvariant();
        foreach(var (tok,id,conf) in KnownArpHints){
            if(name==tok||name.StartsWith(tok+" ",StringComparison.Ordinal)||name.Contains(tok,StringComparison.Ordinal)){
                // Guard short ambiguous tokens like "git" or "everything"
                if(tok.Length<=4&&name!=tok&&!name.StartsWith(tok+" ",StringComparison.Ordinal))continue;
                return new LocalMatchHint(id,conf);
            }
        }
        return null;
    }

    // Read-only WSL distro inventory (never boots stopped distros — runs `wsl --list --verbose` only).
    internal sealed record WslDistroInfo(string Name,string State,int Version,bool IsDefault);
    internal static WslDistroInfo[] ParseWslListVerbose(string raw){
        if(string.IsNullOrWhiteSpace(raw))return [];
        string clean=raw.Replace("\0","").TrimStart('\uFEFF');
        var list=new List<WslDistroInfo>();
        bool headerSkipped=false;
        foreach(string rawLine in clean.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)){
            string line=rawLine.Trim();
            if(string.IsNullOrEmpty(line))continue;
            if(!headerSkipped){
                if(line.Contains("STATE",StringComparison.OrdinalIgnoreCase)||line.Contains("СОСТОЯНИЕ",StringComparison.OrdinalIgnoreCase)||line.Contains("VERSION",StringComparison.OrdinalIgnoreCase)){
                    headerSkipped=true;
                    continue;
                }
            }
            bool isDef=line.StartsWith('*');
            if(isDef)line=line[1..].TrimStart();
            var m=Regex.Match(line,@"^(\S+)\s+(Running|Stopped|Installing|Converting|Работает|Остановлен\S*)\s+(\d+)$",RegexOptions.IgnoreCase);
            if(!m.Success)continue;
            if(int.TryParse(m.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int ver))
                list.Add(new WslDistroInfo(m.Groups[1].Value,m.Groups[2].Value,ver,isDef));
        }
        return list.ToArray();
    }

    // Opt-in GitHub Releases tracker with ETag conditional requests (strictly 0 network calls unless user adds repos).
    internal sealed record TrackedGitHubRepo(string Repo,string InstalledTag,string LatestTag,string ETag,DateTime? CheckedUtc);
    static readonly Regex RepoRegex=new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}/[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z",RegexOptions.CultureInvariant);

    internal static bool IsValidGitHubRepo(string repo)=>!string.IsNullOrWhiteSpace(repo)&&RepoRegex.IsMatch(repo.Trim())&&!repo.Contains("..",StringComparison.Ordinal);

    internal static TrackedGitHubRepo[] LoadTrackedRepos(string localAppData){
        try{
            string file=Path.Combine(AppSettings.AppDataDirectory(localAppData),"github-tracked.json");
            if(!File.Exists(file))return [];
            using var opened=FileGuard.OpenRegularRead(file);
            if(opened.Stream.Length is <=0 or >262144)return [];
            var items=JsonSerializer.Deserialize<TrackedGitHubRepo[]>(opened.Stream,CacheJson);
            return (items??[]).Where(r=>r!=null&&IsValidGitHubRepo(r.Repo)).Take(50).ToArray();
        }catch(Exception ex){Debug.WriteLine("LoadTrackedRepos: "+ex.GetType().Name);return [];}
    }

    internal static void SaveTrackedRepos(string localAppData,IEnumerable<TrackedGitHubRepo> repos){
        var valid=(repos??[]).Where(r=>r!=null&&IsValidGitHubRepo(r.Repo))
            .DistinctBy(r=>r.Repo,StringComparer.OrdinalIgnoreCase).Take(50).ToArray();
        string dir=AppSettings.AppDataDirectory(localAppData);
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"github-tracked.json");
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(valid,CacheJson));
        File.Move(tmp,file,overwrite:true);
    }

    internal static (string Tag,string ETag) ParseGitHubReleaseJson(string json,string responseEtag){
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)return (null,responseEtag);
        if(root.TryGetProperty("draft",out var d)&&d.ValueKind==JsonValueKind.True)return (null,responseEtag);
        if(root.TryGetProperty("prerelease",out var pr)&&pr.ValueKind==JsonValueKind.True)return (null,responseEtag);
        string tag=root.TryGetProperty("tag_name",out var t)&&t.ValueKind==JsonValueKind.String?t.GetString()?.Trim():null;
        return (tag,responseEtag);
    }

    static readonly HttpClient GhHttp=CreateGhHttp();
    static HttpClient CreateGhHttp(){
        var client=new HttpClient{Timeout=TimeSpan.FromSeconds(10)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CleanupStudio/2.4.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    internal static async Task<UpdateSources.Report> CheckGitHubTrackedAsync(string localAppData,CancellationToken token){
        var tracked=LoadTrackedRepos(localAppData);
        if(tracked.Length==0)return new("GitHub Releases",[]);
        var sw=Stopwatch.StartNew();
        var updatedList=new List<TrackedGitHubRepo>(tracked.Length);
        var rows=new List<Package>();
        bool anyErr=false;
        foreach(var item in tracked){
            token.ThrowIfCancellationRequested();
            try{
                using var req=new HttpRequestMessage(HttpMethod.Get,$"https://api.github.com/repos/{item.Repo}/releases/latest");
                if(!string.IsNullOrWhiteSpace(item.ETag))req.Headers.TryAddWithoutValidation("If-None-Match",item.ETag);
                using var resp=await GhHttp.SendAsync(req,token).ConfigureAwait(false);
                if(resp.StatusCode==HttpStatusCode.NotModified){
                    var kept=item with {CheckedUtc=DateTime.UtcNow};
                    updatedList.Add(kept);
                    if(!string.IsNullOrEmpty(kept.LatestTag)&&!string.Equals(kept.InstalledTag,kept.LatestTag,StringComparison.OrdinalIgnoreCase))
                        rows.Add(new Package{Manager="GitHub Releases",Source="GitHub Releases",Id=kept.Repo,Name=kept.Repo,Installed=string.IsNullOrEmpty(kept.InstalledTag)?"Tracked":kept.InstalledTag,Available=kept.LatestTag});
                }else if(resp.IsSuccessStatusCode){
                    string body=await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    string etag=resp.Headers.ETag?.Tag;
                    var (tag,nextEtag)=ParseGitHubReleaseJson(body,etag);
                    var next=item with {LatestTag=tag??item.LatestTag,ETag=nextEtag??item.ETag,CheckedUtc=DateTime.UtcNow};
                    updatedList.Add(next);
                    if(!string.IsNullOrEmpty(next.LatestTag)&&!string.Equals(next.InstalledTag,next.LatestTag,StringComparison.OrdinalIgnoreCase))
                        rows.Add(new Package{Manager="GitHub Releases",Source="GitHub Releases",Id=next.Repo,Name=next.Repo,Installed=string.IsNullOrEmpty(next.InstalledTag)?"Tracked":next.InstalledTag,Available=next.LatestTag});
                }else{
                    anyErr=true;
                    updatedList.Add(item);
                }
            }catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or JsonException){
                if(token.IsCancellationRequested)throw;
                anyErr=true;
                updatedList.Add(item);
            }
        }
        try{SaveTrackedRepos(localAppData,updatedList);}catch(Exception ex){Debug.WriteLine("SaveTrackedRepos: "+ex.GetType().Name);}
        sw.Stop();
        return new("GitHub Releases",rows.ToArray(),anyErr&&rows.Count==0?"Failed":anyErr?"Partial":null,null,sw.ElapsedMilliseconds,anyErr?1:0);
    }

    // Stale-While-Revalidate cache for instant (<50ms) Update Center reopen.
    internal sealed record CachedPackageRow(string Manager,string Source,string Id,string Name,string Installed,string Available,string Scope,string Environment,string RiskTag);
    internal sealed record CachedSourceEntry(string Name,string State,string Reason,long ElapsedMs,int ExitCode,bool TimedOut,bool Truncated,string SafeError,string[] Environments,CachedPackageRow[] Rows);
    internal sealed record UpdateCacheSnapshot(int SchemaVersion,DateTime SavedUtc,CachedSourceEntry[] Sources);

    internal static UpdateCacheSnapshot LoadCenterCache(string localAppData){
        try{
            string file=Path.Combine(AppSettings.AppDataDirectory(localAppData),"update-center-cache.json");
            if(!File.Exists(file))return null;
            using var opened=FileGuard.OpenRegularRead(file);
            if(opened.Stream.Length is <=0 or >2*1024*1024)return null;
            var snap=JsonSerializer.Deserialize<UpdateCacheSnapshot>(opened.Stream,CacheJson);
            return snap is {SchemaVersion:1,Sources:not null}?snap:null;
        }catch(Exception ex){Debug.WriteLine("LoadCenterCache: "+ex.GetType().Name);return null;}
    }

    internal static void SaveCenterCache(string localAppData,IEnumerable<CachedSourceEntry> sources){
        try{
            string dir=AppSettings.AppDataDirectory(localAppData);
            Directory.CreateDirectory(dir);
            string file=Path.Combine(dir,"update-center-cache.json");
            var snap=new UpdateCacheSnapshot(1,DateTime.UtcNow,(sources??[]).ToArray());
            string json=JsonSerializer.Serialize(snap,CacheJson);
            if(json.Length>2*1024*1024)return;
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(tmp,json);
            File.Move(tmp,file,overwrite:true);
        }catch(Exception ex){Debug.WriteLine("SaveCenterCache: "+ex.GetType().Name);}
    }
}
