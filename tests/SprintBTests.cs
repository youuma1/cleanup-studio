using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using CleanupStudio;

internal static class SprintBTests {
    sealed class StubHandler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler {
        internal Uri LastUri;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            LastUri=request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }

    static string MakePngBase64(int w,int h){
        using var bmp=new Bitmap(w,h);
        using(var g=Graphics.FromImage(bmp)){g.Clear(Color.FromArgb(14,18,24));}
        using var ms=new MemoryStream();
        bmp.Save(ms,ImageFormat.Png);
        return Convert.ToBase64String(ms.ToArray());
    }

    internal static void CreateJunction(string linkPath,string targetPath){
        using var p=Process.Start(new ProcessStartInfo("cmd.exe",$"/c mklink /J \"{linkPath}\" \"{targetPath}\""){
            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true
        });
        p.WaitForExit(5000);
        if(p.ExitCode!=0)throw new IOException("mklink /J failed");
    }

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string root=Directory.CreateDirectory(Path.Combine(sandbox,"sprint-b")).FullName;

        // ============================================================
        // 1. C# PNG Clipboard & SaveFileDialog/FileGuard tests
        // ============================================================
        string validPngB64=MakePngBase64(1200,630);
        byte[] cleanPng=Shell.Card(validPngB64);
        check(cleanPng.Length>33&&cleanPng.Length<=Shell.MaxPngBytes&&
              cleanPng.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),
              "PNG card validation and re-encode");

        // Reject invalid payloads (wrong magic, wrong dimensions, oversized)
        reject(()=>Shell.Card(Convert.ToBase64String(Encoding.ASCII.GetBytes("NOT_A_PNG_PAYLOAD_12345678901234567890"))),"Reject non-PNG magic");
        reject(()=>Shell.Card(MakePngBase64(100,100)),"Reject wrong PNG dimensions");
        reject(()=>Shell.Card(Convert.ToBase64String(new byte[Shell.MaxPngBytes+10])),"Reject >2 MiB PNG payload");

        // Real STA Clipboard roundtrip
        if(Environment.GetEnvironmentVariable("CLEANUP_LIVE")=="True"||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"){
            bool clipOk=DiagnosticsService.RunSta(()=>{
                bool copied=Shell.CopyPngToClipboard(cleanPng);
                if(!copied||!Clipboard.ContainsImage())return false;
                using var img=Clipboard.GetImage();
                bool hasPng=Clipboard.ContainsData("PNG");
                return img!=null&&img.Width==1200&&img.Height==630&&hasPng;
            },TimeSpan.FromSeconds(10),CancellationToken.None);
            check(clipOk,"Real STA PNG clipboard write & readback");
        }else Console.WriteLine("SKIP clipboard roundtrip (requires -Live or GitHub Actions)");

        // Real FileGuard PNG save + rejection of non-.png and junction target
        string savedPng=Path.Combine(root,"share-card.png");
        Shell.SavePngFile(savedPng,cleanPng);
        check(File.Exists(savedPng)&&File.ReadAllBytes(savedPng).AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),
              "SavePngFile writes valid PNG via FileGuard");
        reject(()=>Shell.SavePngFile(savedPng,cleanPng),"SavePngFile refuses overwriting existing file");
        reject(()=>Shell.SavePngFile(savedPng+":alt.png",cleanPng),"SavePngFile rejects alternate data stream");
        reject(()=>Shell.SavePngFile(Path.Combine(root,"evil.exe"),cleanPng),"SavePngFile rejects non-.png");
        string realDir=Directory.CreateDirectory(Path.Combine(root,"png-real")).FullName;
        string juncDir=Path.Combine(root,"png-junc");
        CreateJunction(juncDir,realDir);
        reject(()=>new DropInspector().Inspect([juncDir],false),"Global drop rejects junction");
        reject(()=>Shell.SavePngFile(Path.Combine(juncDir,"out.png"),cleanPng),"SavePngFile rejects junction directory");
        reject(()=>FileGuard.WriteNewText(Path.Combine(juncDir,"out.html"),".html","private"),"Report export rejects junction directory");

        // RPC share.png limit check
        string shareRpc=JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="share.png",@params=new{png=validPngB64,save=false}});
        check(Rpc.Parse(Rpc.Page,shareRpc).Method=="share.png","RPC accepts valid share.png");
        string hugeShareRpc=JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="share.png",@params=new{png=new string('A',2_850_000),save=false}});
        reject(()=>Rpc.Parse(Rpc.Page,hugeShareRpc),"RPC rejects oversized share.png");

        // ============================================================
        // 2. Unified Undo Center desync edge-case tests
        // ============================================================
        string undoLocal=Directory.CreateDirectory(Path.Combine(root,"undo-local")).FullName;
        var undoVault=new QuarantineStore(Path.Combine(undoLocal,"Vault"));
        string undoSrc=Path.Combine(root,"undo-file.txt");
        File.WriteAllText(undoSrc,"hello-undo");
        var qEntry=undoVault.QuarantineFile(undoSrc,QuarantineKind.DiskAnalyzer,CancellationToken.None);
        var qUtc=DateTime.Parse(qEntry.QuarantinedAtUtc,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind);
        var undoVaultRow=new Shell.UndoRow("vault",qEntry.Id,qEntry.OriginalPath,qUtc);

        // Collision at original path -> "conflict" cleanly without crash or overwrite
        File.WriteAllText(undoSrc,"user-new-file");
        check(Shell.RollbackNonStartup(undoVaultRow,new TweakHistoryStore(undoLocal),undoVault,CancellationToken.None)=="conflict"&&
              File.ReadAllText(undoSrc)=="user-new-file","Undo detects restore collision without overwriting");
        File.Delete(undoSrc);

        // Purge entry externally -> "missing" cleanly without crash
        undoVault.PurgeEntry(qEntry.Id,CancellationToken.None);
        check(Shell.RollbackNonStartup(undoVaultRow,new TweakHistoryStore(undoLocal),undoVault,CancellationToken.None)=="missing",
              "Undo handles already-deleted quarantine entry gracefully");

        // Externally modified tweak -> timeline shows Conflict, rollback returns "conflict" without crash
        string hk=@"Software\CleanupStudioUndoEdge-"+Guid.NewGuid().ToString("N");
        try{
            var twStore=new TweakHistoryStore(undoLocal,hk+@"\");
            var twStoreFixture=new LegacyFixture(undoLocal,hk+@"\");
            var ext=TweakHistoryStore.Catalog.Single(x=>x.Id=="extensions");
            using var rKey=Registry.CurrentUser.CreateSubKey(hk);
            using var sub=rKey.CreateSubKey(ext.Key);
            sub.SetValue(ext.Name,1,RegistryValueKind.DWord);
            twStoreFixture.Seed(ext.Id);
            var dates=twStore.Dates();
            var twRow=new Shell.UndoRow("tweak",ext.Id,ext.Id,dates[ext.Id]);
            // External manual edit
            sub.SetValue(ext.Name,99,RegistryValueKind.DWord);
            var tl=Shell.BuildTimeline([],new(),twStore,undoVault);
            check(tl.Any(r=>r.Kind=="tweak"&&r.Key==ext.Id&&r.Conflict),"Undo timeline flags externally modified tweak");
            check(Shell.RollbackNonStartup(twRow,twStore,undoVault,CancellationToken.None)=="conflict"&&
                  (int)sub.GetValue(ext.Name)==99,"Undo handles externally modified tweak gracefully");
            // Revert value and undo cleanly, then attempt second rollback -> "missing"
            sub.SetValue(ext.Name,0,RegistryValueKind.DWord);
            check(Shell.RollbackNonStartup(twRow,twStore,undoVault,CancellationToken.None)=="ok","Undo restores unmodified tweak");
            check(Shell.RollbackNonStartup(twRow,twStore,undoVault,CancellationToken.None)=="missing","Undo handles stale tweak row gracefully");
        }finally{Registry.CurrentUser.DeleteSubKeyTree(hk,false);}

        // Leftover quarantine audit summary uses directory SizeBytes and accurate outcome status
        var lBatch=new[]{
            new ScanEntry{Path=@"C:\Test\LeftA",Directory=true,Length=0,SizeBytes=4096},
            new ScanEntry{Path=@"C:\Test\LeftB",Directory=true,Length=0,SizeBytes=2048}
        };
        var lAll=new LeftoverRecycleResult(2);
        lAll.Moved.Add(@"C:\Test\LeftA");
        lAll.Moved.Add(@"C:\Test\LeftB");
        var sumAll=Shell.SummarizeLeftoverQuarantine(lBatch,lAll);
        check(sumAll.Bytes==6144&&sumAll.Status=="ok","Leftover summary uses SizeBytes and ok status when all moved");
        var lPartial=new LeftoverRecycleResult(2);
        lPartial.Moved.Add(@"C:\Test\LeftA");
        var sumPartial=Shell.SummarizeLeftoverQuarantine(lBatch,lPartial);
        check(sumPartial.Bytes==4096&&sumPartial.Status=="partial","Leftover summary reports partial status and moved bytes");
        var lFailed=new LeftoverRecycleResult(2);
        var sumFailed=Shell.SummarizeLeftoverQuarantine(lBatch,lFailed);
        check(sumFailed.Bytes==0&&sumFailed.Status=="failed","Leftover summary reports failed status when nothing moved");
        var lCancelled=new LeftoverRecycleResult(2){Cancelled=true};
        lCancelled.Moved.Add(@"C:\Test\LeftA");
        var sumCancelled=Shell.SummarizeLeftoverQuarantine(lBatch,lCancelled);
        check(sumCancelled.Bytes==4096&&sumCancelled.Status=="cancelled","Leftover summary reports cancelled status");

        // ============================================================
        // 3. AI & ML Storage Radar tests
        // ============================================================
        string aiEnv=Directory.CreateDirectory(Path.Combine(root,"ai-env")).FullName;
        string aiProfile=Directory.CreateDirectory(Path.Combine(aiEnv,"profile")).FullName;
        string aiLocal=Directory.CreateDirectory(Path.Combine(aiEnv,"local")).FullName;
        string aiAppData=Directory.CreateDirectory(Path.Combine(aiEnv,"roaming")).FullName;
        FileGuard.CreateSettingsDirectory(Path.Combine(aiLocal,"CleanupStudio"));

        // 3a. Ollama fixture with 2 manifests sharing a common weight blob!
        string ollamaRoot=Directory.CreateDirectory(Path.Combine(aiProfile,".ollama","models")).FullName;
        string blobsDir=Directory.CreateDirectory(Path.Combine(ollamaRoot,"blobs")).FullName;
        string mDir=Directory.CreateDirectory(Path.Combine(ollamaRoot,"manifests","registry.ollama.ai","library","llama3")).FullName;

        string HexHash(string seed)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant();
        string sharedHex=HexHash("shared-base-weights");
        string uniqueAHex=HexHash("model-a-config");
        string uniqueBHex=HexHash("model-b-config");

        string sharedBlobPath=Path.Combine(blobsDir,"sha256-"+sharedHex);
        string uniqueABlobPath=Path.Combine(blobsDir,"sha256-"+uniqueAHex);
        string uniqueBBlobPath=Path.Combine(blobsDir,"sha256-"+uniqueBHex);
        File.WriteAllBytes(sharedBlobPath,new byte[4096]);
        File.WriteAllBytes(uniqueABlobPath,new byte[512]);
        File.WriteAllBytes(uniqueBBlobPath,new byte[768]);

        string manifestA=Path.Combine(mDir,"latest");
        string manifestB=Path.Combine(mDir,"q4");
        File.WriteAllText(manifestA,JsonSerializer.Serialize(new{
            config=new{digest="sha256:"+uniqueAHex},
            layers=new[]{new{digest="sha256:"+sharedHex}}
        }));
        File.WriteAllText(manifestB,JsonSerializer.Serialize(new{
            config=new{digest="sha256:"+uniqueBHex},
            layers=new[]{new{digest="sha256:"+sharedHex}}
        }));

        // 3b. HuggingFace Hub: models--* + .incomplete + datasets--* (MUST NEVER BE TOUCHED!)
        string hfHub=Directory.CreateDirectory(Path.Combine(aiProfile,".cache","huggingface","hub")).FullName;
        string hfModelBlobs=Directory.CreateDirectory(Path.Combine(hfHub,"models--org--demo","blobs")).FullName;
        string hfIncomplete=Path.Combine(hfModelBlobs,"part123.incomplete");
        File.WriteAllBytes(hfIncomplete,new byte[2048]);
        File.SetLastWriteTimeUtc(hfIncomplete,DateTime.UtcNow.AddHours(-1));
        File.WriteAllBytes(Path.Combine(hfModelBlobs,"weights.safetensors"),new byte[3000]);
        string hfDatasetDir=Directory.CreateDirectory(Path.Combine(hfHub,"datasets--org--private")).FullName;
        File.WriteAllBytes(Path.Combine(hfDatasetDir,"train.parquet"),new byte[5000]);

        // 3c. GGUF / safetensors + duplicates + source/config protection + junction skip
        string customA=Directory.CreateDirectory(Path.Combine(aiEnv,"custom-a")).FullName;
        string customB=Directory.CreateDirectory(Path.Combine(aiEnv,"custom-b")).FullName;
        byte[] dupPayload=Enumerable.Range(0,4000).Select(i=>(byte)(i%251)).ToArray();
        string gguf1=Path.Combine(customA,"phi-3.gguf");
        string gguf2=Path.Combine(customB,"phi-3-copy.gguf");
        string stFile=Path.Combine(customA,"sdxl.safetensors");
        string pySource=Path.Combine(customA,"train.py");
        string cfgJson=Path.Combine(customA,"config.json");
        File.WriteAllBytes(gguf1,dupPayload);
        File.WriteAllBytes(gguf2,dupPayload);
        File.WriteAllBytes(stFile,new byte[2500]);
        File.WriteAllText(pySource,"print('never touch')");
        File.WriteAllText(cfgJson,"{\"keep\":true}");

        // Junction inside customA pointing to an outside folder with a .gguf
        string outsideAi=Directory.CreateDirectory(Path.Combine(aiEnv,"outside-ai")).FullName;
        string outsideGguf=Path.Combine(outsideAi,"secret.gguf");
        File.WriteAllBytes(outsideGguf,new byte[6000]);
        CreateJunction(Path.Combine(customA,"junc-models"),outsideAi);

        var aiOpts=new AiRadarOptions{
            UserProfile=aiProfile,
            LocalAppData=aiLocal,
            AppData=aiAppData,
            CustomFolders=[customA,customB],
            MinModelBytes=1000,
            IncludeDefaultCaches=true,
            ActiveProcessProvider=()=>[]
        };

        string project=Directory.CreateDirectory(Path.Combine(root,"inventory",".gemini","antigravity","scratch","sample","models")).FullName;
        File.WriteAllBytes(Path.Combine(project,"example.basalt"),new byte[3400]);
        File.WriteAllBytes(Path.Combine(project,"example.gguf"),new byte[2200]);
        File.WriteAllBytes(Path.Combine(project,"mmproj-F16.gguf"),new byte[1200]);
        var inventory=AiRadar.Scan(new AiRadarOptions{UserProfile=Path.Combine(root,"inventory"),MinModelBytes=1000,
            IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]},CancellationToken.None);
        check(inventory.TotalModels==2&&inventory.Items.Count==2&&inventory.Items.All(x=>x.Reviewable&&x.CanDirectDelete)&&
            inventory.Items.Any(x=>x.Format=="basalt")&&inventory.Items.Any(x=>x.Format=="gguf"&&x.Blocks.Length==1),
            "Antigravity models are reviewable and deletable directly with their projector bundled");
        var preview=JsonSerializer.Serialize(Shell.FolderPreview(project));
        check(preview.Contains("\"files\":3")&&preview.Contains("\"bytes\":6800")&&!preview.Contains("example"),
            "Folder preview returns aggregate metadata only");
        var aiScan=AiRadar.Scan(aiOpts,CancellationToken.None);
        var ollamaA=aiScan.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Name=="llama3:latest");
        var ollamaB=aiScan.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Name=="llama3:q4");
        check(ollamaA!=null&&ollamaB!=null&&ollamaA.SharedBlobCount==1&&ollamaB.SharedBlobCount==1&&
              ollamaA.UniqueBytes<ollamaA.SizeBytes,"AI Radar detects Ollama shared blobs accurately");
        check(aiScan.Items.Any(x=>x.Format=="hf-incomplete"&&x.Path==hfIncomplete),"AI Radar detects HuggingFace .incomplete");
        check(!aiScan.Items.Any(x=>x.Path.Contains("datasets--org--private",StringComparison.OrdinalIgnoreCase)),
              "AI Radar never includes HuggingFace datasets");
        check(!aiScan.Items.Any(x=>x.Path.EndsWith("train.py")||x.Path.EndsWith("config.json")),
              "AI Radar never touches source code or config files");
        check(!aiScan.Items.Any(x=>x.Path.Contains("secret.gguf",StringComparison.OrdinalIgnoreCase))&&aiScan.Skipped>0,
              "AI Radar skips junctions safely");
        var dup1=aiScan.Items.SingleOrDefault(x=>x.Path==gguf1);
        var dup2=aiScan.Items.SingleOrDefault(x=>x.Path==gguf2);
        check(dup1!=null&&dup2!=null&&!string.IsNullOrEmpty(dup1.DuplicateGroup)&&dup1.DuplicateGroup==dup2.DuplicateGroup&&
              aiScan.DuplicateBytes==dupPayload.Length,"AI Radar detects duplicate models by size + SHA-256");
        check(aiScan.Items.Any(x=>x.Path==stFile&&x.Format=="safetensors"),"AI Radar detects .safetensors");

        // Active process blocks quarantine
        var busyOpts=new AiRadarOptions{
            UserProfile=aiProfile,LocalAppData=aiLocal,AppData=aiAppData,MinModelBytes=1000,
            ActiveProcessProvider=()=>["ollama"]
        };
        var busyScan=AiRadar.Scan(busyOpts,CancellationToken.None);
        check(busyScan.Items.Where(x=>x.Platform=="Ollama").All(x=>x.Busy),"AI Radar flags Ollama busy when process running");
        var aiVault=new QuarantineStore(Path.Combine(aiLocal,"AiVault"));
        var aiRules=new Exclusions(aiLocal,aiProfile);
        check(ollamaA.Reviewable,"Ollama model with shared blob is selectable because shared blobs are preserved");
        // Capture a scan before the second manifest appears, then exercise live reference checks.
        string saved=File.ReadAllText(manifestB);
        File.Delete(manifestB);
        ollamaA=AiRadar.Scan(aiOpts,default).Items.Single(x=>x.Path==manifestA);
        File.WriteAllText(manifestB,saved);
        reject(()=>AiRadar.QuarantineSelected([ollamaA],aiRules,aiVault,CancellationToken.None,()=>["ollama"]),
               "AI Radar blocks quarantine while ollama is active");

        // E2E Quarantine of Ollama model A + duplicate gguf2 + hf .incomplete (with progress callback)
        var hfIncItem=aiScan.Items.Single(x=>x.Path==hfIncomplete);
        var progressEvents=new List<(int done,int total,long moved,long totalBytes,string item)>();
        var qOutcome=AiRadar.QuarantineSelected([ollamaA,dup2,hfIncItem],aiRules,aiVault,CancellationToken.None,()=>[],
            (d,tot,m,tb,name)=>progressEvents.Add((d,tot,m,tb,name)));
        check(progressEvents.Count>=3&&progressEvents.Any(e=>e.total==3&&e.totalBytes>0&&!string.IsNullOrEmpty(e.item))&&
              progressEvents[^1].done==3&&progressEvents[^1].moved==qOutcome.FreedBytes,
              "AI Radar reports real transfer progress during quarantine");
        check(!File.Exists(manifestA)&&!File.Exists(uniqueABlobPath)&&
              File.Exists(sharedBlobPath)&&File.Exists(manifestB)&&File.Exists(uniqueBBlobPath)&&
              qOutcome.PreservedSharedBlobs==1,
              "AI Radar Ollama quarantine preserves shared blob for remaining model");
        check(!File.Exists(gguf2)&&File.Exists(gguf1)&&!File.Exists(hfIncomplete)&&
              File.Exists(pySource)&&File.Exists(cfgJson)&&File.Exists(outsideGguf),
              "AI Radar quarantines selected duplicate & incomplete while preserving originals/sources/outside");
        check(aiVault.ListEntries().All(e=>e.Kind==QuarantineKind.AiModel)&&aiVault.ListEntries().Length==4,
              "AI Radar records reversible QuarantineKind.AiModel entries");
        foreach(var entry in aiVault.ListEntries().DistinctBy(e=>e.GroupId??e.Id))aiVault.RestoreEntry(entry.Id,CancellationToken.None);
        check(File.Exists(manifestA)&&File.Exists(uniqueABlobPath)&&File.Exists(gguf2)&&File.Exists(hfIncomplete),
              "AI Radar quarantine entries restore cleanly");

        // ============================================================
        // 4. Storage Forecast & Smart Downloads Sweeper tests
        // ============================================================
        var today=new DateTime(2026,12,13);
        const long GiB=1024L*1024L*1024L;
        var decliningSamples=new[]{
            new SpaceSample{Date=today.AddDays(-8),Free=36*GiB},
            new SpaceSample{Date=today.AddDays(-6),Free=32*GiB},
            new SpaceSample{Date=today.AddDays(-4),Free=28*GiB},
            new SpaceSample{Date=today.AddDays(-2),Free=24*GiB},
            new SpaceSample{Date=today,Free=20*GiB}
        };
        var fDecline=StorageForecast.Compute("C:\\",20*GiB,500*GiB,decliningSamples,"SteamLibrary",today);
        check(fDecline.Status=="declining"&&fDecline.DaysUntilFull==10&&fDecline.BytesPerWeek==-14*GiB&&fDecline.DriverName=="SteamLibrary",
              "Storage Forecast calculates linear declining trend accurately");

        var stableSamples=new[]{
            new SpaceSample{Date=today.AddDays(-6),Free=100*GiB},
            new SpaceSample{Date=today.AddDays(-3),Free=102*GiB},
            new SpaceSample{Date=today,Free=105*GiB}
        };
        var fStable=StorageForecast.Compute("C:\\",105*GiB,500*GiB,stableSamples,null,today);
        check(fStable.Status=="stable"&&fStable.DaysUntilFull==null,"Storage Forecast reports calm stable status");

        var fewSamples=new[]{
            new SpaceSample{Date=today.AddDays(-1),Free=50*GiB},
            new SpaceSample{Date=today,Free=48*GiB}
        };
        var fFew=StorageForecast.Compute("C:\\",48*GiB,500*GiB,fewSamples,null,today);
        check(fFew.Status=="insufficient"&&fFew.DaysUntilFull==null,"Storage Forecast handles <3 samples without fabricated numbers");

        // Smart Downloads Sweeper
        string dlDir=Directory.CreateDirectory(Path.Combine(root,"Downloads")).FullName;
        DateTime nowUtc=DateTime.UtcNow;
        string MakeDl(string name,int sizeBytes,int ageDays){
            string p=Path.Combine(dlDir,name);
            File.WriteAllBytes(p,new byte[sizeBytes]);
            File.SetLastWriteTimeUtc(p,nowUtc.AddDays(-ageDays));
            return p;
        }
        string oldExe=MakeDl("installer.exe",5000,45);
        string oldIso=MakeDl("ubuntu.iso",8000,70);
        string oldZip=MakeDl("backup.zip",6000,35);
        string freshExe=MakeDl("fresh.exe",6000,5);
        string tinyExe=MakeDl("tiny.exe",100,90);
        string docFile=MakeDl("contract.docx",9000,120);
        string jpgFile=MakeDl("vacation.jpg",9000,120);
        string csFile=MakeDl("Program.cs",9000,120);

        var swScan30=DownloadsSweeper.Scan(dlDir,minAgeDays:30,minSizeBytes:2000,null,CancellationToken.None,nowUtc);
        check(swScan30.Items.Count==3&&
              swScan30.Items.Any(x=>x.Path==oldExe)&&swScan30.Items.Any(x=>x.Path==oldIso)&&swScan30.Items.Any(x=>x.Path==oldZip)&&
              !swScan30.Items.Any(x=>x.Path==freshExe||x.Path==tinyExe||x.Path==docFile||x.Path==jpgFile||x.Path==csFile),
              "Smart Downloads Sweeper filters extensions/age/size and never touches docx/jpg/code");

        var swScan60=DownloadsSweeper.Scan(dlDir,minAgeDays:60,minSizeBytes:2000,null,CancellationToken.None,nowUtc);
        check(swScan60.Items.Count==1&&swScan60.Items[0].Path==oldIso,"Smart Downloads Sweeper respects 60-day filter");

        var swVault=new QuarantineStore(Path.Combine(aiLocal,"SwVault"));
        var swOut=DownloadsSweeper.QuarantineSelected(swScan30.Items.ToArray(),aiRules,swVault,CancellationToken.None);
        check(swOut.QuarantinedCount==3&&!File.Exists(oldExe)&&!File.Exists(oldIso)&&!File.Exists(oldZip)&&
              File.Exists(docFile)&&File.Exists(jpgFile)&&File.Exists(csFile)&&File.Exists(freshExe)&&
              swVault.ListEntries().All(e=>e.Kind==QuarantineKind.Downloads),
              "Smart Downloads Sweeper quarantines selected files safely");
        foreach(var e in swVault.ListEntries())swVault.RestoreEntry(e.Id,CancellationToken.None);
        check(File.Exists(oldExe)&&File.Exists(oldIso)&&File.Exists(oldZip),"Smart Downloads quarantine restores cleanly");

        // ============================================================
        // 5. Trust & Security Center (AuditLog + FileGuard + Privacy) & GitHub Release Checker
        // ============================================================
        string auditLocal=Directory.CreateDirectory(Path.Combine(root,"audit-local")).FullName;
        var audit=new AuditLogStore(auditLocal);
        audit.Append("ai",2,12345,"ok",true,@"C:\Users\SecretUser\llama.gguf");
        var rawEntries=audit.Load(privacy:false);
        var privEntries=audit.Load(privacy:true);
        check(rawEntries.Length==1&&rawEntries[0].Detail.Contains("SecretUser"),"AuditLog persists via FileGuard");
        check(privEntries.Length==1&&privEntries[0].Detail=="••••"&&!privEntries[0].Detail.Contains("SecretUser"),
              "AuditLog respects Privacy Mode masking");
        string auditPath=Path.Combine(AppSettings.AppDataDirectory(auditLocal),"audit-log.json");
        FileGuard.ValidateSettingsFile(auditPath);
        check(true,"AuditLog file passes FileGuard ACL validation");
        var badId=new AuditEntry{Id="PrivateCanary",Utc=rawEntries[0].Utc,Kind="ai"};
        var badDate=new AuditEntry{Id=rawEntries[0].Id,Utc="PrivateCanary",Kind="ai"};
        File.WriteAllText(auditPath,System.Text.Json.JsonSerializer.Serialize(new[]{badId,rawEntries[0],badDate}));
        check(audit.Load(true).Length==1&&!audit.Export(true,true).Contains("PrivateCanary")&&
            !audit.Export(true,false).Contains("PrivateCanary"),"Audit drops malformed metadata without losing valid entries");

        string exportJson=Path.Combine(root,"audit-export.json");
        audit.SaveExport(exportJson,privacy:true,json:true);
        string exportedText=File.ReadAllText(exportJson);
        check(exportedText.Contains("\"privacy\": true")&&!exportedText.Contains("SecretUser"),
              "AuditLog private export redacts sensitive details");
        reject(()=>audit.SaveExport(Path.Combine(juncDir,"audit.json"),true,true),"AuditLog export rejects junction directory");
        reject(()=>audit.SaveExport(exportJson,true,true),"AuditLog export refuses overwriting existing file");
        reject(()=>audit.SaveExport(exportJson+":stream.json",true,true),"AuditLog export rejects alternate data stream");
        reject(()=>audit.SaveExport(Path.Combine(root,"audit.txt"),true,true),"AuditLog export rejects mismatched extension");
        reject(()=>WinGet.ExportPackagesAsync(Path.Combine(root,"packages.txt"),CancellationToken.None).GetAwaiter().GetResult(),"WinGet export rejects non-.json extension");
        reject(()=>WinGet.ExportPackagesAsync(exportJson,CancellationToken.None).GetAwaiter().GetResult(),"WinGet export refuses overwriting existing file");
        reject(()=>WinGet.ExportPackagesAsync(Path.Combine(juncDir,"packages.json"),CancellationToken.None).GetAwaiter().GetResult(),"WinGet export rejects junction directory");

        // PhotoPreview JPEG with 0xFF fill bytes and truncated SOF marker
        string jpgPath=Path.Combine(root,"padded.jpg");
        using(var bmp=new System.Drawing.Bitmap(16,12))
        using(var ms=new MemoryStream()){
            bmp.Save(ms,System.Drawing.Imaging.ImageFormat.Jpeg);
            var raw=ms.ToArray();
            // Insert an extra 0xFF fill byte before the first marker after SOI (valid ITU-T T.81)
            var padded=new byte[raw.Length+1];
            padded[0]=raw[0];padded[1]=raw[1];padded[2]=0xFF;
            Array.Copy(raw,2,padded,3,raw.Length-2);
            File.WriteAllBytes(jpgPath,padded);
        }
        var jpgEntry=FileGuard.Capture(jpgPath,false);
        var thumb=PhotoPreview.Load(jpgEntry,privacy:false);
        check(thumb!=null&&thumb.width==16&&thumb.height==12,"PhotoPreview decodes JPEG with 0xFF marker padding");
        string badJpg=Path.Combine(root,"truncated-sof.jpg");
        File.WriteAllBytes(badJpg,[0xFF,0xD8,0xFF,0xC0,0x00,0x04,0x08,0x00,0xFF,0xD9,0,0,0,0,0,0,0,0,0,0,0,0,0,0]);
        check(PhotoPreview.Load(FileGuard.Capture(badJpg,false),privacy:false)==null,"PhotoPreview rejects truncated SOF marker");

        // GitHub Releases API parser + strict https://github.com/ validation
        string validJson=JsonSerializer.Serialize(new{
            tag_name="v1.2.0",
            html_url=$"https://github.com/{ReleaseChecker.RepoSlug}/releases/tag/v1.2.0",
            body="## What's new\n- AI Radar",
            published_at="2026-12-13T10:00:00Z"
        });
        var parsedNew=ReleaseChecker.ParseRelease(validJson,"1.0.0");
        check(parsedNew.UpdateAvailable&&parsedNew.LatestVersion=="1.2.0"&&parsedNew.Changelog.Contains("AI Radar")&&
              parsedNew.ReleaseUrl.StartsWith("https://github.com/"),"GitHub Releases parser detects newer release");

        var parsedSame=ReleaseChecker.ParseRelease(validJson.Replace("v1.2.0","v1.0.0"),"1.0.0");
        check(!parsedSame.UpdateAvailable,"GitHub Releases parser detects up-to-date version");

        foreach(var badUrl in new[]{
            $"https://evil.example/{ReleaseChecker.RepoSlug}/releases/tag/v1.2.0",
            $"http://github.com/{ReleaseChecker.RepoSlug}/releases/tag/v1.2.0",
            "javascript:alert(1)",
            "https://github.com/OtherOwner/OtherRepo/releases/tag/v1.2.0",
            $"https://user:pass@github.com/{ReleaseChecker.RepoSlug}/releases/tag/v1.2.0"
        }){
            string badJson=JsonSerializer.Serialize(new{tag_name="v1.2.0",html_url=badUrl,body="x"});
            reject(()=>ReleaseChecker.ParseRelease(badJson,"1.0.0"),"Reject untrusted release URL: "+badUrl);
        }

        // Mock HttpClient CheckLatestAsync (zero real network needed, exact API URI checked)
        var stub=new StubHandler(_=>new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(validJson,Encoding.UTF8,"application/json")
        });
        var fetched=ReleaseChecker.CheckLatestAsync(CancellationToken.None,"1.0.0",ReleaseChecker.RepoSlug,stub).GetAwaiter().GetResult();
        check(stub.LastUri==new Uri($"https://api.github.com/repos/{ReleaseChecker.RepoSlug}/releases/latest")&&
              fetched.UpdateAvailable&&fetched.LatestVersion=="1.2.0",
              "ReleaseChecker calls exact GitHub API URL with 0 startup calls");

        // Cleanup profile-scoped scan (Basic = 14 categories + Recycle Bin = 15 rows; no Developer/Telegram categories)
        var basicWf=new Workflow(aiLocal,aiAppData,aiProfile,()=>0);
        var basicReq=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="cleanup.scan",@params=new{profile=0}}));
        var basicRes=JsonSerializer.SerializeToElement(Task.Run(()=>basicWf.Dispatch(basicReq,(_,_)=>false,_=>{})).GetAwaiter().GetResult());
        var basicIds=basicRes.GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("id").GetString()).ToHashSet();
        check(basicIds.Count==CleanupCatalog.Rules.Count(r=>CleanupCatalog.MatchesProfile(r.Profile,CleanupProfile.Basic))+1&&basicIds.Contains("bin")&&basicIds.Contains("user-temp-files")&&
              !basicIds.Contains("dev-npm-cache")&&!basicIds.Contains("media-telegram-cache"),
              "Cleanup profile scan scans only selected profile categories");
        reject(()=>Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="cleanup.scan",@params=new{profile=9}})),
              "RPC rejects out-of-range cleanup profile");

        // RPC validation for new Sprint B methods
        check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="ai.scan",@params=new{}})).Method=="ai.scan","RPC ai.scan");
        check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="disk.forecast",@params=new{}})).Method=="disk.forecast","RPC disk.forecast");
        check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="trust.status",@params=new{}})).Method=="trust.status","RPC trust.status");
        check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="updates.check",@params=new{}})).Method=="updates.check","RPC updates.check");
        check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="sweeper.scan",@params=new{minDays=30,minMb=50}})).Method=="sweeper.scan","RPC sweeper.scan");
        reject(()=>Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="sweeper.scan",@params=new{minDays=-1,minMb=50}})),"RPC rejects negative minDays");
        var repeatedId=Guid.NewGuid();
        reject(()=>Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="ai.prepare",
            @params=new{scanId=Guid.NewGuid(),ids=new[]{repeatedId,repeatedId},direct=true}})),"RPC rejects duplicate AI deletion IDs");
        reject(()=>Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="ai.execute",
            @params=new{planId=Guid.NewGuid(),confirmed=false}})),"RPC rejects false AI deletion confirmation");
        reject(()=>Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="ai.prepare",@params=new{scanId=Guid.Empty,ids=new[]{Guid.NewGuid()}}})),"RPC rejects empty ai scanId");
    }
}
