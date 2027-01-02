using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

internal interface IUpdateProvider {
    string Name {get;}
    UpdateSources.Tool Tool {get;}
    string Reason {get;}
    bool IsNetworkBound=>UpdateProviderCatalog.IsNetworkBound(Name);
    WinGetOutput Query(CancellationToken token);

}

internal static class UpdateProviderCatalog {
    static readonly JsonSerializerOptions CacheJson=new(){WriteIndented=false,PropertyNameCaseInsensitive=true};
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
        ("amd ryzen master","AMD.RyzenMaster","high")
    ];

    internal static LocalMatchHint MatchLocalAppToWinGet(InstalledAppEntry app){
        if(app==null||string.IsNullOrWhiteSpace(app.DisplayName))return null;
        if(app.DisplayName.Length>512)return null;
        static string Fold(string s)=>Regex.Replace(s.Trim().ToLowerInvariant(),@"\s+"," ");
        string name=Fold(app.DisplayName);
        if(app.Publisher is {Length:>2 and <=128}){
            string prefix=Fold(app.Publisher)+" ";
            if(name.StartsWith(prefix,StringComparison.Ordinal)&&!KnownArpHints.Any(h=>name.StartsWith(h.Token,StringComparison.Ordinal)))
                name=name[prefix.Length..];
        }
        // Strip only complete suffixes. A different edition or helper can be a different package.
        const string suffix=@"\s+(?:\(?\b(?:x64|x86|arm64|32[- ]bit|64[- ]bit)\)?|v?\d+(?:\.\d+){1,5}|edition|community)$";
        bool edition=false;
        while(Regex.Match(name,suffix) is {Success:true} tail){
            edition|=tail.Value is " edition" or " community";
            name=name[..tail.Index];
        }
        foreach(var (tok,id,conf) in KnownArpHints)
            if(name==tok)return new LocalMatchHint(id,edition?"medium":conf);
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
    internal sealed record TrackedGitHubRepo(string Repo,string InstalledTag,string LatestTag,string ETag,DateTime? CheckedUtc,string Notes=null,string AssetName=null,string AssetUrl=null,bool HasChecksums=false,string ChecksumsUrl=null);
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
        WriteCache(localAppData,"github-tracked.json",JsonSerializer.SerializeToUtf8Bytes(valid,CacheJson),262144);
    }

    static void WriteCache(string local,string name,byte[] data,int limit){
        if(data.Length>limit)throw new IOException("Cache size limit");
        string dir=AppSettings.AppDataDirectory(local);
        using var guard=FileGuard.LockSettings(dir);
        FileGuard.CreateSettingsDirectory(dir);
        using var lease=FileGuard.HoldDirectory(dir);
        string file=Path.Combine(dir,name),tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            stream.Write(data);
        }
        try{File.Move(tmp,file,overwrite:true);}
        finally{File.Delete(tmp);}
    }

    internal static (string Tag,string ETag) ParseGitHubReleaseJson(string json,string responseEtag){
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=20});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)return (null,responseEtag);
        if(root.TryGetProperty("draft",out var d)&&d.ValueKind==JsonValueKind.True)return (null,responseEtag);
        if(root.TryGetProperty("prerelease",out var pr)&&pr.ValueKind==JsonValueKind.True)return (null,responseEtag);
        string tag=root.TryGetProperty("tag_name",out var t)&&t.ValueKind==JsonValueKind.String?t.GetString()?.Trim():null;
        if(tag is not {Length:>0 and <=128}||SupportDiagnostics.DisplayLine(tag)!=tag)return (null,null);
        return (tag,responseEtag);
    }

    internal static (string AssetName,string AssetUrl,bool HasChecksums,string ChecksumsUrl) SelectGitHubAsset(JsonElement root,string repo,Architecture arch){
        if(!IsValidGitHubRepo(repo)||root.ValueKind!=JsonValueKind.Object||
           !root.TryGetProperty("assets",out var assets)||assets.ValueKind!=JsonValueKind.Array)
            return (null,null,false,null);
        string expectedPrefix="https://github.com/"+repo.Trim()+"/releases/download/";
        bool hasChecksums=false;
        string checksumsUrl=null;
        string bestName=null,bestUrl=null;
        int bestScore=-1;
        bool wantArm=arch==Architecture.Arm64;
        foreach(var item in assets.EnumerateArray().Take(64)){
            if(item.ValueKind!=JsonValueKind.Object)continue;
            string name=item.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?SupportDiagnostics.DisplayLine(n.GetString()).Trim():null;
            string url=item.TryGetProperty("browser_download_url",out var u)&&u.ValueKind==JsonValueKind.String?u.GetString()?.Trim():null;
            if(string.IsNullOrEmpty(name)||name.Length>180||string.IsNullOrEmpty(url)||url.Length>512)continue;
            if(!url.StartsWith(expectedPrefix,StringComparison.OrdinalIgnoreCase))continue;
            string low=name.ToLowerInvariant();
            if(low.Contains("sha256",StringComparison.Ordinal)||low.Contains("checksum",StringComparison.Ordinal)){hasChecksums=true;checksumsUrl??=url;continue;}
            if(!(low.EndsWith(".exe",StringComparison.Ordinal)||low.EndsWith(".msi",StringComparison.Ordinal)||low.EndsWith(".zip",StringComparison.Ordinal)))continue;
            if(low.Contains("linux",StringComparison.Ordinal)||low.Contains("darwin",StringComparison.Ordinal)||low.Contains("macos",StringComparison.Ordinal))continue;
            bool isArm=low.Contains("arm64",StringComparison.Ordinal)||low.Contains("aarch64",StringComparison.Ordinal);
            bool isX64=low.Contains("x64",StringComparison.Ordinal)||low.Contains("amd64",StringComparison.Ordinal)||low.Contains("win64",StringComparison.Ordinal)||low.Contains("x86_64",StringComparison.Ordinal);
            if(wantArm&&isX64&&!isArm)continue;
            if(!wantArm&&isArm&&!isX64)continue;
            int score=(wantArm?isArm:isX64)?10:4;
            if(low.Contains("win",StringComparison.Ordinal))score+=3;
            if(low.EndsWith(".exe",StringComparison.Ordinal)||low.EndsWith(".msi",StringComparison.Ordinal))score+=2;
            if(score>bestScore){bestScore=score;bestName=name;bestUrl=url;}
        }
        return (bestName,bestUrl,hasChecksums,checksumsUrl);
    }

    internal sealed record GitHubDownloadResult(bool Ok,string SavedPath,bool Sha256Verified,string Sha256,string ErrorCode);

    internal static bool IsSafeDownloadRedirect(Uri uri){
        if(uri==null||!uri.IsAbsoluteUri||!string.Equals(uri.Scheme,"https",StringComparison.OrdinalIgnoreCase))return false;
        if(uri.IsLoopback||IPAddress.TryParse(uri.Host,out _))return false;
        string host=uri.Host.ToLowerInvariant();
        return host=="github.com"||host=="objects.githubusercontent.com"||host=="release-assets.githubusercontent.com";
    }

    internal static string ParseExpectedSha256(string checksumsText,string assetName){
        if(string.IsNullOrWhiteSpace(checksumsText)||string.IsNullOrWhiteSpace(assetName))return null;
        foreach(string line in checksumsText.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            var m=Regex.Match(line,@"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if(!m.Success)continue;
            string file=m.Groups[2].Value.Trim().TrimStart('.','/','\\');
            if(string.Equals(file,assetName,StringComparison.OrdinalIgnoreCase)||
               string.Equals(Path.GetFileName(file),assetName,StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    static async Task<HttpResponseMessage> SendSafeGitHubAsync(HttpClient http,string url,CancellationToken token){
        Uri current=new(url);
        for(int hop=0;hop<=2;hop++){
            if(!IsSafeDownloadRedirect(current))throw new InvalidOperationException("unsafeHost");
            using var req=new HttpRequestMessage(HttpMethod.Get,current);
            var resp=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if((int)resp.StatusCode is >=300 and <=399&&resp.Headers.Location!=null){
                Uri next=resp.Headers.Location.IsAbsoluteUri?resp.Headers.Location:new Uri(current,resp.Headers.Location);
                resp.Dispose();
                if(!IsSafeDownloadRedirect(next))throw new InvalidOperationException("unsafeRedirect");
                current=next;
                continue;
            }
            return resp;
        }
        throw new InvalidOperationException("tooManyRedirects");
    }

    internal static async Task<GitHubDownloadResult> DownloadGitHubAssetAsync(
        string repo,string assetName,string assetUrl,string checksumsUrl,string destDir,
        CancellationToken token,HttpClient client=null){
        if(!IsValidGitHubRepo(repo)||string.IsNullOrWhiteSpace(assetName)||assetName.IndexOfAny(['\\','/',':','*','?','"','<','>','|'])>=0||
           assetName is "." or ".."||string.IsNullOrWhiteSpace(assetUrl))
            return new(false,null,false,null,"invalidArgs");
        string expectedPrefix="https://github.com/"+repo.Trim()+"/releases/download/";
        if(!assetUrl.StartsWith(expectedPrefix,StringComparison.OrdinalIgnoreCase))
            return new(false,null,false,null,"unsafeUrl");
        if(!string.IsNullOrEmpty(checksumsUrl)&&!checksumsUrl.StartsWith(expectedPrefix,StringComparison.OrdinalIgnoreCase))
            return new(false,null,false,null,"unsafeUrl");
        if(string.IsNullOrWhiteSpace(destDir)||!FileGuard.SafeDirectory(destDir))
            return new(false,null,false,null,"unsafeDest");

        var http=client??GhHttp.Value;
        string expectedSha=null;
        if(!string.IsNullOrEmpty(checksumsUrl)){
            try{
                using var csResp=await SendSafeGitHubAsync(http,checksumsUrl,token).ConfigureAwait(false);
                if(!csResp.IsSuccessStatusCode)return new(false,null,false,null,"checksumUnavailable");
                using var csStream=await csResp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var ms=new MemoryStream();
                var buf=new byte[8192];
                int read;
                while((read=await csStream.ReadAsync(buf,token).ConfigureAwait(false))>0){
                    if(ms.Length+read>262144)return new(false,null,false,null,"checksumTooLarge");
                    ms.Write(buf,0,read);
                }
                expectedSha=ParseExpectedSha256(System.Text.Encoding.UTF8.GetString(ms.ToArray()),assetName);
                if(expectedSha==null)return new(false,null,false,null,"checksumMissingEntry");
            }catch(InvalidOperationException ex){return new(false,null,false,null,ex.Message);}
            catch(HttpRequestException){return new(false,null,false,null,"network");}
        }

        string destPath=Path.Combine(destDir,assetName);
        if(File.Exists(destPath)||Directory.Exists(destPath))return new(false,null,false,null,"alreadyExists");
        string tmp=destPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        const long MaxBytes=250L*1024*1024;
        try{
            using var resp=await SendSafeGitHubAsync(http,assetUrl,token).ConfigureAwait(false);
            if(!resp.IsSuccessStatusCode)return new(false,null,false,null,"downloadFailed");
            using var stream=await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var hasher=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written=0;
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                var buf=new byte[65536];
                int read;
                while((read=await stream.ReadAsync(buf,token).ConfigureAwait(false))>0){
                    written+=read;
                    if(written>MaxBytes)throw new InvalidOperationException("tooLarge");
                    hasher.AppendData(buf,0,read);
                    await fs.WriteAsync(buf.AsMemory(0,read),token).ConfigureAwait(false);
                }
            }
            string actualSha=Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if(expectedSha!=null&&!string.Equals(actualSha,expectedSha,StringComparison.OrdinalIgnoreCase)){
                try{File.Delete(tmp);}catch{}
                return new(false,null,false,actualSha,"checksumMismatch");
            }
            File.Move(tmp,destPath,overwrite:false);
            return new(true,destPath,expectedSha!=null,actualSha,null);
        }catch(InvalidOperationException ex){
            try{if(File.Exists(tmp))File.Delete(tmp);}catch{}
            return new(false,null,false,null,ex.Message);
        }catch(Exception ex) when(ex is HttpRequestException or IOException or UnauthorizedAccessException){
            try{if(File.Exists(tmp))File.Delete(tmp);}catch{}
            return new(false,null,false,null,ex is HttpRequestException?"network":"ioError");
        }
    }

    static readonly Lazy<HttpClient> GhHttp=new(()=>CreateGhHttp());
    internal static HttpClient CreateGhHttp(HttpMessageHandler handler=null){
        var client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
            Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=512*1024};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CleanupStudio/"+ReleaseChecker.CurrentVersion);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    internal static async Task<UpdateSources.Report> CheckGitHubTrackedAsync(string localAppData,CancellationToken token,HttpClient client=null){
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
                if(item.CheckedUtc is DateTime last&&last<=DateTime.UtcNow&&last>DateTime.UtcNow.AddDays(-7)&&
                   !string.IsNullOrEmpty(item.LatestTag)&&item.ETag is {Length:<=256}&&
                   System.Net.Http.Headers.EntityTagHeaderValue.TryParse(item.ETag,out var validator)&&validator.Tag!="*")
                    req.Headers.IfNoneMatch.Add(validator);
                using var resp=await (client??GhHttp.Value).SendAsync(req,token).ConfigureAwait(false);
                var next=item with {CheckedUtc=DateTime.UtcNow};
                if(resp.StatusCode==HttpStatusCode.OK){
                    string body=await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    var (tag,etag)=ParseGitHubReleaseJson(body,resp.Headers.ETag?.ToString());
                    if(tag==null)throw new JsonException();
                    using var doc=JsonDocument.Parse(body);
                    string notes=doc.RootElement.TryGetProperty("body",out var b)&&b.ValueKind==JsonValueKind.String
                        ?SupportDiagnostics.DisplayLine(b.GetString()).Trim():"";
                    if(notes.Length>320)notes=notes[..(char.IsHighSurrogate(notes[319])?319:320)]+"…";
                    var (assetName,assetUrl,hasChecksums,checksumsUrl)=SelectGitHubAsset(doc.RootElement,item.Repo,RuntimeInformation.OSArchitecture);
                    next=next with {LatestTag=tag,ETag=etag is {Length:<=256}?etag:null,Notes=notes,AssetName=assetName,AssetUrl=assetUrl,HasChecksums=hasChecksums,ChecksumsUrl=checksumsUrl};
                }else if(resp.StatusCode!=HttpStatusCode.NotModified||req.Headers.IfNoneMatch.Count==0){
                    anyErr=true;updatedList.Add(item);continue;
                }
                updatedList.Add(next);
                if(!string.Equals(next.InstalledTag,next.LatestTag,StringComparison.OrdinalIgnoreCase))
                    rows.Add(new Package{Manager="GitHub Releases",Source="GitHub Releases",Id=next.Repo,Name=next.Repo,
                        Installed=string.IsNullOrEmpty(next.InstalledTag)?"Tracked":next.InstalledTag,Available=next.LatestTag});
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
            var snap=new UpdateCacheSnapshot(1,DateTime.UtcNow,(sources??[]).ToArray());
            WriteCache(localAppData,"update-center-cache.json",JsonSerializer.SerializeToUtf8Bytes(snap,CacheJson),2*1024*1024);
        }catch(Exception ex){Debug.WriteLine("SaveCenterCache: "+ex.GetType().Name);}
    }
}
