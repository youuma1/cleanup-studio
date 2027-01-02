using System;
using System.IO;
using System.Linq;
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
    string Metadata,
    bool VersionOnly=false
);

internal static class ReleaseChecker {
    internal const string RepoSlug="youuma1/cleanup-studio";
    internal const string CurrentVersion="2.5.0";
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

    internal const string LatestPage="https://github.com/"+RepoSlug+"/releases/latest";

    // Match the complete canonical URL, including the repository and a stable three-part tag.
    static Version StableVersion(string tag){
        if(tag==null||tag.Length>34||!tag.StartsWith('v')||
           !Version.TryParse(tag.AsSpan(1),out var version)||version.Build<0||version.Revision>=0||
           tag!="v"+version.ToString(3))return null;
        return version;
    }

    internal static bool IsSafeReleaseUrl(string url,string slug=RepoSlug){
        if(!IsValidSlug(slug)||url==null)return false;
        string prefix=$"https://github.com/{slug}/releases/tag/";
        return url.StartsWith(prefix,StringComparison.Ordinal)&&StableVersion(url[prefix.Length..])!=null;
    }

    static async Task<ReleaseCheckResult> CheckPublicTag(HttpClient client,string slug,string current,CancellationToken token){
        // Read one redirect header only. Never follow it or infer installable assets from it.
        using var request=new HttpRequestMessage(HttpMethod.Head,$"https://github.com/{slug}/releases/latest");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("CleanupStudio",current));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        string url=response.Headers.Location?.OriginalString;
        if((int)response.StatusCode is not (302 or 307)||!IsSafeReleaseUrl(url,slug))
            throw new FormatException("Invalid GitHub release redirect.");
        var version=StableVersion(url[(url.LastIndexOf('/')+1)..]);
        return new(current,version.ToString(),version>Version.Parse(current),"",url,"","",true);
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
        Version latest=StableVersion(tag);
        if(latest==null||!IsValidSlug(slug)||url!=$"https://github.com/{slug}/releases/tag/{tag}"||
           (root.TryGetProperty("draft",out var draft)&&draft.ValueKind!=JsonValueKind.False)||
           (root.TryGetProperty("prerelease",out var pre)&&pre.ValueKind!=JsonValueKind.False))
            throw new FormatException("Release URL failed GitHub validation.");

        string body=root.TryGetProperty("body",out var bodyProp)&&bodyProp.ValueKind==JsonValueKind.String
            ?(bodyProp.GetString()??"").Trim()
            :"";
        if(body.Length>MaxChangelogChars)body=string.Concat(body.AsSpan(0,MaxChangelogChars),"…");

        string published=root.TryGetProperty("published_at",out var pubProp)&&pubProp.ValueKind==JsonValueKind.String
            ?(pubProp.GetString()??"")
            :"";

        return new(currentVersion,latest.ToString(),latest>Version.Parse(currentVersion),body,url,published,json);
    }

    internal static async Task<ReleaseCheckResult> CheckLatestAsync(
        CancellationToken token,
        string currentVersion=CurrentVersion,
        string slug=RepoSlug,
        HttpMessageHandler handler=null){
        var callerToken=token;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        token=timeout.Token;
        var apiUri=BuildApiUri(slug);
        bool disposeHandler=handler==null;
        var effectiveHandler=handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
        try{
            using var client=new HttpClient(effectiveHandler,disposeHandler:false){
                Timeout=TimeSpan.FromSeconds(TimeoutSeconds)
            };
            using var req=new HttpRequestMessage(HttpMethod.Get,apiUri);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("CleanupStudio",currentVersion));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            req.Headers.Add("X-GitHub-Api-Version","2022-11-28");

            using var resp=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            bool limited=resp.StatusCode==System.Net.HttpStatusCode.Forbidden&&
                (resp.Headers.RetryAfter!=null||(resp.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining)&&
                    remaining.Contains("0")));
            if(limited||(int)resp.StatusCode is 429 or 502 or 503 or 504)
                return await CheckPublicTag(client,slug,currentVersion,token).ConfigureAwait(false);
            if(!resp.IsSuccessStatusCode)throw new IOException($"GitHub API HTTP {(int)resp.StatusCode}");
            if(resp.Content.Headers.ContentLength is >MaxResponseBytes)throw new FormatException("Response too large.");

            using var stream=await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var ms=new System.IO.MemoryStream();
            var buf=new byte[8192];
            int read;
            while((read=await stream.ReadAsync(buf.AsMemory(0,buf.Length),token).ConfigureAwait(false))>0){
                if(ms.Length+read>MaxResponseBytes)throw new FormatException("Response too large.");
                ms.Write(buf,0,read);
            }
            string json=System.Text.Encoding.UTF8.GetString(ms.ToArray());
            return ParseRelease(json,currentVersion,slug);
        }catch(OperationCanceledException error) when(!callerToken.IsCancellationRequested){
            throw new TimeoutException("Release check timed out.",error);
        }finally{
            if(disposeHandler)effectiveHandler.Dispose();
        }
    }
}
