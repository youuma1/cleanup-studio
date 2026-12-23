using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CleanupStudio;

internal static class UpdaterTests {
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
            if(req.Method!=HttpMethod.Get)throw new Exception("Expected GET");
            return Task.FromResult(respond(req));
        }
    }

    static byte[] Bundle(bool full,bool arm,byte marker=0){
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write((ushort)0x5a4d);
        buffer.Position=60;writer.Write(64);writer.Write(0x4550);writer.Write((ushort)(arm?0xaa64:0x8664));
        writer.Write(128L);writer.Write(Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE"));
        buffer.Position=128;writer.Write(6L);writer.Write(1);writer.Write("id");
        buffer.Position+=16;
        byte[] config=Encoding.UTF8.GetBytes("{\"runtimeOptions\":{\""+(full?"includedFrameworks":"frameworks")+"\":[]}}");
        writer.Write(200L);writer.Write((long)config.Length);
        buffer.Position=200;writer.Write(config);writer.Write(marker);
        return buffer.ToArray();
    }

    internal static void Run(string root,Action<bool,string> check,Action<Action,string> reject){
        const string zip="Lite-x64.zip",exe=UpdatePackage.Executable;
        string current=ReleaseChecker.CurrentVersion;
        string metadata=System.Text.Json.JsonSerializer.Serialize(new {
            tag_name="v"+current,html_url="https://github.com/"+ReleaseChecker.RepoSlug+"/releases/tag/v"+current
        });
        check(!ReleaseChecker.ParseRelease(metadata).UpdateAvailable,"Installed release never offers itself");
        check(ReleaseChecker.ParseRelease(metadata,"1.6.0").UpdateAvailable,"Update offered to v1.6.0");
        var settings=AppSettings.Defaults();
        DateTime now=DateTime.UtcNow;
        check(!Shell.Due(settings,now),"Updater disabled by default");
        settings.CheckUpdatesOnStartup=true;
        settings.LastUpdateCheckUtc=now.Ticks;
        check(!Shell.Due(settings,now.AddHours(23))&&Shell.Due(AppSettings.Normalize(settings),now.AddDays(1)),"Updater 24 hours");
        using var content=new MemoryStream("abc"u8.ToArray());
        string hash=UpdateSwap.Digest(content).ToLowerInvariant();
        void Verify(string lines)=>UpdatePackage.Verify(content,lines,zip,default).GetAwaiter().GetResult();
        Verify(hash+"  "+zip+"\r\n");
        reject(()=>Verify(new string('0',64)+"  "+zip),"Updater wrong hash");
        reject(()=>Verify(hash+"  "+zip+".bak"),"Updater exact checksum name");
        reject(()=>Verify(hash+"  "+zip+"\n"+hash+"  "+zip),"Updater duplicate checksum");
        var asset=new Asset(zip,3,new("https://github.com/releases/download/test"),new("https://api.github.com/assets/1"));
        void Fetch(Func<HttpRequestMessage,HttpResponseMessage> respond){
            using var client=new HttpClient(new Handler(respond));
            using var output=new MemoryStream();
            UpdatePackage.Fetch(client,asset,output,null,default).GetAwaiter().GetResult();
        }
        foreach(string url in new[]{"http://github.com/a","https://example.org/a","https://github.com/loop"}){
            int count=0;
            reject(()=>Fetch(_=>{
                if(++count>6)throw new Exception("Redirect budget");
                return new(HttpStatusCode.Redirect){Headers={Location=new Uri(url)}};
            }),"Updater rejects "+url);
        }
        Fetch(req=>req.RequestUri==asset.Download?new(HttpStatusCode.BadGateway):
            req.RequestUri==asset.Api&&req.Headers.Accept.ToString()=="application/octet-stream"?
                new(HttpStatusCode.OK){Content=new StringContent("abc")}:throw new Exception("Fallback"));
        check(true,"Updater REST fallback");
        reject(()=>Fetch(_=>new(HttpStatusCode.OK){Content=new StringContent("abcd")}),"Updater download size");
        string cache=Path.Combine(root,"update-download.zip");
        void Download(string digest,bool cancel=false){
            var checksums=new Asset("SHA256SUMS.txt",66+zip.Length,new("https://github.com/sums"),asset.Api);
            using var handle=FileGuard.CreateExclusiveNewFile(cache);
            using var file=new FileStream(handle,FileAccess.ReadWrite);
            FileGuard.DeleteOpenHandle(handle);
            var handler=new Handler(req=>new(HttpStatusCode.OK){
                Content=new StringContent(req.RequestUri==checksums.Download?digest+"  "+zip:"abc")
            });
            using var stop=new CancellationTokenSource();
            Task.Run(()=>new UpdatePackage(asset,checksums).Download(file,n=>{if(cancel&&n>0)stop.Cancel();},stop.Token,handler))
                .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }
        Download(hash);
        try{Download(hash,true);throw new Exception("Download ignored cancellation");}
        catch(OperationCanceledException){check(!File.Exists(cache),"Updater cancelled download removed");}
        reject(()=>Download(new string('f',64)),"Updater corrupt stream");
        check(!File.Exists(cache),"Updater removes temporary archive");
        void Unzip(string name,int size=1,int flags=0){
            using var bytes=new MemoryStream();
            using(var archive=new ZipArchive(bytes,ZipArchiveMode.Create,true)){
                var entry=archive.CreateEntry(name);
                entry.ExternalAttributes=flags;
                using var output=entry.Open();
                output.Write(new byte[size]);
            }
            bytes.Position=0;
            UpdatePackage.Extract(bytes,Stream.Null,default).GetAwaiter().GetResult();
        }
        Unzip(exe);
        foreach(var path in new[]{"../bad","/root","..\\exe","C:\\file","a:stream","packaging/licenses/../a.txt"})
            reject(()=>Unzip(path),"Updater rejects "+path);
        reject(()=>Unzip(exe,1000000),"Updater ZIP bomb");
        reject(()=>Unzip(exe,1,0x400),"Updater ZIP reparse");
        reject(()=>Unzip(exe,1,unchecked((int)0xa0000000)),"Updater ZIP symlink");
        foreach(bool arm in new[]{true,false})
        foreach(bool full in new[]{true,false}){
            string expected=(full?"Standalone":"Lite")+(arm?"-arm64":"-x64")+".zip";
            check(UpdatePackage.Variant(new MemoryStream(Bundle(full,arm)))==expected,"Updater "+expected);
        }
        check(UpdatePackage.Manager(@"C:\Scoop\apps\tool\current\app.exe").StartsWith("scoop ")&&
            UpdatePackage.Manager(@"C:\Microsoft\WinGet\Packages\app\app.exe").StartsWith("winget "),"Updater managed paths");
        string target=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"обновление 1")).FullName,exe);
        File.WriteAllBytes(target,Bundle(false,false));
        File.SetAttributes(target,FileAttributes.ReadOnly);
        try{check(!UpdateSwap.Writable(target),"Updater read-only fallback");}
        finally{File.SetAttributes(target,FileAttributes.Normal);}
        check(UpdateSwap.Writable(target),"Updater writable installation");
        foreach(int mode in new[]{0,1,2,3}){
            var id=Guid.NewGuid();
            string dir=UpdateSwap.Stage(target,id);
            FileGuard.CreateSettingsDirectory(dir);
            var data=Bundle(mode==0,mode==1,42);
            File.WriteAllBytes(Path.Combine(dir,exe),data);
            void Swap()=>UpdateSwap.Replace(target,id,UpdateSwap.Digest(new MemoryStream(data)),()=>{
                if(mode<2||File.ReadAllBytes(target)[^1]!=42)throw new Exception("Unexpected payload");
                return mode==3;
            });
            if(mode<3)reject(Swap,"Updater blocked mismatch or crash "+mode);
            else Swap();
            check(File.ReadAllBytes(target)[^1]==(mode==3?42:0),"Updater installed bytes "+mode);
        }
    }
}
