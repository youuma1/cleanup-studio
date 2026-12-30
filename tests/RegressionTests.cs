using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class RegressionTests {
    static byte[] Bytes(int seed,int length)=>Enumerable.Range(0,length).Select(i=>(byte)((i*37+seed)%251)).ToArray();
    static string Hex(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    static string HexText(string text)=>Hex(Encoding.UTF8.GetBytes(text));

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        TestProtectedPaths(sandbox,check,reject);
        TestQuarantineCrashSafety(sandbox,check,reject);
        TestAiRadarRegressions(sandbox,check,reject);
        TestComfyUiRegressions(sandbox,check,reject);
        TestOldFoldersQuarantine(sandbox,check,reject);
        TestQuarantineIntegrityFixes(sandbox,check,reject);
        TestPrivacyAndRpc(sandbox,check);
        TestStorageChangesWindows(sandbox,check);
        TestSizeAndBinPlan(sandbox,check);
        TestWinGetCancellation(check);
        TestProcessStartupAndUpdaterFixes(sandbox,check,reject);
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
        check(store.ListEntries().Length==0&&File.Exists(Path.Combine(entry.OriginalPath,"one.bin"))&&!Directory.Exists(partial),
            "unfinished QuarantineDirectory journal is not recovered");

        Directory.CreateDirectory(partial);
        File.WriteAllBytes(Path.Combine(partial,"one.bin"),Bytes(3,1024));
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
        bool linked=HardLinkTestHelper.TryCreate(alias,layer);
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
            "Old subfolders Temp quarantine removes empty old directory after moving old file");
        var entries=vault.ListEntries();
        check(entries.Length==1&&!entries[0].IsDirectory&&entries[0].OriginalPath.EndsWith("old.tmp",StringComparison.OrdinalIgnoreCase),
            "Old subfolders Temp records the quarantined file entry");
        vault.RestoreEntry(entries[0].Id,default);
        check(File.Exists(oldFile),"Restoring old.tmp recreates OldDir\\old.tmp");

        // Old folder containing fresh, hidden, and excluded files must keep them untouched and remain on disk.
        string mixedOld=Directory.CreateDirectory(Path.Combine(temp,"MixedOldDir")).FullName;
        string mixedOldRegular=Path.Combine(mixedOld,"eligible.tmp");
        string mixedFresh=Path.Combine(mixedOld,"fresh.tmp");
        string mixedHidden=Path.Combine(mixedOld,"hidden.tmp");
        string mixedExcluded=Path.Combine(mixedOld,"excluded.tmp");
        File.WriteAllBytes(mixedOldRegular,Bytes(1,256));
        File.WriteAllBytes(mixedFresh,Bytes(2,256));
        File.WriteAllBytes(mixedHidden,Bytes(3,256));
        File.WriteAllBytes(mixedExcluded,Bytes(4,256));
        File.SetLastWriteTimeUtc(mixedOldRegular,oldTime);
        File.SetCreationTimeUtc(mixedOldRegular,oldTime);
        File.SetLastWriteTimeUtc(mixedHidden,oldTime);
        File.SetCreationTimeUtc(mixedHidden,oldTime);
        File.SetAttributes(mixedHidden,FileAttributes.Hidden);
        File.SetLastWriteTimeUtc(mixedExcluded,oldTime);
        File.SetCreationTimeUtc(mixedExcluded,oldTime);
        Directory.SetLastWriteTimeUtc(mixedOld,oldTime);
        Directory.SetCreationTimeUtc(mixedOld,oldTime);

        var mixedRules=new Exclusions(local,profile);
        mixedRules.Save([mixedExcluded]);
        var mixedPlans=engine.Scan(mixedRules.Matches,default,cachesOnly:false,profileFilter:CleanupProfile.Basic);
        var mixedPlan=mixedPlans.Single(p=>p.Id=="user-temp-folders");
        check(mixedPlan.Items.Any(x=>!x.Directory&&x.Path.Equals(mixedOldRegular,StringComparison.OrdinalIgnoreCase))&&
              !mixedPlan.Items.Any(x=>x.Path.Equals(mixedFresh,StringComparison.OrdinalIgnoreCase))&&
              !mixedPlan.Items.Any(x=>x.Path.Equals(mixedHidden,StringComparison.OrdinalIgnoreCase))&&
              !mixedPlan.Items.Any(x=>x.Path.Equals(mixedExcluded,StringComparison.OrdinalIgnoreCase)),
            "OldFolders plan excludes fresh, hidden, and excluded files inside old directory");
        var mixedVault=new QuarantineStore(Path.Combine(sandbox,"oldfolders-mixed-vault"));
        engine.Clean(new[]{mixedPlan},default,liveRules:mixedRules,quarantine:mixedVault);
        check(!File.Exists(mixedOldRegular)&&File.Exists(mixedFresh)&&File.Exists(mixedHidden)&&File.Exists(mixedExcluded)&&Directory.Exists(mixedOld),
            "OldFolders quarantine moves only eligible old file and preserves fresh/hidden/excluded files and folder");
    }

    static void TestQuarantineIntegrityFixes(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"q-integrity")).FullName;

        // C1a: Mid-directory-move crash (clean rollback)
        {
            var vault=new QuarantineStore(Path.Combine(work,"c1-move-clean"));
            FileGuard.CreateSettingsDirectory(vault.RootDirectory);
            FileGuard.CreateSettingsDirectory(vault.ItemsDirectory);
            string origDir=Directory.CreateDirectory(Path.Combine(work,"c1-move-orig")).FullName;
            string keptFile=Path.Combine(origDir,"kept.bin");
            File.WriteAllBytes(keptFile,Bytes(10,128));
            string id=Guid.NewGuid().ToString("N");
            string payloadDir=Directory.CreateDirectory(Path.Combine(vault.ItemsDirectory,id)).FullName;
            byte[] movedBytes=Bytes(11,256);
            File.WriteAllBytes(Path.Combine(payloadDir,"moved.bin"),movedBytes);
            var pendingEntry=new QuarantineEntry{
                Id=id,Kind=QuarantineKind.Leftover,OriginalPath=origDir,
                QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=384,FileCount=2,IsDirectory=true,Sha256=new string('0',64)
            };
            File.WriteAllText(vault.ManifestPath,JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[]}));
            File.WriteAllText(Path.Combine(vault.RootDirectory,"pending.log"),"Prepared "+JsonSerializer.Serialize(pendingEntry)+"\n");
            var entries=vault.ListEntries();
            check(entries.Length==0&&!Directory.Exists(payloadDir)&&!vault.HasUnresolvedJournal&&
                  File.ReadAllBytes(Path.Combine(origDir,"moved.bin")).SequenceEqual(movedBytes)&&File.Exists(keptFile),
                "C1: incomplete directory move rolls back cleanly and clears pending.log");
        }

        // C1b: Mid-directory-move crash with conflict keeps pending.log until conflict resolved
        {
            var vault=new QuarantineStore(Path.Combine(work,"c1-move-conflict"));
            FileGuard.CreateSettingsDirectory(vault.RootDirectory);
            FileGuard.CreateSettingsDirectory(vault.ItemsDirectory);
            string origDir=Directory.CreateDirectory(Path.Combine(work,"c1-move-conflict-orig")).FullName;
            File.WriteAllBytes(Path.Combine(origDir,"moved.bin"),Bytes(99,64)); // conflicting different file
            string id=Guid.NewGuid().ToString("N");
            string payloadDir=Directory.CreateDirectory(Path.Combine(vault.ItemsDirectory,id)).FullName;
            byte[] movedBytes=Bytes(12,256);
            File.WriteAllBytes(Path.Combine(payloadDir,"moved.bin"),movedBytes);
            var pendingEntry=new QuarantineEntry{
                Id=id,Kind=QuarantineKind.Leftover,OriginalPath=origDir,
                QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=256,FileCount=1,IsDirectory=true,Sha256=new string('0',64)
            };
            File.WriteAllText(vault.ManifestPath,JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[]}));
            File.WriteAllText(Path.Combine(vault.RootDirectory,"pending.log"),"Prepared "+JsonSerializer.Serialize(pendingEntry)+"\n");
            var entries=vault.ListEntries();
            check(entries.Length==0&&vault.HasUnresolvedJournal&&File.Exists(Path.Combine(payloadDir,"moved.bin")),
                "C1: incomplete directory move with conflict preserves pending.log and payload");
            File.Delete(Path.Combine(origDir,"moved.bin"));
            entries=vault.ListEntries();
            check(entries.Length==0&&!vault.HasUnresolvedJournal&&!Directory.Exists(payloadDir)&&
                  File.ReadAllBytes(Path.Combine(origDir,"moved.bin")).SequenceEqual(movedBytes),
                "C1: incomplete directory move recovers and clears pending.log after conflict removal");
        }

        // C1c: Mid-directory-restore crash (clean rollback)
        {
            var vault=new QuarantineStore(Path.Combine(work,"c1-restore-clean"));
            string origDir=Directory.CreateDirectory(Path.Combine(work,"c1-restore-orig")).FullName;
            File.WriteAllBytes(Path.Combine(origDir,"a.bin"),Bytes(20,100));
            File.WriteAllBytes(Path.Combine(origDir,"b.bin"),Bytes(21,150));
            var rec=vault.QuarantineDirectory(FileGuard.Capture(origDir,true),null,default);
            string payloadDir=Path.Combine(vault.ItemsDirectory,rec.Id);
            Directory.CreateDirectory(origDir);
            File.Move(Path.Combine(payloadDir,"a.bin"),Path.Combine(origDir,"a.bin"));
            File.WriteAllText(Path.Combine(vault.RootDirectory,"restore.log"),"Prepared "+JsonSerializer.Serialize(rec)+"\n");
            var entries=vault.ListEntries();
            check(entries.Length==1&&!vault.HasUnresolvedJournal&&!Directory.Exists(origDir)&&
                  vault.InspectSelection([[entries[0]]],default).Single()=="verified",
                "C1: incomplete directory restore rolls back cleanly and keeps entry verified");
            vault.RestoreEntry(rec.Id,default);
            check(File.ReadAllBytes(Path.Combine(origDir,"a.bin")).SequenceEqual(Bytes(20,100))&&
                  File.ReadAllBytes(Path.Combine(origDir,"b.bin")).SequenceEqual(Bytes(21,150)),
                "C1: recovered directory restores cleanly afterwards");
        }

        {
            var vault=new QuarantineStore(Path.Combine(work,"restore-foreign"));
            string target=Directory.CreateDirectory(Path.Combine(work,"restore-foreign-target")).FullName;
            string userFile=Path.Combine(target,".draft.partial");
            File.WriteAllText(userFile,"original");
            var rec=vault.QuarantineDirectory(FileGuard.Capture(target,true),null,default);
            string payload=Path.Combine(vault.ItemsDirectory,rec.Id);
            Directory.CreateDirectory(target);
            File.Move(Path.Combine(payload,".draft.partial"),userFile);
            string foreign=Path.Combine(target,"other.partial");
            File.WriteAllText(foreign,"unrelated");
            File.WriteAllText(Path.Combine(vault.RootDirectory,"restore.log"),"Prepared "+JsonSerializer.Serialize(rec)+"\n");
            vault.ListEntries();
            check(vault.HasUnresolvedJournal&&File.ReadAllText(userFile)=="original"&&File.ReadAllText(foreign)=="unrelated",
                "Restore rollback leaves foreign files and .partial names untouched");
            reject(()=>vault.PurgeEntry(rec.Id,default),"Unresolved restore blocks purge");
            reject(()=>{using var batch=vault.BeginBatch();},"Unresolved restore blocks a new batch");
            File.Delete(foreign);
            vault.ListEntries();
            check(!vault.HasUnresolvedJournal&&File.ReadAllText(Path.Combine(payload,".draft.partial"))=="original",
                "Verified .partial file survives restore rollback");
        }

        // C1d: Mid-directory-restore crash with lock keeps restore.log until released
        {
            var vault=new QuarantineStore(Path.Combine(work,"c1-restore-lock"));
            string origDir=Directory.CreateDirectory(Path.Combine(work,"c1-restore-lock-orig")).FullName;
            File.WriteAllBytes(Path.Combine(origDir,"a.bin"),Bytes(22,100));
            File.WriteAllBytes(Path.Combine(origDir,"b.bin"),Bytes(23,150));
            var rec=vault.QuarantineDirectory(FileGuard.Capture(origDir,true),null,default);
            string payloadDir=Path.Combine(vault.ItemsDirectory,rec.Id);
            Directory.CreateDirectory(origDir);
            string movedA=Path.Combine(origDir,"a.bin");
            File.Move(Path.Combine(payloadDir,"a.bin"),movedA);
            File.WriteAllText(Path.Combine(vault.RootDirectory,"restore.log"),"Prepared "+JsonSerializer.Serialize(rec)+"\n");
            using(var held=File.Open(movedA,FileMode.Open,FileAccess.Read,FileShare.None)){
                var entries=vault.ListEntries();
                check(entries.Length==1&&vault.HasUnresolvedJournal,
                    "C1: incomplete directory restore with lock keeps restore.log");
            }
            var after=vault.ListEntries();
            check(after.Length==1&&!vault.HasUnresolvedJournal&&!Directory.Exists(origDir)&&
                  vault.InspectSelection([[after[0]]],default).Single()=="verified",
                "C1: incomplete directory restore finishes rollback once lock releases");
        }

        // H2: Truncated/corrupt stub rejected; cleaned when original intact; preserved when original missing
        {
            var vault=new QuarantineStore(Path.Combine(work,"h2-stubs"));
            FileGuard.CreateSettingsDirectory(vault.RootDirectory);
            FileGuard.CreateSettingsDirectory(vault.ItemsDirectory);
            string orig=Path.Combine(work,"h2-orig.bin");
            byte[] data=Bytes(30,512);
            File.WriteAllBytes(orig,data);
            string id=Guid.NewGuid().ToString("N");
            string payload=Path.Combine(vault.ItemsDirectory,id);
            string staging=payload+".partial";
            File.WriteAllBytes(payload,Bytes(31,512)); // wrong content stub (simulates preallocated crash)
            File.WriteAllBytes(staging,Bytes(32,64));
            var entry=new QuarantineEntry{
                Id=id,Kind=QuarantineKind.DiskAnalyzer,OriginalPath=orig,
                QuarantinedAtUtc=DateTime.UtcNow.ToString("o"),SizeBytes=data.Length,FileCount=1,IsDirectory=false,Sha256=Hex(data)
            };
            File.WriteAllText(vault.ManifestPath,JsonSerializer.Serialize(new QuarantineManifest{Version=1,Entries=[]}));
            File.WriteAllText(Path.Combine(vault.RootDirectory,"pending.log"),"Prepared "+JsonSerializer.Serialize(entry)+"\n");
            var recovered=vault.ListEntries();
            check(recovered.Length==0&&!File.Exists(payload)&&!File.Exists(staging)&&!vault.HasUnresolvedJournal,
                "H2: corrupt stub and .partial are rejected and cleaned when original is intact");

            // Original missing -> do NOT accept stub and do NOT delete pending.log or stub
            File.Delete(orig);
            File.WriteAllBytes(payload,Bytes(33,512));
            File.WriteAllBytes(staging,Bytes(34,512));
            File.WriteAllText(Path.Combine(vault.RootDirectory,"pending.log"),"Prepared "+JsonSerializer.Serialize(entry)+"\n");
            recovered=vault.ListEntries();
            check(recovered.Length==0&&File.Exists(payload)&&File.Exists(staging)&&vault.HasUnresolvedJournal,
                "H2: corrupt stub is not accepted and pending.log is preserved when original is missing");
        }

        // H3: Zone.Identifier allowed & preserved across cross-volume move and restore; custom ADS returns unexpectedStreams
        {
            var vault=new QuarantineStore(Path.Combine(work,"h3-motw"));
            string motwFile=Path.Combine(work,"downloaded.zip");
            byte[] payload=Bytes(40,4096);
            string zoneText="[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/\r\n";
            File.WriteAllBytes(motwFile,payload);
            File.WriteAllText(motwFile+":Zone.Identifier",zoneText);
            var rules=new Exclusions(Path.Combine(work,"h3-local"),work);
            var scanItem=new SweeperItem{
                Name="downloaded.zip",Path=motwFile,Extension=".zip",Category="archive",
                SizeBytes=payload.Length,LastWriteUtc=File.GetLastWriteTimeUtc(motwFile),
                Expected=FileGuard.Capture(motwFile)
            };
            var swOut=DownloadsSweeper.QuarantineSelected([scanItem],rules,vault,default);
            var entry=vault.ListEntries().Single();
            check(swOut.QuarantinedCount==1&&vault.InspectSelection([[entry]],default).Single()=="verified",
                "H3: DownloadsSweeper quarantines file with Zone.Identifier and verifies it");
            vault.RestoreEntry(entry.Id,default);
            check(File.ReadAllBytes(motwFile).SequenceEqual(payload)&&File.ReadAllText(motwFile+":Zone.Identifier")==zoneText,
                "H3: Zone.Identifier survives same-volume quarantine and restore");

            // Cross-volume path
            var xEntry=vault.QuarantineFile(motwFile,QuarantineKind.Downloads,default,forceCrossVolume:true);
            string xPayload=Path.Combine(vault.ItemsDirectory,xEntry.Id);
            check(File.ReadAllText(xPayload+":Zone.Identifier")==zoneText&&
                  vault.InspectSelection([[xEntry]],default).Single()=="verified",
                "H3: Zone.Identifier preserved on cross-volume quarantine");
            vault.RestoreEntry(xEntry.Id,default);
            check(File.ReadAllText(motwFile+":Zone.Identifier")==zoneText,
                "H3: Zone.Identifier preserved after restore");

            foreach(int length in new[]{1,4097,NamedStreams.MaxZoneIdentifierBytes}){
                byte[] zone=Bytes(77,length);
                File.WriteAllBytes(motwFile+":Zone.Identifier",zone);
                var edge=vault.QuarantineFile(motwFile,QuarantineKind.Downloads,default,forceCrossVolume:true);
                vault.RestoreEntry(edge.Id,default);
                check(File.ReadAllBytes(motwFile+":Zone.Identifier").SequenceEqual(zone),"Zone.Identifier roundtrip "+length);
            }

            // Non-MotW ADS returns unexpectedStreams (not changedSinceScan)
            string adsFile=Path.Combine(work,"custom-ads.bin");
            File.WriteAllBytes(adsFile,Bytes(41,128));
            var capturedAds=FileGuard.Capture(adsFile);
            File.WriteAllText(adsFile+":custom","secret");
            string adsErr=null;
            try{vault.QuarantineFile(capturedAds,null,QuarantineKind.DiskAnalyzer,default);}
            catch(IOException e){adsErr=e.Message;}
            check(adsErr=="unexpectedStreams",
                "H3: custom ADS throws unexpectedStreams instead of changedSinceScan");
            using(var vr=FileGuard.OpenRegularRead(adsFile))
                check(NamedStreams.Inspect(vr.Stream.SafeFileHandle)==StreamState.Named,
                    "H3: NamedStreams.Inspect classifies custom ADS as Named");

            // Oversized Zone.Identifier (> 64 KiB) rejected on cross-volume move
            string bigMotw=Path.Combine(work,"big-motw.bin");
            File.WriteAllBytes(bigMotw,Bytes(42,128));
            File.WriteAllBytes(bigMotw+":Zone.Identifier",new byte[NamedStreams.MaxZoneIdentifierBytes+1]);
            string bigErr=null;
            try{vault.QuarantineFile(bigMotw,QuarantineKind.Downloads,default,forceCrossVolume:true);}
            catch(IOException e){bigErr=e.Message;}
            check(bigErr=="unexpectedStreams"&&File.Exists(bigMotw),
                "H3: oversized Zone.Identifier is rejected cleanly");
        }

        // H4: Empty ReadOnly directory removed safely; directory tree with ReadOnly subdir & file roundtrips
        {
            string roDir=Directory.CreateDirectory(Path.Combine(work,"h4-empty-ro")).FullName;
            File.SetAttributes(roDir,FileAttributes.Directory|FileAttributes.ReadOnly);
            FileGuard.RemoveEmptyDirectorySafe(roDir);
            check(!Directory.Exists(roDir),"H4: RemoveEmptyDirectorySafe removes empty ReadOnly directory");

            var vault=new QuarantineStore(Path.Combine(work,"h4-vault"));
            string tree=Directory.CreateDirectory(Path.Combine(work,"h4-tree")).FullName;
            string sub=Directory.CreateDirectory(Path.Combine(tree,"ro-sub")).FullName;
            string roFile=Path.Combine(sub,"ro.txt");
            File.WriteAllText(roFile,"readonly");
            File.SetAttributes(roFile,FileAttributes.ReadOnly);
            File.SetAttributes(sub,FileAttributes.Directory|FileAttributes.ReadOnly);
            var rec=vault.QuarantineDirectory(FileGuard.Capture(tree,true),null,default);
            check(!Directory.Exists(tree),"H4: QuarantineDirectory moves ReadOnly subdir and file");
            vault.RestoreEntry(rec.Id,default);
            check(File.Exists(roFile)&&File.ReadAllText(roFile)=="readonly",
                "H4: RestoreEntry restores ReadOnly subdir and file");
            File.SetAttributes(roFile,FileAttributes.Normal);
            File.SetAttributes(sub,FileAttributes.Directory);
        }

        // M4: FILE_BASIC_INFO (timestamps & attributes) preserved in CopyAndDeleteCrossVolume
        {
            var vault=new QuarantineStore(Path.Combine(work,"m4-basic"));
            string src=Path.Combine(work,"m4-file.bin");
            File.WriteAllBytes(src,Bytes(50,1024));
            var created=new DateTime(2021,5,10,12,34,56,DateTimeKind.Utc);
            var written=new DateTime(2022,8,15,8,20,30,DateTimeKind.Utc);
            File.SetCreationTimeUtc(src,created);
            File.SetLastWriteTimeUtc(src,written);
            File.SetAttributes(src,FileAttributes.Hidden|FileAttributes.Archive);
            var entry=vault.QuarantineFile(src,QuarantineKind.DiskAnalyzer,default,forceCrossVolume:true);
            string payload=Path.Combine(vault.ItemsDirectory,entry.Id);
            check(File.GetCreationTimeUtc(payload)==created&&
                  File.GetLastWriteTimeUtc(payload)==written&&
                  (File.GetAttributes(payload)&FileAttributes.Hidden)!=0,
                "M4: cross-volume quarantine preserves CreationTime, LastWriteTime, and Hidden attribute");
            vault.RestoreEntry(entry.Id,default);
            check(File.GetCreationTimeUtc(src)==created&&
                  File.GetLastWriteTimeUtc(src)==written&&
                  (File.GetAttributes(src)&FileAttributes.Hidden)!=0,
                "M4: restore preserves CreationTime, LastWriteTime, and Hidden attribute");
            File.SetAttributes(src,FileAttributes.Normal);
        }

        // H1a: PurgeAll persists manifest in finally on OperationCanceledException
        {
            var vault=new QuarantineStore(Path.Combine(work,"h1-purgeall-cancel"));
            QuarantineEntry Add(string name){
                string p=Path.Combine(work,name);
                File.WriteAllBytes(p,Bytes(name.Length,64));
                return vault.QuarantineFile(p,QuarantineKind.DiskAnalyzer,default);
            }
            var a=Add("h1-a.bin");
            var b=Add("h1-b.bin");
            var c=Add("h1-c.bin");
            using var cts=new CancellationTokenSource();
            bool cancelled=false;
            try{
                vault.PurgeAll(cts.Token,id=>{if(id==b.Id){cts.Cancel();cts.Token.ThrowIfCancellationRequested();}});
            }catch(OperationCanceledException){cancelled=true;}
            var left=vault.ListEntries().Select(e=>e.Id).ToHashSet();
            check(cancelled&&!left.Contains(a.Id)&&left.Contains(b.Id)&&left.Contains(c.Id)&&
                  !File.Exists(Path.Combine(vault.ItemsDirectory,a.Id))&&
                  File.Exists(Path.Combine(vault.ItemsDirectory,b.Id))&&
                  File.Exists(Path.Combine(vault.ItemsDirectory,c.Id)),
                "H1: PurgeAll persists manifest on cancellation without losing remaining entries");
        }

        // H1b: Partially deleted directory purge can be safely resumed while Restore still rejects
        {
            var vault=new QuarantineStore(Path.Combine(work,"h1-dir-resume"));
            string d=Directory.CreateDirectory(Path.Combine(work,"h1-dir")).FullName;
            Directory.CreateDirectory(Path.Combine(d,"empty","nested"));
            File.WriteAllBytes(Path.Combine(d,"f1.bin"),Bytes(60,128));
            File.WriteAllBytes(Path.Combine(d,"f2.bin"),Bytes(61,128));
            var rec=vault.QuarantineDirectory(FileGuard.Capture(d,true),null,default);
            using var cts=new CancellationTokenSource();
            bool cancelled=false;
            try{
                vault.PurgeEntry(rec.Id,cts.Token,[rec],onFilePurged:_=>cts.Cancel());
            }catch(OperationCanceledException){cancelled=true;}
            string payloadDir=Path.Combine(vault.ItemsDirectory,rec.Id);
            check(cancelled&&Directory.Exists(payloadDir)&&Directory.GetFiles(payloadDir).Length==1&&
                  File.Exists(Path.Combine(vault.RootDirectory,"purge.log")),
                "H1: mid-directory purge records purge.log after first file deletion");
            reject(()=>vault.RestoreEntry(rec.Id,default),"H1: Restore still rejects partially purged directory");
            check(!vault.HasUnresolvedJournal&&vault.InspectSelection([[rec]],default).Single()=="unverified",
                "H1: InspectSelection marks partially purged directory as unverified");
            string survivor=Directory.GetFiles(payloadDir).Single();
            byte[] remainingBytes=File.ReadAllBytes(survivor);
            string unexpected=Directory.CreateDirectory(Path.Combine(payloadDir,"extra")).FullName;
            reject(()=>vault.PurgeEntry(rec.Id,default),"Resume rejects a new empty directory");
            check(Directory.Exists(unexpected)&&File.Exists(survivor),"Foreign directory and remaining files preserved");
            Directory.Delete(unexpected);
            string journal=Path.Combine(vault.RootDirectory,"purge.log");
            string originalJournal=File.ReadAllText(journal);
            byte[] replacement=Bytes(77,remainingBytes.Length);
            File.WriteAllBytes(survivor,replacement);
            File.WriteAllText(journal,originalJournal.Replace(Hex(remainingBytes),Hex(replacement),StringComparison.OrdinalIgnoreCase));
            reject(()=>vault.PurgeEntry(rec.Id,default),"Edited purge digest cannot override manifest");
            check(File.Exists(survivor),"Resume rejects mismatched journal before first delete");
            File.WriteAllText(journal,originalJournal);
            File.WriteAllBytes(survivor,remainingBytes);
            string extra=Path.Combine(payloadDir,"tamper.bin");
            File.WriteAllBytes(extra,Bytes(62,32));
            reject(()=>vault.PurgeEntry(rec.Id,default),"H1: resume purge rejects unexpected extra file");
            check(File.Exists(survivor),"Resume preflight preserves valid sibling on late conflict");
            File.Delete(extra);
            // Old journals list only file hashes. All original directories must still be provable.
            using(var doc=JsonDocument.Parse(originalJournal)){
                var hashes=doc.RootElement[0].GetProperty("Files").Clone();
                File.WriteAllText(journal,JsonSerializer.Serialize(new[]{new{Id=rec.Id,Files=hashes}}));
            }
            string nested=Path.Combine(payloadDir,"empty","nested");
            Directory.Delete(nested);
            reject(()=>vault.PurgeEntry(rec.Id,default),"Old journal cannot prove missing directory");
            check(File.Exists(survivor),"Unverifiable legacy resume retains remaining files");
            File.WriteAllText(journal,originalJournal);
            vault.PurgeEntry(rec.Id,default);
            check(!Directory.Exists(payloadDir)&&vault.ListEntries().Length==0&&
                  !File.Exists(Path.Combine(vault.RootDirectory,"purge.log")),
                "H1: resume purge deletes remaining file, cleans empty dir, updates manifest, and removes purge.log");
        }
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
        var info=WinGet.StartInfo(shell,["-NoProfile","-NonInteractive","-Command","Start-Sleep -Seconds 20"]);
        using var cts=new CancellationTokenSource(400);
        var watch=Stopwatch.StartNew();
        bool cancelled=false;
        try{WinGet.Capture(info,TimeSpan.FromSeconds(30),cts.Token);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&watch.Elapsed<TimeSpan.FromSeconds(10),"WinGet.Capture honours cancellation promptly");
    }

    static void TestProcessStartupAndUpdaterFixes(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string work=Directory.CreateDirectory(Path.Combine(sandbox,"proc-startup-updater")).FullName;

        string cliFolder=Directory.CreateDirectory(Path.Combine(work,"Тест & data")).FullName;
        File.WriteAllText(Path.Combine(cliFolder,"fixture.txt"),"test");
        var search=WinGet.StartInfo(Path.Combine(Environment.SystemDirectory,"where.exe"),["/Q","/R",cliFolder,"fixture.txt"]);
        var cliResult=WinGet.Capture(search,TimeSpan.FromSeconds(10),default);
        check(!search.UseShellExecute&&search.Arguments.Length==0&&!cliResult.TimedOut&&cliResult.ExitCode==0,
            "CLI preserves Unicode, spaces and ampersand in a single directory argument");

        // H5: mutating WinGet.Capture does not kill child process on timeout
        {
            string sentinel=Path.Combine(work,"mutating-finished.txt");
            string shell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
            var info=new ProcessStartInfo(shell,$"-NoProfile -Command \"Start-Sleep -Milliseconds 1200; Set-Content -LiteralPath '{sentinel}' -Value 'done'\"");
            var watch=Stopwatch.StartNew();
            var output=WinGet.Capture(info,TimeSpan.FromMilliseconds(350),CancellationToken.None,mutating:true);
            check(output.TimedOut&&watch.Elapsed<TimeSpan.FromSeconds(5),"H5: mutating WinGet.Capture returns TimedOut promptly");
            bool finished=SpinWait.SpinUntil(()=>File.Exists(sentinel),8000);
            check(finished,"H5: mutating child process survives timeout without KILL_ON_JOB_CLOSE");
        }

        // M5: ResolveConsoleEncoding, English DISM analysis, and /English flag
        {
            var enc=SystemStorageAnalyzer.ResolveConsoleEncoding();
            check(enc!=null&&enc.CodePage>0,"M5: ResolveConsoleEncoding returns valid OEM/fallback encoding");
            string enDism="""
                Deployment Image Servicing and Management tool
                Version: 10.0.26100.1

                Component Store (WinSxS) information:

                Windows Explorer Reported Size of Component Store : 8.42 GB

                Actual Size of Component Store : 6.25 GB

                Shared with Windows : 4.50 GB
                Backups and Disabled Features : 1.50 GB
                Cache and Temporary Data : 256.00 MB

                Date of Last Cleanup : 2026-12-01 09:00:00

                Number of Reclaimable Packages : 2
                Component Store Cleanup Recommended : Yes
                """;
            var parsed=SystemStorageAnalyzer.ParseDismAnalysis(enDism);
            check(parsed.Available&&parsed.ActualSizeBytes==(long)(6.25*1024*1024*1024)&&
                  parsed.BackupsBytes==(long)(1.50*1024*1024*1024)&&
                  parsed.CacheBytes==256L*1024*1024&&
                  parsed.ReclaimableBytes==(long)(1.50*1024*1024*1024)+256L*1024*1024&&
                  parsed.CleanupRecommended,
                "M5: ParseDismAnalysis parses full English DISM report");
            string queryArgs=null,cleanArgs=null;
            SystemStorageAnalyzer.QueryWinSxS(default,(_,args,_,_,_)=>{
                queryArgs=args;
                return new SystemStorageAnalyzer.CommandRunResult{ExitCode=0,StdOut=enDism};
            });
            SystemStorageAnalyzer.RunWinSxSCleanup(default,null,(_,args,_,_,_)=>{
                cleanArgs=args;
                return new SystemStorageAnalyzer.CommandRunResult{ExitCode=0,StdOut="100%"};
            });
            check(queryArgs!=null&&queryArgs.Contains("/English",StringComparison.OrdinalIgnoreCase)&&
                  cleanArgs!=null&&cleanArgs.Contains("/English",StringComparison.OrdinalIgnoreCase),
                "M5: QueryWinSxS and RunWinSxSCleanup pass /English to dism.exe");
        }

        // M6: WinGet reboot exit codes map to RebootRequired and stop queue
        {
            var p1=new Package{Id="App.One",Name="One",Source="winget",Installed="1",Available="2"};
            var p2=new Package{Id="App.Two",Name="Two",Source="winget",Installed="1",Available="2"};
            foreach(int code in new[]{
                WinGet.RebootRequiredToFinish,
                WinGet.RebootRequiredForInstall,
                WinGet.RebootInitiated,
                WinGet.ErrorSuccessRebootRequired}){
                var queue=WinGet.RunQueue([p1,p2],default,null,(_,_)=>new WinGetOutput{ExitCode=code});
                check(queue.Count==1&&queue[0].State==PackageUpdateState.RebootRequired&&queue[0].StopQueue&&queue[0].ErrorCode==code,
                    $"M6: WinGet.RunQueue handles reboot code 0x{code:X8} and stops queue");
            }
        }

        // M8 + L1: IsCriticalSystemEntry checks path instead of name substring; LoadFolderSource preserves fullPath
        {
            string appData=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string winDir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string sys32=Path.Combine(winDir,"System32");
            foreach(var (command,expected) in new[]{
                (@"cmd /c C:\Tools\Demo.exe","cmd"),
                (@"rundll32 foo.dll,Entry","rundll32"),
                (@"C:\Program Files\Vendor Demo\demo.exe --x",@"C:\Program Files\Vendor Demo\demo.exe"),
                (@"%SystemRoot%\System32\cmd.exe /c demo.exe",Path.Combine(sys32,"cmd.exe"))})
                check(StartupManager.ExtractExecutablePath(command)==expected,"Startup executable "+command);
            check(!StartupManager.IsCriticalSystemEntry("SecurityHealth","",Path.Combine(winDir,"System32-copy","SecurityHealthSystray.exe"),out _),
                "System directory lookalike is not critical");
            check(!StartupManager.IsCriticalSystemEntry("DefenderUpdater","",Path.Combine(appData,"DefenderUpdater.exe"),out _),
                "M8: %AppData%\\DefenderUpdater.exe is NOT critical");
            check(!StartupManager.IsCriticalSystemEntry("RealtekHelper","",Path.Combine(Path.GetTempPath(),"RealtekHelper.exe"),out _),
                "M8: %Temp%\\RealtekHelper.exe is NOT critical");
            check(!StartupManager.IsCriticalSystemEntry("SecurityHealth","",Path.Combine(sys32,"powershell.exe"),out _),
                "M8: System32\\powershell.exe is NOT critical even with SecurityHealth name");
            check(StartupManager.IsCriticalSystemEntry("Anything","",Path.Combine(sys32,"SecurityHealthSystray.exe"),out _),
                "M8: System32\\SecurityHealthSystray.exe IS critical");
            check(StartupManager.IsCriticalSystemEntry("Audio","",Path.Combine(sys32,"DriverStore","FileRepository","realtek","RtkAudUService64.exe"),out _),
                "M8: DriverStore RtkAudUService64.exe IS critical");

            string folder=Directory.CreateDirectory(Path.Combine(work,"startup-folder")).FullName;
            string trickyLnk=Path.Combine(folder,"foo.exe helper.lnk");
            File.WriteAllText(trickyLnk,"dummy shortcut");
            var cfg=new StartupSourceConfig{
                Hive=Microsoft.Win32.RegistryHive.CurrentUser,
                View=Microsoft.Win32.RegistryView.Default,
                ApprovedView=Microsoft.Win32.RegistryView.Default,
                ApprovedSubKey=@"Software\CleanupStudioTest\NonExistentApproved",
                FolderPath=folder,
                Source=StartupSource.UserStartupFolder,
                RequiresAdmin=false
            };
            var loaded=new StartupManager([cfg],()=>false).LoadAll().Single();
            check(loaded.FileExists&&loaded.ExecutablePath.Equals(trickyLnk,StringComparison.OrdinalIgnoreCase)&&
                  loaded.ResolvedPath.Equals(trickyLnk,StringComparison.OrdinalIgnoreCase),
                "L1: LoadFolderSource keeps full filename 'foo.exe helper.lnk' intact");
        }

        // P.6: Undo history saved only after confirmed success; StartupApproval deadline validation
        {
            var historyDir=Path.Combine(work,"undo-history");
            var history=new HistoryFile<Shell.Previous>(historyDir,"startup-history.json");
            var item=new StartupItem{Source=StartupSource.HkcuRun,ApprovedValueName="TestApp",Command="test.exe",Enabled=true};
            var key=Shell.Identity(item);
            var originalStamp=new DateTime(2025,1,2,3,4,5,DateTimeKind.Utc);
            history.Save(new Dictionary<string,Shell.Previous>{{key,new(false,originalStamp)}});

            bool state=true;
            StartupItem[] Load()=>[new StartupItem{Source=StartupSource.HkcuRun,ApprovedValueName="TestApp",Command="test.exe",Enabled=state}];
            bool failed=false;
            try{
                Shell.ToggleCore(item,null,Load,_=>throw new OperationCanceledException(),history).GetAwaiter().GetResult();
            }catch(OperationCanceledException){failed=true;}
            check(failed&&history.Load()[key].Utc==originalStamp&&!history.Load()[key].Enabled,
                "P.6: failed startup toggle does not overwrite existing startup-history.json");

            var ok=Shell.ToggleCore(item,null,Load,_=>{state=false;return System.Threading.Tasks.Task.CompletedTask;},history).GetAwaiter().GetResult();
            check(ok=="ok"&&history.Load()[key].Enabled&&history.Load()[key].Utc!=originalStamp,
                "P.6: successful startup toggle updates startup-history.json");

            var now=DateTimeOffset.UtcNow;
            check(StartupApproval.IsDeadlineValid(now.AddSeconds(60).ToUnixTimeSeconds(),now)&&
                  !StartupApproval.IsDeadlineValid(now.AddSeconds(-5).ToUnixTimeSeconds(),now)&&
                  !StartupApproval.IsDeadlineValid(now.AddMinutes(10).ToUnixTimeSeconds(),now),
                "P.6: StartupApproval.IsDeadlineValid accepts valid window and rejects expired/far-future");
            check(StartupApproval.Run(["--startup-approved",new string('a',64),"en",now.AddSeconds(-10).ToUnixTimeSeconds().ToString()]) is 3 or 5,
                "P.6: StartupApproval.Run rejects expired deadline");

            string sysNotepad=Path.Combine(Environment.SystemDirectory,"notepad.exe");
            if(File.Exists(sysNotepad))
                check(AuthenticodeVerifier.VerifyOffline(sysNotepad)=="signed","AuthenticodeVerifier verifies signed system binary offline");
            string unsignedBin=Path.Combine(work,"unsigned-probe.exe");
            File.WriteAllBytes(unsignedBin,new byte[]{0x4D,0x5A,0x90,0x00,0x03,0x00,0x00,0x00});
            check(AuthenticodeVerifier.VerifyOffline(unsignedBin) is "unsigned" or "invalid","AuthenticodeVerifier flags unsigned PE binary");

            string tasksDir=Directory.CreateDirectory(Path.Combine(work,"fake-tasks")).FullName;
            File.WriteAllText(Path.Combine(tasksDir,"VendorUpdater"),
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"+
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\n"+
                "  <RegistrationInfo><Author>Contoso Tools</Author></RegistrationInfo>\n"+
                "  <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>\n"+
                "  <Settings><Enabled>true</Enabled></Settings>\n"+
                "  <Actions><Exec><Command>\""+unsignedBin+"\"</Command><Arguments>--silent</Arguments></Exec></Actions>\n"+
                "</Task>");
            File.WriteAllText(Path.Combine(tasksDir,"DailyBackup"),
                "<Task><Triggers><TimeTrigger/></Triggers><Actions><Exec><Command>cmd.exe</Command></Exec></Actions></Task>");
            File.WriteAllText(Path.Combine(tasksDir,"MaliciousDtd"),
                "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]><Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>&xxe;</Command></Exec></Actions></Task>");

            var taskMgr=new StartupManager([new StartupSourceConfig{TasksRootPath=tasksDir,Source=StartupSource.ScheduledTask,RequiresAdmin=true}],()=>false);
            var taskItems=taskMgr.LoadAll();
            check(taskItems.Length==1&&taskItems[0].Name=="VendorUpdater"&&taskItems[0].Source==StartupSource.ScheduledTask&&
                !taskItems[0].CanToggle&&taskItems[0].Publisher=="Contoso Tools"&&taskItems[0].SignatureStatus is "unsigned" or "invalid"&&
                !taskItems[0].IsMicrosoft,
                "StartupManager loads logon ScheduledTask XML, ignores non-logon/DTD tasks, and verifies signature offline");
            check(!Shell.HubPlan.ValidRows(Shell.HubAction.Toggle,[taskItems[0]]),
                "Read-only ScheduledTask cannot be toggled via HubPlan");
        }
    }
}
