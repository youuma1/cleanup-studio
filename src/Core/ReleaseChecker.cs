using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

internal sealed record ReleaseCheckResult(
    string CurrentVersion,
    string LatestVersion,
    bool UpdateAvailable,
    string Changelog,
    string ReleaseUrl,
    string PublishedAt,
    string Metadata
);

internal static class ReleaseChecker {
    internal const string RepoSlug="youuma1/cleanup-studio";
    internal const string CurrentVersion="1.7.0";
    internal const int TimeoutSeconds=10;
    const int MaxResponseBytes=256*1024;
    const int MaxChangelogChars=4000;

    internal static bool IsValidSlug(string slug){
        if(string.IsNullOrWhiteSpace(slug))return false;
        var parts=slug.Split('/');
        if(parts.Length!=2)return false;
        foreach(var part in parts){
            if(part.Length is <1 or >100)return false;
            if(part is "." or "..")return false;
            foreach(char c in part){
                if(!(char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.'))return false;
            }
        }
        return true;
    }

    internal static Uri BuildApiUri(string slug=RepoSlug){
        if(!IsValidSlug(slug))throw new FormatException("Invalid repository slug.");
        return new Uri($"https://api.github.com/repos/{slug}/releases/latest",UriKind.Absolute);
    }

    internal static bool IsSafeReleaseUrl(string url,string slug=RepoSlug){
        if(string.IsNullOrWhiteSpace(url)||!IsValidSlug(slug))return false;
        if(!url.StartsWith("https://github.com/",StringComparison.OrdinalIgnoreCase))return false;
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri))return false;
        if(!string.Equals(uri.Scheme,"https",StringComparison.OrdinalIgnoreCase))return false;
        if(!string.Equals(uri.Host,"github.com",StringComparison.OrdinalIgnoreCase))return false;
        if(!uri.IsDefaultPort||!string.IsNullOrEmpty(uri.UserInfo))return false;
        if(!uri.AbsolutePath.StartsWith($"/{slug}/",StringComparison.OrdinalIgnoreCase))return false;
        if(uri.AbsolutePath.Contains("..",StringComparison.Ordinal))return false;
        return true;
    }

    internal static bool TryParseSemVer(string tag,out Version version){
        version=null;
        if(string.IsNullOrWhiteSpace(tag))return false;
        string clean=tag.Trim();
        if(clean.StartsWith("v",StringComparison.OrdinalIgnoreCase))clean=clean.Substring(1);
        int dash=clean.IndexOfAny(['-','+']);
        if(dash>0)clean=clean.Substring(0,dash);
        var parts=clean.Split('.');
        if(parts.Length==2)clean+=".0";
        return Version.TryParse(clean,out version);
    }

    internal static ReleaseCheckResult ParseRelease(string json,string currentVersion=CurrentVersion,string slug=RepoSlug){
        if(string.IsNullOrWhiteSpace(json)||json.Length>MaxResponseBytes)throw new FormatException("Invalid release payload.");
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=10});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object)throw new FormatException("Expected JSON object.");
        if(!root.TryGetProperty("tag_name",out var tagProp)||tagProp.ValueKind!=JsonValueKind.String)
            throw new FormatException("Missing tag_name.");
        if(!root.TryGetProperty("html_url",out var urlProp)||urlProp.ValueKind!=JsonValueKind.String)
            throw new FormatException("Missing html_url.");

        string tag=tagProp.GetString()?.Trim()??"";
        string url=urlProp.GetString()?.Trim()??"";
        if(string.IsNullOrEmpty(tag)||!IsSafeReleaseUrl(url,slug))
            throw new FormatException("Release URL failed GitHub validation.");

        string body=root.TryGetProperty("body",out var bodyProp)&&bodyProp.ValueKind==JsonValueKind.String
            ?(bodyProp.GetString()??"").Trim()
            :"";
        if(body.Length>MaxChangelogChars)body=body.Substring(0,MaxChangelogChars)+"…";

        string published=root.TryGetProperty("published_at",out var pubProp)&&pubProp.ValueKind==JsonValueKind.String
            ?(pubProp.GetString()??"")
            :"";

        bool updateAvailable=false;
        if(TryParseSemVer(currentVersion,out var curVer)&&TryParseSemVer(tag,out var latestVer)){
            updateAvailable=latestVer>curVer;
        }

        string normalizedLatest=tag.StartsWith("v",StringComparison.OrdinalIgnoreCase)?tag.Substring(1):tag;
        return new(currentVersion,normalizedLatest,updateAvailable,body,url,published,json);
    }

    internal static async Task<ReleaseCheckResult> CheckLatestAsync(
        CancellationToken token,
        string currentVersion=CurrentVersion,
        string slug=RepoSlug,
        HttpMessageHandler handler=null){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        token=timeout.Token;
        var apiUri=BuildApiUri(slug);
        bool disposeHandler=handler==null;
        var effectiveHandler=handler??new HttpClientHandler{AllowAutoRedirect=false};
        try{
            using var client=new HttpClient(effectiveHandler,disposeHandler:false){
                Timeout=TimeSpan.FromSeconds(TimeoutSeconds)
            };
            using var req=new HttpRequestMessage(HttpMethod.Get,apiUri);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("CleanupStudio",currentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.Add("X-GitHub-Api-Version","2022-11-28");

            using var resp=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(!resp.IsSuccessStatusCode)throw new IOException($"GitHub API HTTP {(int)resp.StatusCode}");
            if(resp.Content.Headers.ContentLength is >MaxResponseBytes)throw new FormatException("Response too large.");

            using var stream=await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var ms=new System.IO.MemoryStream();
            var buf=new byte[8192];
            int read;
            while((read=await stream.ReadAsync(buf,0,buf.Length,token).ConfigureAwait(false))>0){
                if(ms.Length+read>MaxResponseBytes)throw new FormatException("Response too large.");
                ms.Write(buf,0,read);
            }
            string json=System.Text.Encoding.UTF8.GetString(ms.ToArray());
            return ParseRelease(json,currentVersion,slug);
        }finally{
            if(disposeHandler)effectiveHandler.Dispose();
        }
    }
}
