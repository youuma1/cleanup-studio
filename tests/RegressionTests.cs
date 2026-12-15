using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class RegressionTests {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string lpFileName,string lpExistingFileName,IntPtr lpSecurityAttributes);

    static byte[] Bytes(int seed,int length)=>Enumerable.Range(0,length).Select(i=>(byte)((i*37+seed)%251)).ToArray();
    static string Hex(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    static string HexText(string text)=>Hex(Encoding.UTF8.GetBytes(text));

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        TestProtectedPaths(sandbox,check,reject);
        TestQuarantineCrashSafety(sandbox,check,reject);
        TestAiRadarRegressions(sandbox,check,reject);
        TestComfyUiRegressions(sandbox,check,reject);
        TestOldFoldersQuarantine(sandbox,check,reject);
        TestPrivacyAndRpc(sandbox,check);
        TestStorageChangesWindows(sandbox,check);
        TestSizeAndBinPlan(sandbox,check);
        TestWinGetCancellation(check);
    }

    static void TestProtectedPaths(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string root=Path.Combine(sandbox,"protected");
        Directory.CreateDirectory(root);
        var rules=new Exclusions(Path.Combine(root,"rules"),Path.Combine(root,"profile"));
        var vault=new QuarantineStore(Path.Combine(root,"vault"));
        string vhdx=Path.Combine(root,"disk.vhdx");
        File.WriteAllBytes(vhdx,Bytes(1,4096));
        reject(()=>vault.QuarantineFile(FileGuard.Capture(vhdx),null,QuarantineKind.DiskAnalyzer,default),"vhdx file cannot be quarantined");
        reject(()=>DuplicateQuarantineService.Check(rules,vhdx),"duplicate path guard rejects vhdx");
        check(File.Exists(vhdx)&&vault.ListEntries().Length==0,"vhdx intact after rejected file quarantine");

        string dir=Path.Combine(root,"wsl-root");
        Directory.CreateDirectory(dir);
        string nested=Path.Combine(dir,"ext4.vhdx");
        File.WriteAllBytes(nested,Bytes(2,4096));
        reject(()=>vault.QuarantineDirectory(FileGuard.Capture(dir,true),null,default),"directory containing vhdx cannot be quarantined");
        check(File.Exists(nested)&&vault.ListEntries().Length==0,"vhdx intact after rejected directory quarantine");
        check(ProtectedPaths.IsInProtectedVirtualDiskRoot(nested,new[]{dir})&&
              !ProtectedPaths.IsInProtectedVirtualDiskRoot(vhdx,new[]{dir}),"WSL root prefix guard");
    }

    static void TestQuarantineCrashSafety(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string root=Path.Combine(sandbox,"journal-vault");
        FileGuard.CreateSettingsDirectory(root);
        string items=Path.Combine(root,"items");
        FileGuard.CreateSettingsDirectory(items);
        var store=new QuarantineStore(root);
        string id="0123456789abcdef0123456789abcdef";
        var entry=new QuarantineEntry{
            Id=id,Kind=QuarantineKind.Leftover,OriginalPath=Path.Combine(sandbox,"journal-original"),
            QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=2048,FileCount=2,IsDirectory=true
        };
        string partial=Path.Combine(items,id);
        Directory.CreateDirectory(partial);
        File.WriteAllBytes(Path.Combine(partial,"one.bin"),Bytes(3,1024));
        using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(root,"pending.log")),FileAccess.Write)){
            log.Write(Encoding.UTF8.GetBytes("Prepared "+JsonSerializer.Serialize(entry)+"\n"));
        }
        check(store.ListEntries().Length==0,"unfinished QuarantineDirectory journal is not recovered");

        using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(root,"pending.log")),FileAccess.Write)){
            log.Write(Encoding.UTF8.GetBytes("Prepared "+JsonSerializer.Serialize(entry)+"\nCompleted "+id+"\n"));
        }
        check(store.ListEntries().Length==1&&store.ListEntries()[0].Id==id,"completed QuarantineDirectory journal is recovered");

        // Restore journal: a file that was already moved back before the manifest update
        // must be reconciled instead of blocking the whole group forever.
        string restoreRoot=Path.Combine(sandbox,"restore-journal-vault");
        var restoreStore=new QuarantineStore(restoreRoot);
        string source=Path.Combine(sandbox,"restore-journal-a.bin");
        File.WriteAllBytes(source,Bytes(4,1500));
        var rec=restoreStore.QuarantineFile(FileGuard.Capture(source),null,QuarantineKind.DiskAnalyzer,default);
        string payload=Path.Combine(restoreStore.ItemsDirectory,rec.Id);
        File.Move(payload,source);
        using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(restoreRoot,"restore.log")),FileAccess.Write)){
            log.Write(Encoding.UTF8.GetBytes("Prepared "+JsonSerializer.Serialize(rec)+"\n"));
        }
        check(restoreStore.ListEntries().Length==0&&File.Exists(source),"restore journal reconciles an applied move");

        // Group restore interrupted after the first member: report the failure, then resume.
        string groupRoot=Path.Combine(sandbox,"restore-group-vault");
        var groupStore=new QuarantineStore(groupRoot);
        string dirA=Directory.CreateDirectory(Path.Combine(sandbox,"group-a")).FullName;
        string dirB=Directory.CreateDirectory(Path.Combine(sandbox,"group-b")).FullName;
        string fileA=Path.Combine(dirA,"a.bin"),fileB=Path.Combine(dirB,"b.bin");
        File.WriteAllBytes(fileA,Bytes(5,1200));File.WriteAllBytes(fileB,Bytes(6,1300));
        var a=groupStore.QuarantineFile(FileGuard.Capture(fileA),null,"AiModel",default,groupId:"group-resume");
        var b=groupStore.QuarantineFile(FileGuard.Capture(fileB),null,"AiModel",default,groupId:"group-resume");
        Directory.Delete(dirB);
        File.WriteAllText(dirB,"blocker");
        bool failed=false;
        try{groupStore.RestoreEntry(a.Id,default);}catch(IOException){failed=true;}
        check(failed&&File.Exists(fileA)&&File.Exists(dirB)&&groupStore.ListEntries().Single().Id==b.Id,
            "grouped restore persists the first member before a later failure");
        File.Delete(dirB);
        Directory.CreateDirectory(dirB);
        groupStore.RestoreEntry(b.Id,default);
        check(File.Exists(fileA)&&File.Exists(fileB)&&groupStore.ListEntries().Length==0,
            "grouped restore resumes after a partial failure");
    }

    static void TestAiRadarRegressions(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        // Ollama: a hardlinked blob must not abort the scan.
        string profile=Directory.CreateDirectory(Path.Combine(sandbox,"ai-profile")).FullName;
        string local=Directory.CreateDirectory(Path.Combine(sandbox,"ai-local")).FullName;
        string roaming=Directory.CreateDirectory(Path.Combine(sandbox,"ai-roaming")).FullName;
        string ollama=Path.Combine(profile,".ollama","models");
        string blobs=Directory.CreateDirectory(Path.Combine(ollama,"blobs")).FullName;
        string manifests=Directory.CreateDirectory(Path.Combine(ollama,"manifests","registry.ollama.ai","library","edge")).FullName;
        string layerHex=HexText("hardlinked layer"),configHex=HexText("config"),configBHex=HexText("config-b");
        string layer=Path.Combine(blobs,"sha256-"+layerHex),config=Path.Combine(blobs,"sha256-"+configHex),configB=Path.Combine(blobs,"sha256-"+configBHex);
        File.WriteAllBytes(layer,Bytes(7,4096));File.WriteAllBytes(config,Bytes(8,512));File.WriteAllBytes(configB,Bytes(17,640));
        string alias=Path.Combine(local,"blob-hardlink-alias.bin");
        bool linked=CreateHardLink(alias,layer,IntPtr.Zero);
        check(linked,"Ollama hardlink fixture created");
        string manifestA=Path.Combine(manifests,"latest"),manifestB=Path.Combine(manifests,"second");
        File.WriteAllText(manifestA,JsonSerializer.Serialize(new{
            config=new{digest="sha256:"+configHex},
            layers=new[]{new{digest="sha256:"+layerHex}}
        }));
        File.WriteAllText(manifestB,JsonSerializer.Serialize(new{
            config=new{digest="sha256:"+configBHex},
            layers=new[]{new{digest="sha256:"+layerHex}}
        }));
        var options=new AiRadarOptions{UserProfile=profile,LocalAppData=local,AppData=roaming,MinModelBytes=1,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]};
        var scan=AiRadar.Scan(options,default);
        var ollamaItems=scan.Items.Where(x=>x.Platform=="Ollama").ToArray();
        check(ollamaItems.Length==2&&ollamaItems.All(x=>!x.Partial&&x.Blocks.Length==2)&&scan.Errors==0,
            "hardlinked Ollama blob does not abort AI scan");
        long expectedTotal=new FileInfo(manifestA).Length+new FileInfo(manifestB).Length+new FileInfo(layer).Length+
            new FileInfo(config).Length+new FileInfo(configB).Length;
        check(scan.TotalBytes==expectedTotal&&ollamaItems.All(x=>x.UniqueBytes<x.SizeBytes),
            "shared Ollama blob is counted once in TotalBytes and excluded from per-item unique bytes");

        // HuggingFace full-model identity: equal largest weights + different second files
        // must not be reported as copies.
        string hfProfile=Directory.CreateDirectory(Path.Combine(sandbox,"hf-profile")).FullName;
        string hub=Directory.CreateDirectory(Path.Combine(hfProfile,".cache","huggingface","hub")).FullName;
        void Hf(string name,byte[] second){
            string dir=Directory.CreateDirectory(Path.Combine(hub,name)).FullName;
            File.WriteAllBytes(Path.Combine(dir,"model.safetensors"),Bytes(9,4096));
            File.WriteAllBytes(Path.Combine(dir,"second.bin"),second);
        }
        Hf("models--org--alpha",Bytes(10,512));
        Hf("models--org--beta",Bytes(11,1024));
        var hfOptions=new AiRadarOptions{UserProfile=hfProfile,LocalAppData=Directory.CreateDirectory(Path.Combine(sandbox,"hf-local")).FullName,AppData=Directory.CreateDirectory(Path.Combine(sandbox,"hf-roaming")).FullName,MinModelBytes=1,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]};
        var hf=AiRadar.Scan(hfOptions,default);
        var alpha=hf.Items.Single(x=>x.Name=="org/alpha");
        var beta=hf.Items.Single(x=>x.Name=="org/beta");
        check(alpha.DuplicateGroup==null&&beta.DuplicateGroup==null&&hf.DuplicateBytes==0,
            "HuggingFace models with different secondary files are not duplicates");

        var all=new[]{new AiRadarItem{Id=Guid.NewGuid(),Kind="model",Name="a",DuplicateGroup="g"},new AiRadarItem{Id=Guid.NewGuid(),Kind="model",Name="b",DuplicateGroup="g"}};
        reject(()=>AiRadar.ValidateKeeperSelection(all,all,false),"all duplicate copies without explicit confirmation rejected");
        AiRadar.ValidateKeeperSelection(new[]{all[0]},all,false);
        AiRadar.ValidateKeeperSelection(all,all,true);
        check(true,"duplicate keeper selection allows one keeper or explicit confirmation");

        var modelLabel=new AiRadarItem{Kind="model",Name="private.gguf"};
        var cacheLabel=new AiRadarItem{Kind="cache",Name="NVIDIA ComputeCache"};
        check(modelLabel.DisplayLabel(true)=="••••"&&cacheLabel.DisplayLabel(true)=="NVIDIA ComputeCache"&&
              cacheLabel.DisplayLabel(false)=="NVIDIA ComputeCache","AI labels preserve static cache names in Privacy Mode");
        var devCache=new DeveloperStorageItem{Category="shader",Name="NVIDIA DXCache"};
        var devVhdx=new DeveloperStorageItem{Category="vhdx",Name="Ubuntu · ext4.vhdx"};
        check(devCache.DisplayLabel(true)=="NVIDIA DXCache"&&devVhdx.DisplayLabel(true)=="••••","Dev Inspector labels preserve cache names and mask VHDX labels");
    }

    static void TestComfyUiRegressions(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string profile=Directory.CreateDirectory(Path.Combine(sandbox,"comfy-profile")).FullName;
        string comfy=Directory.CreateDirectory(Path.Combine(sandbox,"workflow-renamed")).FullName;
        string baseDir=Directory.CreateDirectory(Path.Combine(sandbox,"extra #base")).FullName;
        string Fwd(string path)=>path.Replace('\\','/');
        Directory.CreateDirectory(Path.Combine(comfy,"models","vae"));
        Directory.CreateDirectory(Path.Combine(comfy,"output"));
        Directory.CreateDirectory(Path.Combine(baseDir,"loras"));
        Directory.CreateDirectory(Path.Combine(baseDir,"#hash models","loras"));
        File.WriteAllBytes(Path.Combine(comfy,"models","vae","base.safetensors"),Bytes(12,2048));
        File.WriteAllBytes(Path.Combine(comfy,"output","leak.safetensors"),Bytes(13,2048));
        File.WriteAllBytes(Path.Combine(baseDir,"loras","style.safetensors"),Bytes(14,2048));
        File.WriteAllBytes(Path.Combine(baseDir,"#hash models","loras","hash.safetensors"),Bytes(15,2048));
        string yaml=$"workflow:\n  base_path: \"{Fwd(baseDir)}\"\n  loras: |\n    loras\n    \"#hash models/loras\"\noutputs:\n  base_path: \"{Fwd(comfy)}\"\n  checkpoints: output\n";
        File.WriteAllText(Path.Combine(comfy,"extra_model_paths.yaml"),yaml);
        var options=new AiRadarOptions{
            UserProfile=profile,LocalAppData=Directory.CreateDirectory(Path.Combine(sandbox,"comfy-local")).FullName,
            AppData=Directory.CreateDirectory(Path.Combine(sandbox,"comfy-roaming")).FullName,
            CustomFolders=new[]{comfy},MinModelBytes=1,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
        };
        var scan=AiRadar.Scan(options,default);
        check(scan.Items.Any(x=>x.Platform=="ComfyUI"&&x.Name=="base.safetensors")&&
              scan.Items.Any(x=>x.Platform=="ComfyUI"&&x.Name=="style.safetensors")&&
              scan.Items.Any(x=>x.Platform=="ComfyUI"&&x.Name=="hash.safetensors"),
            "renamed ComfyUI root, block scalar, multiple paths and # in quoted paths are scanned");
        check(!scan.Items.Any(x=>x.Name.Equals("leak.safetensors",StringComparison.OrdinalIgnoreCase)),
            "renamed ComfyUI output root is excluded");

        string leak=Path.Combine(comfy,"output","leak.safetensors");
        var forged=new AiRadarItem{
            Platform="ComfyUI",Kind="model",Format="safetensors",Name="leak.safetensors",Path=leak,
            SizeBytes=2048,UniqueBytes=2048,Expected=FileGuard.Capture(leak),
            ProtectedComfyOutputs=new[]{Path.Combine(comfy,"output")}
        };
        var rules=new Exclusions(Path.Combine(sandbox,"comfy-rules"),profile);
        var vault=new QuarantineStore(Path.Combine(sandbox,"comfy-vault"));
        reject(()=>AiRadar.QuarantineSelected(new[]{forged},rules,vault,default,()=>[]),
            "custom ComfyUI output root rejects quarantine by real prefix");
        check(File.Exists(leak)&&vault.ListEntries().Length==0,"ComfyUI output file remains intact");
    }

    static void TestOldFoldersQuarantine(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string profile=Directory.CreateDirectory(Path.Combine(sandbox,"oldfolders-profile")).FullName;
        string local=Directory.CreateDirectory(Path.Combine(profile,"AppData","Local")).FullName;
        string roaming=Directory.CreateDirectory(Path.Combine(profile,"AppData","Roaming")).FullName;
        string temp=Directory.CreateDirectory(Path.Combine(local,"Temp")).FullName;
        string old=Directory.CreateDirectory(Path.Combine(temp,"OldDir")).FullName;
        string oldFile=Path.Combine(old,"old.tmp");
        File.WriteAllBytes(oldFile,Bytes(16,1024));
        DateTime oldTime=DateTime.UtcNow.AddDays(-30);
        File.SetLastWriteTimeUtc(oldFile,oldTime);
        File.SetCreationTimeUtc(oldFile,oldTime);
        Directory.SetLastWriteTimeUtc(old,oldTime);
        Directory.SetCreationTimeUtc(old,oldTime);

        var engine=new CleanupCore(local,roaming,userProfile:profile);
        var rules=new Exclusions(local,profile);
        var plans=engine.Scan(rules.Matches,default,cachesOnly:false,profileFilter:CleanupProfile.Basic);
        var plan=plans.Single(p=>p.Id=="user-temp-folders");
        check(plan.Items.Any(x=>x.Directory&&x.Path.EndsWith("OldDir",StringComparison.OrdinalIgnoreCase))&&
              plan.Items.Any(x=>!x.Directory&&x.Path.EndsWith("old.tmp",StringComparison.OrdinalIgnoreCase)),
            "Old subfolders Temp plan contains directory and file");
        var vault=new QuarantineStore(Path.Combine(sandbox,"oldfolders-vault"));
        var result=engine.Clean(new[]{plan},default,quarantine:vault);
        check(result.Outcome==CleanupOutcome.Completed&&!Directory.Exists(old),
            "Old subfolders Temp quarantine moves the old directory");
        var entries=vault.ListEntries();
        check(entries.Any(e=>e.IsDirectory&&e.OriginalPath.EndsWith("OldDir",StringComparison.OrdinalIgnoreCase)),
            "Old subfolders Temp records the quarantined directory");
    }

    static void TestPrivacyAndRpc(string sandbox,Action<bool,string> check){
        string raw=JsonSerializer.Serialize(new{
            repoSlug="youuma1/cleanup-studio",
            platform="GGUF / Models",
            disk=new{label="C:",name="C:\\",free=1L,total=2L},
            tweak=new{label="extensions",name="extensions",info="HKCU\\Software\\PrivateUser\\Advanced"},
            category=new{code="video",name="video"},
            cache=new{label="NVIDIA DXCache",name="NVIDIA DXCache",path="C:\\Users\\PrivateUser\\AppData\\Local\\NVIDIA"},
            errorDetails=new[]{new{platform="Ollama",path="C:\\Users\\PrivateUser\\model",reason="access-denied"}},
            drive="C:\\"
        });
        string filtered=PrivacyPolicy.FilterJson(raw);
        using var doc=JsonDocument.Parse(filtered);
        var root=doc.RootElement;
        check(root.GetProperty("repoSlug").GetString()=="youuma1/cleanup-studio"&&
              root.GetProperty("platform").GetString()=="GGUF / Models"&&
              root.GetProperty("drive").GetString()=="C:\\"&&
              root.GetProperty("disk").GetProperty("label").GetString()=="C:"&&
              root.GetProperty("tweak").GetProperty("label").GetString()=="extensions"&&
              root.GetProperty("category").GetProperty("code").GetString()=="video"&&
              root.GetProperty("cache").GetProperty("label").GetString()=="NVIDIA DXCache"&&
              root.GetProperty("errorDetails")[0].GetProperty("reason").GetString()=="access-denied",
            "Privacy Mode preserves public labels, category codes, drive names and error codes");
        check(!filtered.Contains("PrivateUser",StringComparison.Ordinal)&&
              !filtered.Contains("HKCU",StringComparison.Ordinal)&&
              root.GetProperty("tweak").GetProperty("name").GetString()!=("extensions")&&
              root.GetProperty("cache").GetProperty("path").GetString()!=("C:\\Users\\PrivateUser\\AppData\\Local\\NVIDIA")&&
              root.GetProperty("errorDetails")[0].GetProperty("path").GetString()!=("C:\\Users\\PrivateUser\\model"),
            "Privacy Mode masks paths and user names");

        check(!Shell.NeedsOperationSlot("disk.forecast")&&!Shell.NeedsOperationSlot("disk.changes")&&
              !Shell.NeedsOperationSlot("preferences")&&!Shell.NeedsOperationSlot("disk.getCategories")&&
              Shell.NeedsOperationSlot("cleanup.scan")&&Shell.NeedsOperationSlot("ai.scan")&&Shell.NeedsOperationSlot("disk.analyze"),
            "RPC policy allows read-only cards and preferences beside heavy operations");
        var token=Guid.NewGuid();var scanId=Guid.NewGuid();
        string aiPrepareJson=$"\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ai.prepare\",\"params\":{{\"scanId\":\"{scanId}\",\"ids\":[\"{token}\"],\"confirmAllCopies\":true}}";
        check(Rpc.Parse(Rpc.Page,"{"+aiPrepareJson+"}").Method=="ai.prepare","ai.prepare accepts explicit all-copies confirmation");
    }

    static void TestStorageChangesWindows(string sandbox,Action<bool,string> check){
        DateTime now=DateTime.UtcNow;
        DiskAnalyzer.DiskSnapshot Snap(DateTime when)=>new(){Version=1,RootPath=Path.Combine(sandbox,"changes-window"),CapturedAtUtc=when.ToString("o"),TotalBytes=1,Folders=[]};
        var oneDay=new[]{Snap(now.AddHours(-25)),Snap(now)};
        var (_,modes1)=StorageChanges.SelectBaseline(oneDay,"7d");
        check(!modes1.Contains("7d")&&!modes1.Contains("30d"),"one-day history does not offer 7d or 30d windows");
        var eightDays=new[]{Snap(now.AddDays(-8)),Snap(now)};
        var (_,modes8)=StorageChanges.SelectBaseline(eightDays,"30d");
        check(!modes8.Contains("30d")&&modes8.Contains("7d"),"eight-day history does not masquerade as 30 days");
        var rich=new[]{Snap(now.AddDays(-32)),Snap(now.AddDays(-7)),Snap(now.AddDays(-1)),Snap(now)};
        var (b7,_)=StorageChanges.SelectBaseline(rich,"7d");
        var (b30,_)=StorageChanges.SelectBaseline(rich,"30d");
        check(b7!=null&&Math.Abs((now.AddDays(-7)-DateTime.Parse(b7.CapturedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind)).TotalHours)<1&&
              b30!=null&&Math.Abs((now.AddDays(-32)-DateTime.Parse(b30.CapturedAtUtc,null,System.Globalization.DateTimeStyles.RoundtripKind)).TotalHours)<1,
            "7d and 30d select baselines close to their real windows");
    }

    static void TestSizeAndBinPlan(string sandbox,Action<bool,string> check){
        L.Use("en");
        string english=Engine.Size(1536);
        check(english=="1.54 KB"&&!english.Any(c=>c>='А'&&c<='я'),"Engine.Size uses Latin units for en");
        L.Use("ru");
        check(Engine.Size(1536)=="1,54 КБ"&&Engine.Size(0)=="0 Б"&&Engine.Size(1250000000)=="1,25 ГБ","Engine.Size uses Cyrillic units for ru");
        L.Use("en");
        var planA=new BinPlan{Count=2,Bytes=100};planA.Roots.Add("C:\\");
        var planB=new BinPlan{Count=2,Bytes=100};planB.Roots.Add("C:\\");
        check(planA.SameContent(planB),"identical recycle-bin snapshots match");
        planB.Bytes++;
        check(!planA.SameContent(planB),"changed recycle-bin snapshot is rejected");
    }

    static void TestWinGetCancellation(Action<bool,string> check){
        string shell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        var info=new ProcessStartInfo(shell,"-NoProfile -Command \"Start-Sleep -Seconds 20\"");
        using var cts=new CancellationTokenSource(400);
        var watch=Stopwatch.StartNew();
        bool cancelled=false;
        try{WinGet.Capture(info,TimeSpan.FromSeconds(30),cts.Token);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&watch.Elapsed<TimeSpan.FromSeconds(10),"WinGet.Capture honours cancellation promptly");
    }
}
