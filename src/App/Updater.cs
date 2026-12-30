using System.Buffers.Binary;
using System.Collections.Generic;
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
        if(p.Contains(@"\scoop\apps\"))return "scoop update cleanup-studio";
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

    internal static UpdatePackage Select(ReleaseCheckResult release,string variant) =>
        SelectAsset(release,variant,variant.StartsWith("Lite-",StringComparison.Ordinal)?4L<<20:96L<<20);

    internal static UpdatePackage SelectFor(ReleaseCheckResult release,InstallContext context){
        if(context==null||context.IsManaged)throw new InvalidDataException();
        string name=InstallMode.AssetName(release.LatestVersion,context);
        long limit=context.IsInstaller?160L<<20:name.StartsWith("Lite-",StringComparison.Ordinal)?4L<<20:96L<<20;
        return SelectAsset(release,name,limit);
    }

    static UpdatePackage SelectAsset(ReleaseCheckResult release,string name,long limit){
        if(release.VersionOnly)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(release.Metadata);
        var root=doc.RootElement;
        string tag=root.GetProperty("tag_name").GetString();
        if(!release.UpdateAvailable||!Version.TryParse(release.LatestVersion,out var v)||tag!="v"+v.ToString(3)
            ||root.GetProperty("draft").GetBoolean()||root.GetProperty("prerelease").GetBoolean())throw new InvalidDataException();
        Asset Pick(string assetName,long max){
            var a=root.GetProperty("assets").EnumerateArray().Single(x=>x.GetProperty("name").GetString()==assetName);
            long size=a.GetProperty("size").GetInt64();
            string web=$"https://github.com/{Repo}/releases/download/{tag}/{assetName}";
            string api=$"https://api.github.com/repos/{Repo}/releases/assets/{a.GetProperty("id").GetInt64()}";
            if(size<=0||size>max||a.GetProperty("browser_download_url").GetString()!=web||a.GetProperty("url").GetString()!=api)
                throw new InvalidDataException();
            return new(assetName,size,new(web),new(api));
        }
        return new(Pick(name,limit),Pick("SHA256SUMS.txt",65536));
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
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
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
            using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await Copy(input,output,asset.Size,progress,token).ConfigureAwait(false);
            return;
        }
    }

    static async Task Copy(Stream input,Stream output,long expected,Action<long> progress,CancellationToken token){
        byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(262144);
        try{
            long total=0;
            int n;
            while((n=await input.ReadAsync(buffer.AsMemory(0,262144),token).ConfigureAwait(false))!=0){
                if((total+=n)>expected)throw new InvalidDataException();
                await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);
                progress?.Invoke(total);
            }
            if(total!=expected)throw new InvalidDataException();
        }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    internal static async Task<string> Verify(Stream file,string sums,string name,CancellationToken token){
        string line=null;
        foreach(var entry in sums.Replace("\r\n","\n").Split('\n')){
            if(!entry.EndsWith("  "+name,StringComparison.Ordinal))continue;
            if(entry.Length!=66+name.Length||line!=null)throw new InvalidDataException();
            line=entry;
        }
        file.Position=0;
        string hash=Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false));
        if(line==null||!line[..64].All(char.IsAsciiHexDigit)||
            !hash.Equals(line[..64],StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        file.Position=0;
        return hash;
    }

    static List<ZipArchiveEntry> ValidatedEntries(ZipArchive zip){
        long total=0;
        if(zip.Entries.Count is 0 or >32)throw new InvalidDataException();
        var names=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<ZipArchiveEntry>();
        foreach(var entry in zip.Entries){
            string key=entry.FullName;
            if(!names.Add(key)||key is not (Executable or "LICENSE" or "THIRD-PARTY-NOTICES.md")&&
                !(key.StartsWith("packaging/licenses/",StringComparison.Ordinal)&&key.EndsWith(".txt",StringComparison.Ordinal)
                  &&key.Length>23&&key[19..^4].All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))
                ||(entry.ExternalAttributes&0x410)!=0||((entry.ExternalAttributes>>16)&0xf000) is not (0 or 0x8000)
                ||entry.Length<0||entry.Length>(160<<20)-total||entry.CompressedLength<0||entry.Length>100*entry.CompressedLength)
                throw new InvalidDataException();
            total+=entry.Length;
            entries.Add(entry);
        }
        return entries;
    }

    internal static async Task Extract(Stream archive,Stream output,CancellationToken token){
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        var entries=ValidatedEntries(zip);
        var exe=zip.GetEntry(Executable)??throw new InvalidDataException();
        using var input=exe.Open();
        await Copy(input,output,exe.Length,null,token).ConfigureAwait(false);
    }

    internal static async Task ExtractToDirectory(Stream archive,string destination,CancellationToken token,Action<List<ZipArchiveEntry>> preflight=null){
        if(string.IsNullOrWhiteSpace(destination)||!Path.IsPathFullyQualified(destination))throw new InvalidDataException();
        if(Directory.Exists(FileGuard.NativePath(destination))&&
           (new DirectoryInfo(destination).Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        using var zip=new ZipArchive(archive,ZipArchiveMode.Read,true);
        var entries=ValidatedEntries(zip);
        preflight?.Invoke(entries);
        string root=Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar;
        Directory.CreateDirectory(FileGuard.NativePath(destination));
        foreach(var entry in entries){
            token.ThrowIfCancellationRequested();
            string relative=entry.FullName.Replace('/',Path.DirectorySeparatorChar);
            string full=Path.GetFullPath(Path.Combine(destination,relative));
            if(!full.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
            string parent=Path.GetDirectoryName(full);
            if(!string.IsNullOrEmpty(parent)){
                var info=new DirectoryInfo(parent);
                for(var dir=info;dir!=null;dir=dir.Parent)
                    if(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                Directory.CreateDirectory(FileGuard.NativePath(parent));
            }
            using var input=entry.Open();
            using var output=new FileStream(FileGuard.NativePath(full),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await Copy(input,output,entry.Length,null,token).ConfigureAwait(false);
            output.Flush(true);
        }
        if(!File.Exists(FileGuard.NativePath(Path.Combine(destination,Executable))))throw new InvalidDataException();
    }

    internal async Task Download(Stream file,Action<long> progress,CancellationToken token,HttpMessageHandler handler=null,Action<string> stage=null,Action<string> verified=null){
        bool disposeHandler=handler==null;
        var effective=handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
        using var client=new HttpClient(effective,disposeHandler);
        using var sums=new MemoryStream();
        stage?.Invoke("download");
        await Fetch(client,Sums,sums,null,token).ConfigureAwait(false);
        await Fetch(client,Zip,file,progress,token).ConfigureAwait(false);
        progress?.Invoke(-1);
        stage?.Invoke("verify");
        string hash=await Verify(file,Encoding.ASCII.GetString(sums.ToArray()),Zip.Name,token).ConfigureAwait(false);
        verified?.Invoke(hash);
    }
}
