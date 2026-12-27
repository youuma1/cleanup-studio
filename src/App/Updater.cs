using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CleanupStudio;

internal sealed record Asset(string Name, long Size, Uri Download, Uri Api);
internal sealed record UpdatePackage(Asset Zip, Asset Sums) {
    internal const string Executable="Cleanup Studio.exe";
    const string Repo=ReleaseChecker.RepoSlug;
    internal static string Manager(string path){
        string p=path.Replace('/','\\').ToLowerInvariant();
        if(p.Contains(@"\scoop\apps\")||p.Contains(@"\apps\cleanup-studio\"))return "scoop update cleanup-studio";
        if(p.Contains(@"\winget\packages\")||p.Contains(@"\winget\links\")||p.Contains(@"\youuma1.cleanupstudio_"))
            return "winget upgrade --id youuma1.CleanupStudio --exact";
        return "";
    }

    // Read the .NET single-file v6 header and embedded runtimeconfig without executing the payload.
    internal static string Variant(Stream file){
        using var r=new BinaryReader(file,Encoding.UTF8,true);
        file.Position=0;
        if(r.ReadUInt16()!=0x5a4d)throw new InvalidDataException();
        file.Position=60;
        file.Position=r.ReadUInt32();
        if(r.ReadUInt32()!=0x4550)throw new InvalidDataException();
        string arch=r.ReadUInt16() switch{0x8664=>"x64",0xaa64=>"arm64",_=>throw new InvalidDataException()};
        file.Position=0;
        byte[] prefix=r.ReadBytes((int)Math.Min(file.Length,16<<20));
        int pos=prefix.AsSpan().IndexOf(Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE"));
        if(pos<8)throw new InvalidDataException();
        file.Position=BinaryPrimitives.ReadInt64LittleEndian(prefix.AsSpan(pos-8));
        if(r.ReadUInt64()!=6)throw new InvalidDataException();
        r.ReadInt32();
        int id=r.ReadByte();
        if(id is 0 or >127)throw new InvalidDataException();
        file.Position+=id+16;
        long offset=r.ReadInt64(),length=r.ReadInt64();
        if(length is <=0 or >65536)throw new InvalidDataException();
        file.Position=offset;
        using var config=JsonDocument.Parse(r.ReadBytes((int)length));
        var options=config.RootElement.GetProperty("runtimeOptions");
        bool full=options.TryGetProperty("includedFrameworks",out _);
        if(full==options.TryGetProperty("frameworks",out _))throw new InvalidDataException();
        return (full?"Standalone-":"Lite-")+arch+".zip";
    }

    internal static UpdatePackage Select(ReleaseCheckResult release,string variant){
        if(release.VersionOnly)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(release.Metadata);
        var root=doc.RootElement;
        string tag=root.GetProperty("tag_name").GetString();
        if(!release.UpdateAvailable||!Version.TryParse(release.LatestVersion,out var v)||tag!="v"+v.ToString(3)
            ||root.GetProperty("draft").GetBoolean()||root.GetProperty("prerelease").GetBoolean())throw new InvalidDataException();
        Asset Pick(string name,long limit){
            var a=root.GetProperty("assets").EnumerateArray().Single(x=>x.GetProperty("name").GetString()==name);
            long size=a.GetProperty("size").GetInt64();
            string web=$"https://github.com/{Repo}/releases/download/{tag}/{name}";
            string api=$"https://api.github.com/repos/{Repo}/releases/assets/{a.GetProperty("id").GetInt64()}";
            if(size<=0||size>limit||a.GetProperty("browser_download_url").GetString()!=web||a.GetProperty("url").GetString()!=api)
                throw new InvalidDataException();
            return new(name,size,new(web),new(api));
        }
        return new(Pick(variant,variant.StartsWith("Lite-",StringComparison.Ordinal)?4<<20:96<<20),Pick("SHA256SUMS.txt",65536));
    }

    internal static async Task Fetch(HttpClient client,Asset asset,Stream output,Action<long> progress,CancellationToken token){
        Uri url=asset.Download;
        bool fallback=false;
        for(int hops=0;;){
            if(url.Scheme!="https"||!url.IsDefaultPort||url.UserInfo!=""||url.Host is not
                ("github.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com" or
                 "github-releases.githubusercontent.com" or "api.github.com"))throw new InvalidDataException();
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("CleanupStudio/"+ReleaseChecker.CurrentVersion);
            request.Headers.Accept.ParseAdd("application/octet-stream");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            int status=(int)response.StatusCode;
            if(status is 301 or 302 or 303 or 307 or 308){
                if(++hops>5||response.Headers.Location==null)throw new InvalidDataException();
                url=new Uri(url,response.Headers.Location);
                continue;
            }
            if(!fallback&&status is (502 or 503 or 504)){
                url=asset.Api;fallback=true;continue;
            }
            if(status!=200||response.Content.Headers.ContentLength is long n&&n!=asset.Size)throw new IOException();
            using var input=await response.Content.ReadAsStreamAsync(token);
            await Copy(input,output,asset.Size,progress,token);
            return;
        }
    }

    static async Task Copy(Stream input,Stream output,long expected,Action<long> progress,CancellationToken token){
        byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(262144);
        try{
            long total=0;
            int n;
            while((n=await input.ReadAsync(buffer.AsMemory(0,262144),token))!=0){
                if((total+=n)>expected)throw new InvalidDataException();
                await output.WriteAsync(buffer.AsMemory(0,n),token);
                progress?.Invoke(total);
            }
            if(total!=expected)throw new InvalidDataException();
        }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    internal static async Task Verify(Stream file,string sums,string name,CancellationToken token){
        string line=sums.Replace("\r\n","\n").Split('\n').SingleOrDefault(l=>l.Length>=66&&l[64..]=="  "+name);
        file.Position=0;
        if(line==null||!line[..64].All(char.IsAsciiHexDigit)||
            !Convert.ToHexString(await SHA256.HashDataAsync(file,token)).Equals(line[..64],StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        file.Position=0;
    }

    internal static async Task Extract(Stream archive,Stream output,CancellationToken token){
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        long total=0;
        if(zip.Entries.Count is 0 or >32)throw new InvalidDataException();
        var names=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in zip.Entries){
            string key=entry.FullName;
            if(!names.Add(key)||key is not (Executable or "LICENSE" or "THIRD-PARTY-NOTICES.md")&&
                !(key.StartsWith("packaging/licenses/",StringComparison.Ordinal)&&key.EndsWith(".txt",StringComparison.Ordinal)
                  &&key.Length>23&&key[19..^4].All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))
                ||(entry.ExternalAttributes&0x410)!=0||((entry.ExternalAttributes>>16)&0xf000) is not (0 or 0x8000)
                ||entry.Length<0||entry.Length>(160<<20)-total||entry.CompressedLength<0||entry.Length>100*entry.CompressedLength)
                throw new InvalidDataException();
            total+=entry.Length;
        }
        var exe=zip.GetEntry(Executable)??throw new InvalidDataException();
        using var input=exe.Open();
        await Copy(input,output,exe.Length,null,token);
    }

    internal async Task Download(Stream file,Action<long> progress,CancellationToken token,HttpMessageHandler handler=null){
        using var client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
        using var sums=new MemoryStream();
        await Fetch(client,Sums,sums,null,token);
        await Fetch(client,Zip,file,progress,token);
        progress(-1);
        await Verify(file,Encoding.ASCII.GetString(sums.ToArray()),Zip.Name,token);
    }
}
