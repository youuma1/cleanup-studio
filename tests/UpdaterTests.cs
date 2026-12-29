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
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> respond,bool allowHead=false):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
            if(req.Method!=HttpMethod.Get&&!(allowHead&&req.Method==HttpMethod.Head))throw new Exception("Expected GET");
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
        string tag=ReleaseChecker.LatestPage.Replace("/latest","/tag/v2.0.0");
        int calls=0;
        ReleaseCheckResult Fallback(int status,string location,bool quota=true){
            calls=0;
            using var handler=new Handler(request=>{
                calls++;
                if(calls==1&&request.Method==HttpMethod.Get&&request.RequestUri==ReleaseChecker.BuildApiUri()){
                    var response=new HttpResponseMessage((HttpStatusCode)status);
                    if(quota)response.Headers.Add("X-RateLimit-Remaining","0");
                    return response;
                }
                if(calls!=2||request.Method!=HttpMethod.Head||request.RequestUri.AbsoluteUri!=ReleaseChecker.LatestPage||
                   request.Headers.Contains("Authorization")||request.Headers.Contains("X-GitHub-Api-Version"))
                    throw new Exception("Unexpected fallback request");
                var redirect=new HttpResponseMessage(HttpStatusCode.Found);
                if(location!=null)redirect.Headers.Location=new Uri(location,UriKind.RelativeOrAbsolute);
                return redirect;
            },allowHead:true);
            return ReleaseChecker.CheckLatestAsync(default,"1.7.0",handler:handler).GetAwaiter().GetResult();
        }
        foreach(int status in new[]{403,429,502,503,504}){
            var found=Fallback(status,tag,status==403);
            check(calls==2&&found.VersionOnly&&found.UpdateAvailable&&found.LatestVersion=="2.0.0"&&
                found.ReleaseUrl==tag&&found.Metadata=="","Public tag only after HTTP "+status);
            reject(()=>UpdatePackage.Select(found,zip),"Cannot install from redirect "+status);
        }
        check(!Fallback(429,tag.Replace("2.0.0","1.7.0")).UpdateAvailable,"Fallback same version");
        reject(()=>Fallback(403,tag,false),"Ordinary access denial is not a quota signal");
        check(calls==1,"No retry after access denial");
        foreach(var bad in new[]{null,"/relative",tag+"?url=other",tag+"-rc",tag+"#other",tag+"/..",
            tag.Replace("github.com","example.org"),tag.Replace("youuma1","other"),tag.Replace("https:","http:")})
            reject(()=>Fallback(429,bad),"Reject untrusted release redirect "+bad);
        reject(()=>ReleaseChecker.ParseRelease(metadata.Replace("/tag/v"+current,"/tag/v1.9.0")),"Tag and link must match");
        reject(()=>ReleaseChecker.ParseRelease(metadata.Insert(1,"\"draft\":true,")),"Reject draft release");
        reject(()=>ReleaseChecker.ParseRelease(metadata.Insert(1,"\"prerelease\":true,")),"Reject prerelease");
        var settings=AppSettings.Defaults();
        DateTime now=DateTime.UtcNow;
        check(!Shell.Due(settings,now),"Updater disabled by default");
        settings.CheckUpdatesOnStartup=true;
        settings.LastUpdateCheckUtc=now.Ticks;
        check(!Shell.Due(settings,now.AddHours(23))&&Shell.Due(AppSettings.Normalize(settings),now.AddDays(1)),"Updater 24 hours");
        check(Shell.Due(settings,now.AddDays(-2)),"Clock rollback cannot suppress checks indefinitely");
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
        // Stale update artifact pruning: cleans old .update-<guid> / CleanupUpdate-<guid>, preserves fresh and unrelated dirs
        string pruneRoot=Directory.CreateDirectory(Path.Combine(root,"prune-target")).FullName;
        string pruneTemp=Directory.CreateDirectory(Path.Combine(root,"prune-temp")).FullName;
        string oldStage=Path.Combine(pruneRoot,".update-"+Guid.NewGuid().ToString("N"));
        string freshStage=Path.Combine(pruneRoot,".update-"+Guid.NewGuid().ToString("N"));
        string unrelatedStage=Path.Combine(pruneRoot,".update-custom-keep");
        string oldHelper=Path.Combine(pruneTemp,"CleanupUpdate-"+Guid.NewGuid().ToString("N"));
        FileGuard.CreateSettingsDirectory(oldStage);
        FileGuard.CreateSettingsDirectory(freshStage);
        Directory.CreateDirectory(unrelatedStage);
        FileGuard.CreateSettingsDirectory(oldHelper);
        File.WriteAllBytes(Path.Combine(oldStage,exe),new byte[32]);
        File.WriteAllBytes(Path.Combine(oldStage,"previous.exe"),new byte[32]);
        File.WriteAllBytes(Path.Combine(freshStage,exe),new byte[32]);
        File.WriteAllBytes(Path.Combine(oldHelper,exe),new byte[32]);
        var aged=DateTime.UtcNow.AddDays(-2);
        string active=Path.Combine(pruneTemp,"CleanupUpdate-"+Guid.NewGuid().ToString("N"));
        FileGuard.CreateSettingsDirectory(active);
        File.WriteAllBytes(Path.Combine(active,"setup.exe"),[1]);
        File.WriteAllText(Path.Combine(active,"update-recovery.txt"),"keep");
        Directory.SetLastWriteTimeUtc(active,aged);
        Directory.SetLastWriteTimeUtc(oldStage,aged);
        Directory.SetLastWriteTimeUtc(oldHelper,aged);
        Directory.SetLastWriteTimeUtc(unrelatedStage,aged);
        check(!UpdateSwap.HasRecoveryCopy(pruneRoot),"Unmarked staging does not trigger a recovery notice");
        int pruned=UpdateSwap.PruneStaleArtifacts(pruneRoot,pruneTemp,TimeSpan.FromHours(24));
        check(pruned==2&&!Directory.Exists(oldStage)&&!Directory.Exists(oldHelper)&&
            Directory.Exists(freshStage)&&Directory.Exists(unrelatedStage),
            "UpdateSwap.PruneStaleArtifacts removes only aged update folders and preserves fresh/unrelated directories");

        check(File.Exists(Path.Combine(active,"setup.exe"))&&File.Exists(Path.Combine(active,"update-recovery.txt")),
            "Even an aged helper directory with unrelated or recovery data is untouched");
        // Recovery marker protects previous.exe from being pruned even after 24 hours
        string markedStage=Path.Combine(pruneRoot,".update-"+Guid.NewGuid().ToString("N"));
        FileGuard.CreateSettingsDirectory(markedStage);
        File.WriteAllBytes(Path.Combine(markedStage,"previous.exe"),new byte[32]);
        FileGuard.WriteNewText(Path.Combine(markedStage,UpdateSwap.RecoveryMarker),".marker","recovery-required");
        Directory.SetLastWriteTimeUtc(markedStage,aged);
        check(UpdateSwap.HasRecoveryCopy(pruneRoot)&&!UpdateSwap.HasRecoveryCopy(pruneTemp),"Report marked update backup only");
        int prunedMarked=UpdateSwap.PruneStaleArtifacts(pruneRoot,pruneTemp,TimeSpan.FromHours(24));
        check(prunedMarked==0&&Directory.Exists(markedStage)&&File.Exists(Path.Combine(markedStage,"previous.exe")),
            "UpdateSwap.PruneStaleArtifacts preserves aged recovery-marked directory and previous.exe");

        // A subsequent successful Replace clears superseded recovery-marked siblings
        string supTarget=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"superseded")).FullName,exe);
        File.WriteAllBytes(supTarget,Bundle(false,false,1));
        var oldId=Guid.NewGuid();
        string oldMarked=UpdateSwap.Stage(supTarget,oldId);
        FileGuard.CreateSettingsDirectory(oldMarked);
        File.WriteAllBytes(Path.Combine(oldMarked,"previous.exe"),Bundle(false,false,1));
        FileGuard.WriteNewText(Path.Combine(oldMarked,UpdateSwap.RecoveryMarker),".marker","recovery-required");
        // Foreign file in another marked dir must prevent deleting that directory
        var foreignId=Guid.NewGuid();
        string foreignMarked=UpdateSwap.Stage(supTarget,foreignId);
        FileGuard.CreateSettingsDirectory(foreignMarked);
        File.WriteAllBytes(Path.Combine(foreignMarked,"keep-me.txt"),[1,2,3]);
        FileGuard.WriteNewText(Path.Combine(foreignMarked,UpdateSwap.RecoveryMarker),".marker","recovery-required");
        check(UpdateSwap.HasRecoveryCopy(Path.GetDirectoryName(supTarget)),"Superseded recovery copy detected before next update");
        var nextId=Guid.NewGuid();
        string nextStage=UpdateSwap.Stage(supTarget,nextId);
        FileGuard.CreateSettingsDirectory(nextStage);
        var nextData=Bundle(false,false,99);
        File.WriteAllBytes(Path.Combine(nextStage,exe),nextData);
        UpdateSwap.Replace(supTarget,nextId,UpdateSwap.Digest(new MemoryStream(nextData)),()=>true);
        check(!Directory.Exists(oldMarked)&&File.Exists(Path.Combine(foreignMarked,"keep-me.txt"))&&!UpdateSwap.HasRecoveryCopy(Path.GetDirectoryName(supTarget)),
            "Successful Replace clears superseded recovery copy without deleting foreign files");
        // Symlinked/junctioned .update-<guid> directory must never be touched
        string outsideDir=Directory.CreateDirectory(Path.Combine(root,"outside-keep")).FullName;
        File.WriteAllBytes(Path.Combine(outsideDir,"previous.exe"),[7,8,9]);
        FileGuard.WriteNewText(Path.Combine(outsideDir,UpdateSwap.RecoveryMarker),".marker","recovery-required");
        string junctionStage=UpdateSwap.Stage(supTarget,Guid.NewGuid());
        using(var link=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",$"/c mklink /J \"{junctionStage}\" \"{outsideDir}\""){CreateNoWindow=true,UseShellExecute=false}))link.WaitForExit();
        check(UpdateSwap.ClearSupersededRecoveryCopies(Path.GetDirectoryName(supTarget),Guid.NewGuid())==0&&
            File.Exists(Path.Combine(outsideDir,"previous.exe"))&&File.Exists(Path.Combine(outsideDir,UpdateSwap.RecoveryMarker)),
            "ClearSupersededRecoveryCopies skips reparse/junction directories");
    }
}
