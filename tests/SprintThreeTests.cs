using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintThreeTests {

    static void TestSprintFour(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        foreach(uint attr in new uint[]{0x1000,0x40000,0x400000})
            check(FileGuard.IsCloud(attr)&&!FileGuard.IsCloud(0x20),"Cloud flag "+attr);
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"PrivateUser")).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,new string('d',140),new string('e',130))).FullName;
        var path=Path.Combine(folder,"remote.gguf");
        File.WriteAllBytes(path,new byte[4096]);
        var info=Shell.Reveal(path);
        check(!info.UseShellExecute&&Path.GetFileName(info.FileName)=="explorer.exe"&&
            info.ArgumentList.SequenceEqual(new[]{"/select,",path}),"Reveal selects long path as data");
        reject(()=>Shell.Reveal(path+".exe"),"Reveal missing target");
        File.SetAttributes(path,FileAttributes.Offline);
        try{
            var entry=FastScanner.Walk(root,new ScanTotals(),default,false,false,DateTime.MinValue,false,true).Single();
            check(entry.CloudOnly&&entry.LogicalBytes==4096,"Cloud metadata on long path");
            check(!FastScanner.Walk(root,new ScanTotals(),default,false,false,DateTime.MinValue).Any(),"Photo walk excludes offline");
            void Blocked(Action read,string message){
                try{read();}catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==5){
                    check(true,message);return;
                }
                check(false,message);
            }
            Blocked(()=>FileGuard.OpenRegularRead(path).Dispose(),"Cloud read blocked");
            Blocked(()=>FileGuard.Capture(path),"Cloud identity blocked");
            var scan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=root,LocalAppData=root,AppData=root,MinModelBytes=1,IncludeDefaultCaches=false,
                CustomFolders=[root],ActiveProcessProvider=()=>[]
            },default);
            check(scan.Items.Any(i=>i.CloudOnly&&!i.Reviewable&&i.DuplicateGroup==null),"Cloud AI read only");
            foreach(bool md in new[]{true,false}){
                string Report(bool mask)=>StorageReport.Render(mask,md,[new DriveSummary("Q","SecretVolume","NTFS",200,192,8,96)],null,null,scan.Items,[]);
                var raw=Report(false);
                var safe=Report(true);
                check(raw.Contains("SecretVolume")&&raw.Contains("PrivateUser")&&!safe.Contains("SecretVolume")&&
                    !safe.Contains("PrivateUser")&&!safe.Contains("remote.gguf")&&
                    (md?safe.StartsWith("#"):JsonDocument.Parse(safe).RootElement.GetArrayLength()>=2),"Report redaction "+md);
            }
        }finally{File.SetAttributes(path,FileAttributes.Normal);}
    }

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        TestSprintFour(sandbox,check,reject);
        SprintFiveTests.Run(sandbox,check,reject);
        TestStorageChanges(sandbox,check);
        TestReview(sandbox,check,reject);
        TestStorage14(sandbox,check,reject);
        TestDeveloperStorageInspector(sandbox,check,reject);
        TestAiRadarTwo(sandbox,check,reject);
        TestReadOnlyCli(sandbox,check);
        TestParallelScanners(sandbox,check);
    }

    static void TestReview(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        DriveSummary Drive(DriveType type,bool ready=true,bool privacy=false)=>
            DriveSummary.Describe(type,ready,@"Q:\","Label","NTFS",200,8,privacy);
        check(Drive(DriveType.Fixed) is {Letter:"Q",Name:"Label",Format:"NTFS",Total:200,Used:192,Free:8,Percent:96},
            "Drive capacity");
        check(Drive(DriveType.Removable,true,true).Name=="","Private removable drive");
        check(Drive(DriveType.Network)==null && Drive(DriveType.Fixed,false)==null,"Unavailable drives filtered");
        check(DriveSummary.NormalizeDriveRoot("c")==@"C:\" &&
            DriveSummary.NormalizeDriveRoot("d:")==@"D:\" &&
            DriveSummary.NormalizeDriveRoot(@"e:\")==@"E:\","Drive root normalized");
        var snapOverview=DriveSummary.ReadyWithSnapshots(true,Path.Combine(sandbox,"no-snaps-profile")).ToArray();
        check(snapOverview.All(d=>d.LastSnapshotUtc==null&&d.SnapshotCount==0),"Drives without snapshots report null date and 0 count");
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"review14")).FullName;
        DiskScanResult Scan()=>DiskAnalyzer.Analyze(root,default,null,null,Path.Combine(sandbox,"auto14"),0,
            DiskAnalyzer.DefaultTopFilesLimit,1000,3);
        void Put(string folder,int bytes)=>File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(
            Path.Combine(root,folder)).FullName,"file.dat"),new byte[bytes]);
        Put("grow",10); Put("shrink",40); Put("gone",15);
        for(int i=1;i<=110;i++)File.WriteAllBytes(Path.Combine(root,i+".mp4"),new byte[i]);
        var scan=Scan();
        check(scan.TopFiles.Count==100 && scan.TopFiles[0].SizeBytes==110 && scan.TopFiles[^1].SizeBytes==13,"Largest 100");
        check(new[]{"a.MKV","a.gguf","a.zip","a.iso","a.txt"}.Select(LargestFiles.Kind)
            .SequenceEqual(new[]{"video","model","archive","image","other"}),"Largest file categories");
        var store=new NamedSnapshots(sandbox,scan.RootPath);
        var a=store.Save(scan,"A");
        Put("grow",60); Put("shrink",20);
        Directory.Move(Path.Combine(root,"gone"),Path.Combine(root,"added"));
        var b=store.Save(Scan(),"B");
        store=new NamedSnapshots(sandbox,scan.RootPath);
        check(store.List().Contains(a) && store.List().Contains(b),"Snapshot reload");
        var diff=store.Compare(a.Id,b.Id);
        FolderDelta Change(string name)=>diff.Changes.Single(c=>Path.GetFileName(c.Path)==name);
        check(diff.Delta==30 && Change("grow").Delta==50 && Change("shrink").Delta==-20,"Snapshot growth and shrink");
        check(Change("added").Added && Change("gone").Removed && store.Compare(b.Id,a.Id).Delta==-30,"Snapshot membership and direction");
        var other=new NamedSnapshots(sandbox,sandbox);
        reject(()=>other.Save(scan,"wrong"),"Snapshot root mismatch");
        reject(()=>other.Compare(a.Id,b.Id),"Cross-root comparison blocked");
        var original=scan.TopFiles[1];
        var bound=LargestFiles.Capture(original);
        File.Move(original.FullPath,original.FullPath+".saved");
        File.WriteAllBytes(original.FullPath,new byte[original.SizeBytes]);
        File.SetLastWriteTimeUtc(original.FullPath,original.LastWriteUtc);
        reject(()=>LargestFiles.Capture(original,bound),"Largest replacement rejected despite same size and timestamp");
        var file=scan.TopFiles[0];
        var identity=LargestFiles.Capture(file);
        check(HardLinkTestHelper.TryCreate(Path.Combine(root,"alias.mp4"),file.FullPath),"Largest file linked");
        reject(()=>LargestFiles.Capture(file,identity),"Largest file rechecks links");
        reject(()=>LargestFiles.Capture(new DiskFileItem{FullPath=Path.Combine(Environment.SystemDirectory,"test14.dat")}),"Largest system file blocked");
    }

    static void TestStorage14(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var home=Path.Combine(sandbox,"storage14");
        var local=Path.Combine(home,"local");
        var roaming=Path.Combine(home,"roaming");
        string Write(string relative,int length=4096){
            var path=Path.Combine(home,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path,new byte[length]);
            return path;
        }
        foreach(var folder in new[]{"checkpoints","loras","vae","controlnet","clip","embeddings"})
            Write($@"Documents\ComfyUI\models\{folder}\{folder}.safetensors");
        Write(@".cache\torch\hub\checkpoints\model.pt");
        Write(@".cache\huggingface\transformers\example.safetensors");
        Write(@".cache\huggingface\diffusers\example.safetensors");
        const int length=512*1024;
        var original=Write(@"custom\a.gguf",length);
        Write(@"custom\b.gguf",length);
        var other=Write(@"custom\other.gguf",length);
        const long binLimit=100L*1024*1024;
        using(var file=File.Create(Path.Combine(home,"custom","limit.bin")))file.SetLength(binLimit);
        using(var file=File.Create(Path.Combine(home,"custom","large.bin")))file.SetLength(binLimit+1);
        var sample=AiRadar.ComputeSampleSha256(original,default);
        foreach(int position in new[]{0,length/2,length-1,100000}){
            var bytes=new byte[length];
            bytes[position]=1;
            File.WriteAllBytes(other,bytes);
            check((AiRadar.ComputeSampleSha256(other,default)==sample)==(position==100000),"GGUF sample offset "+position);
        }
        var linked=Write(@"custom\linked.gguf",length);
        check(HardLinkTestHelper.TryCreate(Path.Combine(home,"external.gguf"),linked),"External model link created");
        var scan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=home,LocalAppData=local,AppData=roaming,MinModelBytes=1,IncludeDefaultCaches=true,
            CustomFolders=[Path.GetDirectoryName(original)],ActiveProcessProvider=()=>[]
        },default);
        check(scan.Items.Where(i=>i.Platform=="ComfyUI"&&i.Kind=="model"&&i.ComponentFolder!=null).Select(x=>x.ComponentFolder).Distinct().Count()==6,
            "ComfyUI exposes six distinct component folders");
        check(scan.Items.Count(i=>i.Platform is "Transformers" or "Diffusers"&&i.InventoryOnly&&!i.Reviewable&&!i.CanDirectDelete)==2,
            "Legacy model caches are inventory only");
        check(scan.Items.Any(i=>i.Platform=="PyTorch"&&i.SizeBytes==4096),"TorchHub detected");
        check(!scan.Items.Any(i=>i.Name=="limit.bin")&&scan.Items.Any(i=>i.Name=="large.bin"),
            "BIN files must exceed 100 MiB");
        var group=scan.Items.Single(i=>i.Path==original).DuplicateGroup;
        check(group!=null&&scan.Items.Single(i=>i.Name=="b.gguf").DuplicateGroup==group,"GGUF confirmed independent copies");
        check(scan.Items.Single(i=>i.Path==other).DuplicateGroup==null,"Full hash rejects matching samples");
        var shared=scan.Items.Single(i=>i.Path==linked);
        check(shared.Linked&&shared.Reviewable&&shared.CanDirectDelete&&shared.DuplicateGroup==null,
            "External hard link tracked as shared data and still deletable without breaking its alias");

        var disk=Write(@"local\Packages\Distro\LocalState\ext4.vhdx",8192);
        var roots=new[]{@"local\uv\cache",@"local\pip\cache",@".cargo\registry\cache",@".nuget\packages",@"local\npm-cache",@"local\pnpm\store"};
        var files=roots.Select(r=>Write(Path.Combine(r,"sample.dat"))).ToArray();
        var options=new DeveloperStorageOptions{UserProfile=home,LocalAppData=local,AppData=roaming,
            ProgramFiles="",IncludeRegistryWsl=false,RunDockerDf=false};
        DeveloperStorageItem[] Inspect()=>DeveloperStorageInspector.Inspect(options,default).GetAwaiter().GetResult().Items.ToArray();
        var items=Inspect();
        var wsl=items.Single(i=>i.Path==disk);
        check(wsl.ReadOnly&&!wsl.CanQuarantine&&wsl.Availability=="available"&&wsl.AllocatedBytes.HasValue,"WSL package disk metadata");
        using(var handle=File.OpenRead(disk))
            check(Inspect().Single(i=>i.Path==disk).Availability=="busy","Open VHDX reported busy");
        var caches=items.Where(i=>i.Category=="developer"&&i.ReasonCode!="ai-radar-ref").ToArray();
        check(caches.Length==6&&caches.All(i=>i.CanQuarantine),"Six developer caches eligible");
        var rules=new Exclusions(Directory.CreateDirectory(Path.Combine(sandbox,"rules14")).FullName,home);
        var vault=new QuarantineStore(Path.Combine(sandbox,"vault14"));
        var result=DeveloperStorageInspector.QuarantineSelected(caches,rules,vault,default);
        check(result.QuarantinedCount==6&&files.All(f=>!File.Exists(f))&&File.Exists(disk),"Cache quarantine leaves WSL intact");
        foreach(var entry in vault.ListEntries())vault.RestoreEntry(entry.Id,default);
        check(files.All(File.Exists),"Restore six caches");
        var uv=Inspect().Single(i=>i.Platform=="uv");
        check(HardLinkTestHelper.TryCreate(Path.Combine(home,"dependency.dat"),files[0]),"Cache link created after scan");
        reject(()=>DeveloperStorageInspector.QuarantineSelected([uv],rules,vault,default),"Revalidate hard links before cache move");
        check(Inspect().Single(i=>i.Platform=="uv").ReadOnly&&File.Exists(files[0]),"Linked cache stays read-only");
    }

    internal static void TestStorageChanges(string sandbox,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"changes-root")).FullName;
        var snapDir=Path.Combine(sandbox,"changes-snaps");
        FileGuard.CreateSettingsDirectory(snapDir);
        var qDir=Path.Combine(sandbox,"changes-vault");
        var vault=new QuarantineStore(qDir);
        var qFile=Path.Combine(sandbox,"q-sample.bin");
        File.WriteAllBytes(qFile,new byte[512]);
        vault.QuarantineFile(qFile,QuarantineKind.Leftover,default);

        // 1. Nested deduplication & arithmetic honesty test
        var t0=DateTime.UtcNow.AddDays(-32);
        var t7=DateTime.UtcNow.AddDays(-7);
        var t1=DateTime.UtcNow.AddDays(-1);
        var tNow=DateTime.UtcNow;

        var baseline=new DiskAnalyzer.DiskSnapshot{
            Version=1,
            RootPath=root,
            CapturedAtUtc=t1.ToString("o"),
            TotalBytes=1000,
            VolumeFreeBytes=50_000,
            VolumeTotalBytes=100_000,
            Folders=[
                new(){Path=Path.Combine(root,"Media"),Bytes=500},
                new(){Path=Path.Combine(root,"Media","Clips"),Bytes=400},
                new(){Path=Path.Combine(root,"Removed"),Bytes=200},
                new(){Path=Path.Combine(root,"Removed","Nested"),Bytes=150}
            ]
        };
        var latest=new DiskAnalyzer.DiskSnapshot{
            Version=1,
            RootPath=root,
            CapturedAtUtc=tNow.ToString("o"),
            TotalBytes=1900,
            VolumeFreeBytes=48_500,
            VolumeTotalBytes=100_000,
            Folders=[
                new(){Path=Path.Combine(root,"Media"),Bytes=1100},
                new(){Path=Path.Combine(root,"Media","Clips"),Bytes=1000},
                new(){Path=Path.Combine(root,"Fresh"),Bytes=300}
            ]
        };

        var diff=StorageChanges.Compare(baseline,latest,"last",["last"],512);
        check(diff.Status=="ready"&&diff.LogicalDeltaBytes==900,"StorageChanges logical delta");
        check(diff.VolumeFreeDeltaBytes==-1500&&diff.QuarantineBytes==512,"StorageChanges free delta & quarantine bytes");
        // Media (+600) has descendant Media\Clips (+600 >= 50%), so only Clips is reported (no double-counting!)
        check(diff.Grown.Length==1&&diff.Grown[0].Name=="Clips"&&diff.Grown[0].DeltaBytes==600,"StorageChanges no nested growth double-count");
        check(diff.NewFolders.Length==1&&diff.NewFolders[0].Name=="Fresh"&&diff.NewFolders[0].DeltaBytes==300,"StorageChanges new folder");
        // Removed (-200) and Removed\Nested (-150): only top-most Removed (-200) is counted
        check(diff.RemovedFolders.Length==1&&diff.RemovedFolders[0].Name=="Removed"&&diff.RemovedFolders[0].DeltaBytes==-200,"StorageChanges no nested removed double-count");
        // A winning parent covers branches through unlisted intermediate directories.
        var nested=new DiskAnalyzer.DiskSnapshot{
            RootPath=root,
            TotalBytes=1000,
            Folders=[
                new(){Path=Path.Combine(root,"A"),Bytes=500},
                new(){Path=Path.Combine(root,"a","Middle","First"),Bytes=120},
                new(){Path=Path.Combine(root,"A","Second"),Bytes=120},
                new(){Path=Path.Combine(root,"Adjacent"),Bytes=200},
                new(){Path=Path.Combine(root,"B"),Bytes=60},
                new(){Path=Path.Combine(root,"B","AtHalf"),Bytes=30}
            ]
        };
        var collapsed=StorageChanges.Compare(new(){RootPath=root},nested,"last",["last"],0);
        check(collapsed.NewFolders.Select(x=>x.Name).SequenceEqual(["A","Adjacent","AtHalf"]),
            "StorageChanges collapses sibling growth, keeps equal threshold and respects path boundaries");
        var capped=new DiskAnalyzer.DiskSnapshot{
            RootPath=root,
            TotalBytes=1000,
            Folders=[new(){Path=Path.Combine(root,"A","Second"),Bytes=100}]
        };
        var cutoff=StorageChanges.Compare(capped,nested,"last",["last"],0);
        check(cutoff.Grown.Single().DeltaBytes==20&&cutoff.NewFolders.Any(x=>x.Name=="A")&&cutoff.OtherDeltaBytes==-20,
            "StorageChanges preserves measured growth when its parent is missing from the baseline");
        // Membership changes are observations, so only measured growth/shrinkage explains the total.
        check(diff.OtherDeltaBytes==300,"StorageChanges exact other/unexplained reconciliation");

        // Balanced growth + shrinkage in folders present in both snapshots leaves 0 unexplained variance
        var swapBase=new DiskAnalyzer.DiskSnapshot{
            Version=1,RootPath=root,CapturedAtUtc=t1.ToString("o"),TotalBytes=100_000,
            Folders=[
                new(){Path=Path.Combine(root,"Alpha"),Bytes=20_000},
                new(){Path=Path.Combine(root,"Beta"),Bytes=80_000}
            ]
        };
        var swapNow=new DiskAnalyzer.DiskSnapshot{
            Version=1,RootPath=root,CapturedAtUtc=tNow.ToString("o"),TotalBytes=99_000,
            Folders=[
                new(){Path=Path.Combine(root,"Alpha"),Bytes=90_000},
                new(){Path=Path.Combine(root,"Beta"),Bytes=9_000}
            ]
        };
        var swapDiff=StorageChanges.Compare(swapBase,swapNow,"last",["last"],0);
        check(swapDiff.Grown.Length==1&&swapDiff.Grown[0].DeltaBytes==70_000&&
              swapDiff.Shrunk.Length==1&&swapDiff.Shrunk[0].Name=="Beta"&&swapDiff.Shrunk[0].DeltaBytes==-71_000&&
              swapDiff.OtherDeltaBytes==0,
            "StorageChanges tracks shrunken folders separately so moved/balanced changes leave zero unexplained delta");

        // 2. Multi-window history (last, 7d, 30d) read-only LoadSaved
        var hist=new[]{
            new DiskAnalyzer.DiskSnapshot{Version=1,RootPath=root,CapturedAtUtc=t0.ToString("o"),TotalBytes=200,Folders=[]},
            new DiskAnalyzer.DiskSnapshot{Version=1,RootPath=root,CapturedAtUtc=t7.ToString("o"),TotalBytes=600,Folders=[]},
            baseline,
            latest
        };
        var histPath=Path.Combine(snapDir,DiskAnalyzer.SnapshotHistoryFileName(root));
        File.WriteAllText(histPath,JsonSerializer.Serialize(hist));
        var removed=Path.Combine(sandbox,"removed-folder");
        var missingDir=Path.Combine(sandbox,"missing-history");
        FileGuard.CreateSettingsDirectory(missingDir);
        File.WriteAllText(Path.Combine(missingDir,DiskAnalyzer.SnapshotHistoryFileName(removed)),JsonSerializer.Serialize(new[]{new DiskAnalyzer.DiskSnapshot{Version=1,RootPath=removed,CapturedAtUtc=t0.ToString("o"),TotalBytes=200,Folders=[]}}));
        check(StorageChanges.LoadSaved(sandbox,"last",removed,missingDir,vault).Status=="missing","Deleted source never prompts for same folder");
        var rLast=StorageChanges.LoadSaved(sandbox,"last",root,snapDir,vault);
        var r7=StorageChanges.LoadSaved(sandbox,"7d",root,snapDir,vault);
        var r30=StorageChanges.LoadSaved(sandbox,"30d",root,snapDir,vault);
        check(rLast.AvailableModes.SequenceEqual(["last","7d","30d"]),"StorageChanges available modes last/7d/30d");
        check(rLast.LogicalDeltaBytes==900&&r7.LogicalDeltaBytes==1300&&r30.LogicalDeltaBytes==1700,"StorageChanges window deltas last/7d/30d");
        check(rLast.QuarantineCount==1&&rLast.QuarantineBytes==512,"StorageChanges live quarantine count and bytes");

        // 3. DiskAnalyzer real 2-pass snapshot history creation
        var liveDir=Directory.CreateDirectory(Path.Combine(sandbox,"changes-live")).FullName;
        var liveSnapDir=Path.Combine(sandbox,"changes-live-snaps");
        var sub=Directory.CreateDirectory(Path.Combine(liveDir,"SubA")).FullName;
        File.WriteAllBytes(Path.Combine(sub,"a.bin"),new byte[1024]);
        DiskAnalyzer.Analyze(liveDir,default,null,null,liveSnapDir,0,100,200,24);
        File.WriteAllBytes(Path.Combine(sub,"b.bin"),new byte[2048]);
        DiskAnalyzer.Analyze(liveDir,default,null,null,liveSnapDir,0,100,200,24);
        var liveChanges=StorageChanges.LoadSaved(sandbox,"last",liveDir,liveSnapDir,vault);
        check(liveChanges.Status=="ready"&&liveChanges.LogicalDeltaBytes==2048&&liveChanges.Grown.Any(g=>g.Name=="SubA"&&g.DeltaBytes==2048),"StorageChanges real DiskAnalyzer 2-pass");
    }

    static void TestDeveloperStorageInspector(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var home=Directory.CreateDirectory(Path.Combine(sandbox,"dev-home")).FullName;
        var local=Directory.CreateDirectory(Path.Combine(sandbox,"dev-local")).FullName;
        var vhdxPath=Path.Combine(local,"Docker","wsl","data","ext4.vhdx");
        Directory.CreateDirectory(Path.GetDirectoryName(vhdxPath));
        File.WriteAllBytes(vhdxPath,new byte[4096]);

        var gradleCache=Directory.CreateDirectory(Path.Combine(home,".gradle","caches")).FullName;
        File.WriteAllBytes(Path.Combine(gradleCache,"dep.jar"),new byte[2048]);

        var shaderCache=Directory.CreateDirectory(Path.Combine(local,"NVIDIA","DXCache")).FullName;
        File.WriteAllBytes(Path.Combine(shaderCache,"shader.bin"),new byte[1024]);

        var unityCache=Directory.CreateDirectory(Path.Combine(local,"Unity","cache")).FullName;
        Directory.CreateDirectory(Path.Combine(unityCache,"saves"));
        File.WriteAllBytes(Path.Combine(unityCache,"saves","slot1.sav"),new byte[512]);

        var result=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
            UserProfile=home,
            LocalAppData=local,
            AppData=Path.Combine(sandbox,"dev-roaming"),
            ProgramFiles="",
            IncludeRegistryWsl=false,
            RunDockerDf=false
        },default).GetAwaiter().GetResult();

        var vhdx=result.Items.Single(i=>i.Category=="vhdx");
        check(vhdx.ReadOnly&&!vhdx.CanQuarantine&&!DeveloperStorageInspector.IsQuarantineAllowed(vhdx)&&
            vhdx.SizeBytes==4096&&vhdx.MaintenanceCommands.SequenceEqual(["docker system df","wsl --shutdown"]),"DevInspector .vhdx strictly read-only with commands");

        var rulesLocal=Directory.CreateDirectory(Path.Combine(sandbox,"dev-rules")).FullName;
        var rules=new Exclusions(rulesLocal,home);
        var vault=new QuarantineStore(Path.Combine(sandbox,"dev-vault"));

        // Hard invariant: .vhdx can NEVER be quarantined even if flags are forged
        reject(()=>DeveloperStorageInspector.QuarantineSelected([vhdx],rules,vault,default),"DevInspector rejects .vhdx quarantine");
        var forgedVhdx=new DeveloperStorageItem{
            Category="developer",Platform="WSL2",Name="forged",Path=vhdxPath,
            SizeBytes=4096,FileCount=1,ReadOnly=false,CanQuarantine=true,Expected=FileGuard.Capture(vhdxPath)
        };
        check(!DeveloperStorageInspector.IsQuarantineAllowed(forgedVhdx),"DevInspector IsQuarantineAllowed blocks forged .vhdx path");
        reject(()=>DeveloperStorageInspector.QuarantineSelected([forgedVhdx],rules,vault,default),"DevInspector rejects forged .vhdx");
        check(File.Exists(vhdxPath),"DevInspector .vhdx untouched");

        // Protected subfolder (saves/) inside cache blocks quarantine
        var unityItem=result.Items.Single(i=>i.Platform=="Unity");
        check(unityItem.ReadOnly&&!unityItem.CanQuarantine,"DevInspector protects saves subfolder");

        // Shader cache has recompile warning and can be safely quarantined & restored
        var shaderItem=result.Items.Single(i=>i.Platform=="NVIDIA");
        check(shaderItem.ReasonCode=="shader-recompile"&&shaderItem.CanQuarantine,"DevInspector shader warning");
        var gradleItem=result.Items.Single(i=>i.Platform=="Gradle");
        var outcome=DeveloperStorageInspector.QuarantineSelected([gradleItem,shaderItem],rules,vault,default);
        check(outcome.QuarantinedCount==2&&outcome.FreedBytes==3072&&!Directory.Exists(gradleCache)&&!Directory.Exists(shaderCache),"DevInspector safe cache quarantine");

        // Env-aware & read-only developer caches (HuggingFace excluded from TotalCacheBytes)
        string devEnv=Directory.CreateDirectory(Path.Combine(sandbox,"dev-env-caches")).FullName;
        string devLocal=Directory.CreateDirectory(Path.Combine(devEnv,"local")).FullName;
        string hfEnv=Directory.CreateDirectory(Path.Combine(devEnv,"custom-hf")).FullName;
        string hfHubDir=Directory.CreateDirectory(Path.Combine(hfEnv,"hub")).FullName;
        string goEnv=Directory.CreateDirectory(Path.Combine(devEnv,"custom-go")).FullName;
        string goModDir=Directory.CreateDirectory(Path.Combine(goEnv,"pkg","mod")).FullName;
        string bunEnv=Directory.CreateDirectory(Path.Combine(devEnv,"custom-bun")).FullName;
        string bunCacheDir=Directory.CreateDirectory(Path.Combine(bunEnv,"install","cache")).FullName;
        string nugetV3=Directory.CreateDirectory(Path.Combine(devLocal,"NuGet","v3-cache")).FullName;
        string mavenDir=Directory.CreateDirectory(Path.Combine(devEnv,".m2","repository")).FullName;
        File.WriteAllBytes(Path.Combine(hfHubDir,"model.bin"),new byte[500]);
        File.WriteAllBytes(Path.Combine(goModDir,"mod.zip"),new byte[200]);
        File.WriteAllBytes(Path.Combine(bunCacheDir,"pkg.tgz"),new byte[300]);
        File.WriteAllBytes(Path.Combine(nugetV3,"index.json"),new byte[100]);
        File.WriteAllBytes(Path.Combine(mavenDir,"lib.jar"),new byte[400]);
        var envRes=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
            UserProfile=devEnv,LocalAppData=devLocal,HfHomeEnv=hfEnv,GoPathEnv=goEnv,BunInstallEnv=bunEnv,IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        var hfItem=envRes.Items.SingleOrDefault(i=>i.Platform=="Hugging Face");
        check(hfItem!=null&&hfItem.ReadOnly&&!hfItem.CanQuarantine&&hfItem.ReasonCode=="ai-radar-ref",
            "DevInspector HuggingFace Hub is read-only reference");
        check(envRes.TotalCacheBytes==200+300+100+400,
            "DevInspector excludes HuggingFace Hub from TotalCacheBytes to avoid double-counting");
        check(envRes.Items.Where(i=>i.Platform is "Go" or "Bun" or "Maven" or "NuGet").All(i=>i.ReadOnly&&!i.CanQuarantine),
            "DevInspector added env-aware caches are strictly read-only");
        foreach(var entry in vault.ListEntries())vault.RestoreEntry(entry.Id,default);
        check(File.Exists(Path.Combine(gradleCache,"dep.jar"))&&File.Exists(Path.Combine(shaderCache,"shader.bin")),"DevInspector cache restore");

        string overlap=Directory.CreateDirectory(Path.Combine(sandbox,"cache-overlap")).FullName;
        string localCache=Directory.CreateDirectory(Path.Combine(overlap,"local","D3DSCache")).FullName;
        string shader=Path.Combine(localCache,"shader.bin");
        File.WriteAllBytes(shader,[1,2,3,4]);
        var same=DeveloperStorageInspector.Inspect(new(){
            LocalAppData=Path.Combine(overlap,"local"),SccacheDirEnv=localCache,
            IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        check(same.Items.Single() is {ReadOnly:true,CanQuarantine:false}&&same.TotalCacheBytes==4,
            "DevInspector aliases keep the conservative policy and one total");
        string nested=Directory.CreateDirectory(Path.Combine(localCache,"cache")).FullName;
        File.WriteAllBytes(Path.Combine(nested,"generated.bin"),[1,2,3]);
        var overlaps=DeveloperStorageInspector.Inspect(new(){
            LocalAppData=Path.Combine(overlap,"local"),DenoDirEnv=nested,
            IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        check(overlaps.Items.Count==2&&overlaps.Items.All(i=>i.ReadOnly&&!i.CanQuarantine&&i.ReasonCode=="overlapping-cache")&&
            overlaps.TotalCacheBytes==7,"DevInspector overlapping roots are read-only and counted once");
        reject(()=>DeveloperStorageInspector.QuarantineSelected([overlaps.Items[0]],rules,vault,default),
            "DevInspector refuses to move an overlapping cache");
        check(File.Exists(shader),"DevInspector preserves overlapping cache data");
        var broad=DeveloperStorageInspector.Inspect(new(){
            UserProfile=overlap,DenoDirEnv=overlap,IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        check(broad.Items.Count==0&&broad.Skipped==1,"DevInspector skips a configured profile root");

        // 2026 developer caches: Playwright, vcpkg, Deno, Zig, Dart Pub, Electron, Cypress, Puppeteer, Intel ShaderCache
        string dev2026=Directory.CreateDirectory(Path.Combine(sandbox,"dev-2026")).FullName;
        string dev2026Local=Directory.CreateDirectory(Path.Combine(dev2026,"local")).FullName;
        string pwDir=Directory.CreateDirectory(Path.Combine(dev2026,"pw-browsers")).FullName;
        string vcpkgDir=Directory.CreateDirectory(Path.Combine(dev2026,"vcpkg-bin")).FullName;
        string denoDir=Directory.CreateDirectory(Path.Combine(dev2026,"deno-dir")).FullName;
        string zigDir=Directory.CreateDirectory(Path.Combine(dev2026,"zig-cache")).FullName;
        string pubDir=Directory.CreateDirectory(Path.Combine(dev2026,"pub-cache")).FullName;
        File.WriteAllBytes(Path.Combine(pwDir,"chrome.bin"),new byte[500]);
        File.WriteAllBytes(Path.Combine(vcpkgDir,"pkg.zip"),new byte[400]);
        File.WriteAllBytes(Path.Combine(denoDir,"gen.js"),new byte[300]);
        File.WriteAllBytes(Path.Combine(zigDir,"o.obj"),new byte[250]);
        File.WriteAllBytes(Path.Combine(pubDir,"pub.tar"),new byte[200]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(dev2026Local,"electron","Cache")).FullName,"e.zip"),new byte[150]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(dev2026Local,"Cypress","Cache")).FullName,"c.zip"),new byte[150]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(dev2026,".cache","puppeteer")).FullName,"p.zip"),new byte[150]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(dev2026Local,"Intel","ShaderCache")).FullName,"i.bin"),new byte[150]);
        var res2026=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
            UserProfile=dev2026,LocalAppData=dev2026Local,
            PlaywrightBrowsersEnv=pwDir,VcpkgBinaryCacheEnv=vcpkgDir,DenoDirEnv=denoDir,ZigCacheEnv=zigDir,PubCacheEnv=pubDir,
            IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        foreach(string plat in new[]{"Playwright","vcpkg","Deno","Zig","Flutter / Dart","Electron","Cypress","Puppeteer","Intel"}){
            check(res2026.Items.Any(i=>i.Platform==plat),"DevInspector 2.0 discovers "+plat);
        }
        check(res2026.Items.Single(i=>i.Platform=="Flutter / Dart").ReadOnly,"Dart Pub Cache stays read-only");

        // 2026 AI / IDE / toolchain caches (Conda, Triton, PyTorch Hub, pre-commit, Poetry, Ruff, Composer, JetBrains Toolbox, sccache, Godot, OptixCache, Cursor/Windsurf/VS Code CachedData)
        string devExtra=Directory.CreateDirectory(Path.Combine(sandbox,"dev-2026-extra")).FullName;
        string devExtraLocal=Directory.CreateDirectory(Path.Combine(devExtra,"local")).FullName;
        string devExtraAppData=Directory.CreateDirectory(Path.Combine(devExtra,"roaming")).FullName;
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtra,".conda","pkgs")).FullName,"a.tar.bz2"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtra,".triton","cache")).FullName,"k.cubin"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtra,".cache","torch","hub")).FullName,"m.pt"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtra,".cache","pre-commit")).FullName,"h.whl"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"pypoetry","Cache")).FullName,"p.whl"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"ruff","cache")).FullName,"r.bin"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"Composer")).FullName,"c.zip"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"JetBrains","Toolbox","download")).FullName,"j.exe"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"Mozilla","sccache","cache")).FullName,"s.zst"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"Godot","shader_cache")).FullName,"g.spv"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraLocal,"NVIDIA","OptixCache")).FullName,"o.bin"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraAppData,"Cursor","CachedData")).FullName,"v8.bin"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraAppData,"Cursor","User")).FullName,"settings.json"),new byte[64]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraAppData,"Windsurf","CachedData")).FullName,"v8.bin"),new byte[120]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(devExtraAppData,"Code","CachedData")).FullName,"v8.bin"),new byte[120]);
        var resExtra=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
            UserProfile=devExtra,LocalAppData=devExtraLocal,AppData=devExtraAppData,IncludeRegistryWsl=false
        },default).GetAwaiter().GetResult();
        foreach(string plat in new[]{"Conda / Mamba","Triton","PyTorch","pre-commit","Poetry","Ruff","Composer","JetBrains","sccache","Godot","NVIDIA","Cursor","Windsurf","VS Code"}){
            check(resExtra.Items.Any(i=>i.Platform==plat),"DevInspector 2026 extra discovers "+plat);
        }
        check(resExtra.Items.Single(i=>i.Platform=="Conda / Mamba").ReadOnly&&
              resExtra.Items.Single(i=>i.Platform=="PyTorch").ReadOnly&&
              resExtra.Items.Single(i=>i.Platform=="Composer").ReadOnly,
              "Conda, PyTorch Hub and Composer caches stay read-only");
        check(resExtra.Items.Single(i=>i.Platform=="Ruff").CanQuarantine&&
              resExtra.Items.Single(i=>i.Platform=="Poetry").CanQuarantine&&
              resExtra.Items.Single(i=>i.Platform=="Cursor").CanQuarantine&&
              resExtra.Items.Single(i=>i.Platform=="Godot").CanQuarantine&&
              resExtra.Items.Single(i=>i.Platform=="NVIDIA").CanQuarantine&&
              !resExtra.Items.Any(i=>i.Path.Contains(@"Cursor\User",StringComparison.OrdinalIgnoreCase)),
              "Ruff/Poetry/Cursor CachedData/Godot/OptixCache are quarantinesafe and Cursor User is untouched");

        // Short-circuit !hasProtected must still count every file and byte in a hardlinked cache
        string hlDev=Directory.CreateDirectory(Path.Combine(sandbox,"dev-hl-counts")).FullName;
        string hlLocal=Directory.CreateDirectory(Path.Combine(hlDev,"local")).FullName;
        string hlCache=Directory.CreateDirectory(Path.Combine(hlLocal,"uv","cache")).FullName;
        string hlSource=Path.Combine(hlDev,"external.whl");
        File.WriteAllBytes(hlSource,new byte[111]);
        string hlFirst=Path.Combine(hlCache,"00-linked.whl");
        if(HardLinkTestHelper.TryCreate(hlFirst,hlSource)){
            File.WriteAllBytes(Path.Combine(hlCache,"01-regular.whl"),new byte[222]);
            File.WriteAllBytes(Path.Combine(hlCache,"02-regular.whl"),new byte[333]);
            var hlRes=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
                UserProfile=hlDev,LocalAppData=hlLocal,IncludeRegistryWsl=false
            },default).GetAwaiter().GetResult();
            var hlItem=hlRes.Items.SingleOrDefault(i=>i.Platform=="uv");
            check(hlItem is {ReadOnly:true,CanQuarantine:false,FileCount:3,SizeBytes:666}&&hlRes.TotalCacheBytes==666,
                "DevInspector !hasProtected short-circuit preserves exact FileCount and SizeBytes across hardlinked caches");
        }else Console.WriteLine("SKIP hardlinked cache unavailable on test volume");

        // DevSpace modern manifests (.slnx) and .svelte-kit
        string slnxRoot=Directory.CreateDirectory(Path.Combine(sandbox,"dev-slnx")).FullName;
        File.WriteAllText(Path.Combine(slnxRoot,"App.slnx"),"<Solution />");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(slnxRoot,"obj")).FullName,"a.pdb"),new byte[64]);
        File.WriteAllText(Path.Combine(slnxRoot,"package.json"),"{}");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(slnxRoot,".svelte-kit")).FullName,"a.tsbuildinfo"),new byte[64]);
        var ds=new DevSpace();
        ds.Scan(slnxRoot,rules,default);
        check(ds.Items.Any(a=>a.Kind==".NET"&&Path.GetFileName(a.Path)=="obj")&&
              ds.Items.Any(a=>a.Kind=="Node.js"&&Path.GetFileName(a.Path)==".svelte-kit"),
            "DevSpace discovers .NET .slnx solutions and .svelte-kit build folders");

        // Wave L: 7 new 2026 CleanupCatalog rules (cache-only, exact profiles & blocking processes)
        var newRules=new[]{
            ("browser-librewolf",CleanupProfile.Basic,CleanupGroups.Browsers,new[]{"librewolf"}),
            ("app-notion-cache",CleanupProfile.GamerMedia,CleanupGroups.MessengersAndMedia,new[]{"Notion"}),
            ("app-figma-cache",CleanupProfile.GamerMedia,CleanupGroups.MessengersAndMedia,new[]{"Figma"}),
            ("app-obsidian-cache",CleanupProfile.GamerMedia,CleanupGroups.MessengersAndMedia,new[]{"obsidian"}),
            ("dev-windsurf-cache",CleanupProfile.Developer,CleanupGroups.Development,new[]{"Windsurf"}),
            ("dev-ruff-cache",CleanupProfile.Developer,CleanupGroups.Development,Array.Empty<string>()),
            ("dev-poetry-cache",CleanupProfile.Developer,CleanupGroups.Development,Array.Empty<string>())
        };
        foreach(var (id,profile,group,procs) in newRules){
            var rule=CleanupCatalog.Rules.SingleOrDefault(r=>r.Id==id);
            check(rule!=null&&rule.Profile==profile&&rule.Group==group&&!rule.DefaultChecked&&
                  rule.BlockingProcesses.SequenceEqual(procs),
                $"CleanupCatalog contains safe rule {id}");
        }
        // Verify Obsidian/Notion/Figma/Windsurf never target vault/settings/User paths
        foreach(var id in new[]{"app-notion-cache","app-figma-cache","app-obsidian-cache","dev-windsurf-cache"}){
            var rule=CleanupCatalog.Rules.Single(r=>r.Id==id);
            check(rule.Targets.All(t=>t.RelativePath.EndsWith(@"\Cache",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\CachedData",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\Code Cache",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\GPUCache",StringComparison.OrdinalIgnoreCase)),
                $"CleanupCatalog rule {id} targets cache subdirectories only");
        }

        // Wave L: DownloadsSweeper accepts modern installer & archive formats, rejects documents
        check(DownloadsSweeper.IsAllowedExtension("pkg.msixbundle")&&
              DownloadsSweeper.IsAllowedExtension("app.appx")&&
              DownloadsSweeper.IsAllowedExtension("app.appxbundle")&&
              DownloadsSweeper.IsAllowedExtension("dump.tar")&&
              DownloadsSweeper.IsAllowedExtension("data.gz")&&
              DownloadsSweeper.IsAllowedExtension("src.tgz")&&
              DownloadsSweeper.IsAllowedExtension("img.xz")&&
              DownloadsSweeper.IsAllowedExtension("log.bz2")&&
              DownloadsSweeper.IsAllowedExtension("pack.zst")&&
              !DownloadsSweeper.IsAllowedExtension("notes.pdf")&&
              !DownloadsSweeper.IsAllowedExtension("report.docx"),
            "DownloadsSweeper IsAllowedExtension covers MSIX/APPX and tar/gz/tgz/xz/bz2/zst while rejecting docs");
        string swRoot=Directory.CreateDirectory(Path.Combine(sandbox,"sweeper-ext")).FullName;
        var swOld=DateTime.UtcNow.AddDays(-60);
        foreach(var f in new[]{"setup.msixbundle","tool.appx","archive.tgz","blob.zst","notes.pdf","report.docx"}){
            var fp=Path.Combine(swRoot,f);
            File.WriteAllBytes(fp,new byte[2048]);
            File.SetLastWriteTimeUtc(fp,swOld);
        }
        var swScan=DownloadsSweeper.Scan(swRoot,30,1024,_=>false,default);
        check(swScan.Items.Count==4&&
              swScan.Items.Any(i=>i.Extension==".msixbundle"&&i.Category=="installer")&&
              swScan.Items.Any(i=>i.Extension==".appx"&&i.Category=="installer")&&
              swScan.Items.Any(i=>i.Extension==".tgz"&&i.Category=="archive")&&
              swScan.Items.Any(i=>i.Extension==".zst"&&i.Category=="archive"),
            "DownloadsSweeper.Scan returns new installer/archive extensions and excludes .pdf/.docx");

        // Wave L: DevSpace Zig (.zig-cache whole-dir safe) and Python (.nox/.tox)
        string zigPyRoot=Directory.CreateDirectory(Path.Combine(sandbox,"dev-zig-py")).FullName;
        string zigProj=Directory.CreateDirectory(Path.Combine(zigPyRoot,"zapp")).FullName;
        File.WriteAllText(Path.Combine(zigProj,"build.zig"),"const std = @import(\"std\");");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(zigProj,".zig-cache")).FullName,"main.o"),new byte[64]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(zigProj,"zig-out")).FullName,"app.obj"),new byte[64]);
        string pyProj=Directory.CreateDirectory(Path.Combine(zigPyRoot,"pyapp")).FullName;
        File.WriteAllText(Path.Combine(pyProj,"pyproject.toml"),"[project]\nname='demo'");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(pyProj,".nox")).FullName,"mod.pyc"),new byte[64]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(pyProj,".tox")).FullName,"mod.pyo"),new byte[64]);
        var ds2=new DevSpace();
        ds2.Scan(zigPyRoot,rules,default);
        check(ds2.Items.Any(a=>a.Kind=="Zig"&&Path.GetFileName(a.Path)==".zig-cache"&&a.Whole&&a.Restore=="zig build")&&
              ds2.Items.Any(a=>a.Kind=="Zig"&&Path.GetFileName(a.Path)=="zig-out"&&!a.Whole)&&
              ds2.Items.Any(a=>a.Kind=="Python"&&Path.GetFileName(a.Path)==".nox")&&
              ds2.Items.Any(a=>a.Kind=="Python"&&Path.GetFileName(a.Path)==".tox"),
            "DevSpace discovers Zig (.zig-cache whole-dir, zig-out) and Python (.nox/.tox)");

        // Wave Q: SpaceWorkflow.Destination smart routing for 2026 paths
        check(SpaceWorkflow.Destination(@"C:\Users\dev\AppData\Local\NVIDIA\OptixCache\data")=="shader"&&
              SpaceWorkflow.Destination(@"C:\Users\dev\AppData\Local\ruff\cache")=="developer"&&
              SpaceWorkflow.Destination(@"C:\repo\app\.zig-cache\o")=="developer"&&
              SpaceWorkflow.Destination(@"C:\Users\dev\.triton\cache")=="ai"&&
              SpaceWorkflow.Destination(@"C:\Users\dev\ModelScope\hub")=="ai"&&
              SpaceWorkflow.Destination(@"C:\Program Files\Epic Games\Fort")=="games",
            "SpaceWorkflow.Destination routes 2026 shader, developer, AI and game paths accurately");

        // Wave U: Claude Desktop, Discord Canary, VS Code Insiders cache-only rules
        var waveURules=new[]{
            ("app-claude-cache",CleanupProfile.GamerMedia,CleanupGroups.MessengersAndMedia,new[]{"Claude"}),
            ("app-discord-canary-cache",CleanupProfile.GamerMedia,CleanupGroups.MessengersAndMedia,new[]{"DiscordCanary"}),
            ("dev-vscode-insiders-cache",CleanupProfile.Developer,CleanupGroups.Development,new[]{"Code - Insiders"})
        };
        foreach(var (id,profile,group,procs) in waveURules){
            var rule=CleanupCatalog.Rules.SingleOrDefault(r=>r.Id==id);
            check(rule!=null&&rule.Profile==profile&&rule.Group==group&&!rule.DefaultChecked&&
                  rule.BlockingProcesses.SequenceEqual(procs)&&
                  rule.Targets.All(t=>t.RelativePath.EndsWith(@"\Cache",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\CachedData",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\Code Cache",StringComparison.OrdinalIgnoreCase)||
                                      t.RelativePath.EndsWith(@"\GPUCache",StringComparison.OrdinalIgnoreCase)),
                $"CleanupCatalog contains safe cache-only rule {id}");
        }

        // Expanded 2026 system, media, game & developer cache rules
        var expandedIds=new[]{
            "windows-wer-reports","user-temp-logs","windows-inet-cache",
            "media-blender-cache","media-capcut-cache","game-roblox-cache","game-riot-cache",
            "app-zoom-cache","app-viber-cache",
            "dev-maven-cache","dev-playwright-cache","dev-deno-cache","dev-flutter-pub-cache",
            "dev-conda-pkgs-cache","dev-sccache-cache","dev-composer-cache"
        };
        check(expandedIds.All(id=>CleanupCatalog.Rules.Any(r=>r.Id==id&&!r.DefaultChecked&&r.Targets.Length>0)),
            "CleanupCatalog includes all 16 expanded safe opt-in system, media and dev cache rules");
        check(CleanupCatalog.Rules.Select(r=>r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()==CleanupCatalog.Rules.Length,
            "CleanupCatalog rule IDs remain strictly unique");
    }

    internal static void TestAiRadarTwo(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var home=Directory.CreateDirectory(Path.Combine(sandbox,"ai2-home")).FullName;
        var local=Directory.CreateDirectory(Path.Combine(sandbox,"ai2-local")).FullName;
        var roaming=Directory.CreateDirectory(Path.Combine(sandbox,"ai2-roaming")).FullName;

        // 1. ComfyUI: models + extra_model_paths.yaml + protected output + separate temp
        var comfy=Directory.CreateDirectory(Path.Combine(home,"ComfyUI")).FullName;
        var comfyModels=Directory.CreateDirectory(Path.Combine(comfy,"models","checkpoints")).FullName;
        var comfyOutput=Directory.CreateDirectory(Path.Combine(comfy,"output")).FullName;
        var comfyTemp=Directory.CreateDirectory(Path.Combine(comfy,"temp")).FullName;
        var comfyExtra=Directory.CreateDirectory(Path.Combine(sandbox,"comfy-extra","loras")).FullName;

        File.WriteAllBytes(Path.Combine(comfyModels,"sdxl.safetensors"),Enumerable.Repeat((byte)0x11,2048).ToArray());
        File.WriteAllBytes(Path.Combine(comfyExtra,"style.safetensors"),Enumerable.Repeat((byte)0x22,2048).ToArray());
        File.WriteAllBytes(Path.Combine(comfyOutput,"user-render.safetensors"),Enumerable.Repeat((byte)0x33,2048).ToArray());
        File.WriteAllBytes(Path.Combine(comfyTemp,"preview.tmp"),new byte[512]);
        File.WriteAllText(Path.Combine(comfy,"extra_model_paths.yaml"),$"""
            comfyui:
              base_path: {Path.Combine(sandbox,"comfy-extra")}
              loras: loras
            """);

        // 2. Jan & LM Studio: true cross-ecosystem duplicate (same bytes, different physical files)
        var janDir=Directory.CreateDirectory(Path.Combine(home,"jan","models")).FullName;
        var lmDir=Directory.CreateDirectory(Path.Combine(home,".lmstudio","models")).FullName;
        var sharedWeights=Enumerable.Range(0,4096).Select(i=>(byte)(i%251)).ToArray();
        File.WriteAllBytes(Path.Combine(janDir,"llama3-q4.gguf"),sharedWeights);
        File.WriteAllBytes(Path.Combine(lmDir,"llama3-q4-copy.gguf"),sharedWeights);

        // 3. Same filename & same size, DIFFERENT content -> NOT a duplicate!
        var koboldDir=Directory.CreateDirectory(Path.Combine(sandbox,"koboldcpp-models")).FullName;
        var genericDir=Directory.CreateDirectory(Path.Combine(home,"models")).FullName;
        File.WriteAllBytes(Path.Combine(koboldDir,"same-name.gguf"),Enumerable.Repeat((byte)0xAA,3072).ToArray());
        File.WriteAllBytes(Path.Combine(genericDir,"same-name.gguf"),Enumerable.Repeat((byte)0xBB,3072).ToArray());

        // 4. Hard link across Jan and LM Studio -> NOT an independent duplicate!
        var hlOriginal=Path.Combine(janDir,"hardlinked.gguf");
        var hlAlias=Path.Combine(lmDir,"hardlinked-alias.gguf");
        File.WriteAllBytes(hlOriginal,Enumerable.Range(0,5120).Select(i=>(byte)((i*7)%251)).ToArray());
        bool hlCreated=HardLinkTestHelper.TryCreate(hlAlias,hlOriginal);
        check(hlCreated,"AI Radar 2.0 NTFS hard link fixture created");

        // 5. vLLM Windows cache
        var vllmCache=Directory.CreateDirectory(Path.Combine(sandbox,"vllm-cache")).FullName;
        File.WriteAllBytes(Path.Combine(vllmCache,"kernel.bin"),new byte[768]);

        var scan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=home,
            LocalAppData=local,
            AppData=roaming,
            VllmCacheRootEnv=vllmCache,
            CustomFolders=[koboldDir],
            MinModelBytes=1024,
            IncludeDefaultCaches=false,
            ActiveProcessProvider=()=>[]
        },default);

        // ComfyUI assertions
        check(scan.Items.Any(i=>i.Platform=="ComfyUI"&&i.Name=="sdxl.safetensors"),"AI Radar 2.0 ComfyUI models");
        check(scan.Items.Any(i=>i.Platform=="ComfyUI"&&i.Name=="style.safetensors"),"AI Radar 2.0 ComfyUI extra_model_paths.yaml");
        check(scan.Items.Any(i=>i.Platform=="ComfyUI"&&i.Kind=="cache"&&i.Format=="comfy-temp"),"AI Radar 2.0 ComfyUI temp separate");
        check(!scan.Items.Any(i=>i.Path.Contains("user-render.safetensors",StringComparison.OrdinalIgnoreCase)),"AI Radar 2.0 ComfyUI output excluded");
        check(AiRadar.IsProtectedComfyOutput(Path.Combine(comfyOutput,"user-render.safetensors")),"AI Radar 2.0 ComfyUI output guard");

        // Jan, KoboldCpp, vLLM assertions
        check(scan.Items.Any(i=>i.Platform=="Jan"),"AI Radar 2.0 Jan models");
        check(scan.Items.Any(i=>i.Platform=="KoboldCpp"&&i.Name=="same-name.gguf"),"AI Radar 2.0 KoboldCpp custom GGUF");
        check(scan.Items.Any(i=>i.Platform=="vLLM"&&i.Kind=="cache"),"AI Radar 2.0 vLLM cache");

        // Cross-ecosystem duplicate vs same-name-different-bytes vs hard-link
        var trueDups=scan.Items.Where(i=>i.DuplicateGroup!=null).ToArray();
        check(trueDups.Length==2&&trueDups.All(i=>i.CrossEcosystemDuplicate)&&scan.CrossEcosystemDuplicateGroups==1&&scan.DuplicateBytes==4096,
            "AI Radar 2.0 cross-ecosystem duplicate confirmed");
        check(scan.Items.Where(i=>i.Name=="same-name.gguf").All(i=>i.DuplicateGroup==null),
            "AI Radar 2.0 same filename + same size + different content NOT duplicate");
        check(scan.Items.Count(i=>i.Name.StartsWith("hardlinked"))==2&&scan.Items.Where(i=>i.Name.StartsWith("hardlinked")).All(i=>i.DuplicateGroup==null&&i.Reviewable&&i.Linked),
            "AI Radar 2.0 hard link NOT counted as independent duplicate and remains deletable");
        // LogicalBytes includes both hardlink entries (5120*2), TotalBytes counts physical file once (LogicalBytes - TotalBytes == 5120)
        check(scan.LogicalBytes-scan.TotalBytes==5120,"AI Radar 2.0 unique data deduplicates hard link bytes");

        // ComfyUI output blocked even if manually passed to QuarantineSelected
        var rules=new Exclusions(Directory.CreateDirectory(Path.Combine(sandbox,"ai2-rules")).FullName,home);
        var vault=new QuarantineStore(Path.Combine(sandbox,"ai2-vault"));
        var outputItem=new AiRadarItem{
            Platform="ComfyUI",Kind="model",Name="user-render.safetensors",
            Path=Path.Combine(comfyOutput,"user-render.safetensors"),SizeBytes=2048,UniqueBytes=2048,
            Expected=FileGuard.Capture(Path.Combine(comfyOutput,"user-render.safetensors"))
        };
        reject(()=>AiRadar.QuarantineSelected([outputItem],rules,vault,default,()=>[]),"AI Radar 2.0 blocks ComfyUI output quarantine");
    }

    internal static Cli.Inputs CliInputs(string sandbox){
        var home=Directory.CreateDirectory(Path.Combine(sandbox,"cli-"+Guid.NewGuid().ToString("N"))).FullName;
        return new(home,Directory.CreateDirectory(Path.Combine(home,"Local")).FullName,
            Directory.CreateDirectory(Path.Combine(home,"Roaming")).FullName,
            ()=>new {cpu=12,ram=1234,total=4096,disks=Array.Empty<object>()},
            (privacy,json)=>ReportExporter.Render(privacy,json,[new SpaceSample{Date=DateTime.Today,Free=777}],new(),
                new(){["Startup"]=[new("fixture app","enabled")]}));
    }

    static void TestReadOnlyCli(string sandbox,Action<bool,string> check){
        var inputs=CliInputs(sandbox);
        var stdout=Console.Out;
        string RunCli(string[] args,out int code){
            using var sw=new StringWriter();
            try{Console.SetOut(sw);code=Cli.Run(args,inputs:inputs);}
            finally{Console.SetOut(stdout);}
            return sw.ToString();
        }

        // 1. --scan-json with --privacy
        var scanOut=RunCli(["--scan-json","--profile","Basic","--privacy"],out int scanCode);
        using(var doc=JsonDocument.Parse(scanOut)){
            var root=doc.RootElement;
            check(scanCode==0&&root.GetProperty("schemaVersion").GetInt32()==2&&
                root.GetProperty("mode").GetString()=="scan"&&
                root.GetProperty("privacy").GetBoolean(),"CLI --scan-json schema v2");
            check(!scanOut.Contains(Path.GetFileName(inputs.Home),StringComparison.OrdinalIgnoreCase),
                "CLI --scan-json privacy filter");
            var categories=root.GetProperty("categories").EnumerateArray().ToArray();
            check(categories.Length>0&&categories.All(c=>c.GetProperty("id").GetString() is {Length:>0}&&
                c.GetProperty("name").GetString() is {Length:>0}&&c.GetProperty("name").GetString()!="••••"&&c.GetProperty("name").GetString()!="[private]"),
                "CLI --scan-json --privacy preserves category IDs and labels");
        }

        // 2. --report --format json --privacy --output <file> (FileGuard create-new)
        var outJson=Path.Combine(sandbox,"cli-report.json");
        RunCli(["--report","--format","json","--privacy","--output",outJson],out int repJsonCode);
        check(repJsonCode==0&&File.Exists(outJson),"CLI --report json to FileGuard file");
        string repJsonText=File.ReadAllText(outJson);
        using(var doc=JsonDocument.Parse(repJsonText)){
            check(doc.RootElement.GetProperty("schemaVersion").GetInt32()==2&&
                doc.RootElement.GetProperty("privacy").GetBoolean()&&doc.RootElement.GetProperty("days")[0].GetProperty("free").GetInt64()==777&&!doc.RootElement.ToString().Contains("fixture app"),"CLI --report json schema v2 & privacy");
        }
        // Refuses overwrite of existing file
        RunCli(["--report","--format","json","--output",outJson,"--silent"],out int overwriteCode);
        check(overwriteCode==1,"CLI --output refuses overwriting existing file");

        // 3. --report --format html --privacy --output <file>
        var outHtml=Path.Combine(sandbox,"cli-report.html");
        RunCli(["--report","--format","html","--privacy","--output",outHtml],out int repHtmlCode);
        string htmlText=File.ReadAllText(outHtml);
        check(repHtmlCode==0&&htmlText.Contains("<!doctype html>")&&htmlText.Contains("<svg"),"CLI --report html");

        // 4. Invalid args rejected with exit code 2
        RunCli(["--report","--format","xml"],out int badFmt);
        RunCli(["--scan-json","--report"],out int conflict);
        check(badFmt==2&&conflict==2,"CLI rejects invalid arguments");
    }

    static void TestParallelScanners(string sandbox,Action<bool,string> check){
        // 1. DeveloperStorageInspector parallel scan determinism across 6 caches + tie-breaker
        var pDevHome=Directory.CreateDirectory(Path.Combine(sandbox,"par-dev-home")).FullName;
        var pDevLocal=Directory.CreateDirectory(Path.Combine(sandbox,"par-dev-local")).FullName;
        var pDevApp=Directory.CreateDirectory(Path.Combine(sandbox,"par-dev-app")).FullName;
        void PutBytes(string dir,string file,int len){
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir,file),new byte[len]);
        }
        PutBytes(Path.Combine(pDevLocal,"uv","cache"),"a.bin",1000);
        PutBytes(Path.Combine(pDevLocal,"pip","cache"),"b.bin",2000);
        PutBytes(Path.Combine(pDevLocal,"npm-cache"),"c.bin",2000);
        PutBytes(Path.Combine(pDevLocal,"pnpm","store"),"d.bin",3000);
        PutBytes(Path.Combine(pDevLocal,"deno"),"e.bin",4000);
        PutBytes(Path.Combine(pDevLocal,"zig"),"f.bin",5000);
        var devOpts=new DeveloperStorageOptions{
            UserProfile=pDevHome,LocalAppData=pDevLocal,AppData=pDevApp,IncludeRegistryWsl=false
        };
        var devRun1=DeveloperStorageInspector.Inspect(devOpts,default).GetAwaiter().GetResult();
        var devRun2=DeveloperStorageInspector.Inspect(devOpts,default).GetAwaiter().GetResult();
        check(devRun1.Items.Count==6&&devRun1.TotalCacheBytes==17000&&
            devRun1.Items.Select(i=>i.Path).SequenceEqual(devRun2.Items.Select(i=>i.Path))&&
            devRun1.Items[0].Platform=="Zig"&&devRun1.Items[^1].Platform=="uv",
            "Parallel DeveloperStorageInspector is accurate and deterministic");

        // 2. GameLibrary parallel Steam batch measurement across 4 games
        var pSteam=Directory.CreateDirectory(Path.Combine(sandbox,"par-steam")).FullName;
        var pApps=Directory.CreateDirectory(Path.Combine(pSteam,"steamapps")).FullName;
        var pCommon=Directory.CreateDirectory(Path.Combine(pApps,"common")).FullName;
        for(int g=1;g<=4;g++){
            string appId=(1000+g).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string gDir=Directory.CreateDirectory(Path.Combine(pCommon,"Game"+g)).FullName;
            File.WriteAllBytes(Path.Combine(gDir,"pak.bin"),new byte[g*1024]);
            PutBytes(Path.Combine(pApps,"workshop","content",appId),"mod.bin",g*100);
            File.WriteAllText(Path.Combine(pApps,$"appmanifest_{appId}.acf"),
                $"\"AppState\"\n{{\n\"appid\" \"{appId}\"\n\"name\" \"Game {g}\"\n\"installdir\" \"Game{g}\"\n\"lastplayed\" \"{100+g}\"\n}}\n");
        }
        var pLib=new GameLibrary();
        pLib.Steam(pSteam.Replace('\\','/'));
        pLib.Detect();
        check(!pLib.Findings.Any(f=>f.category.Contains("Workshop",StringComparison.Ordinal)),
            "Steam Workshop paths are counted once with forward slash library roots");
        check(pLib.Games.Count==4&&
            pLib.Games.Sum(x=>x.bytes)==(1+2+3+4)*1024&&
            pLib.Games.Sum(x=>x.workshop)==(1+2+3+4)*100&&
            pLib.skipped==0,
            "Parallel GameLibrary Steam batch measures sizes & workshop accurately");

        // 2b. Steam localconfig.vdf LastPlayed fallback (when appmanifest lacks or zeroes LastPlayed)
        var lcSteam=Directory.CreateDirectory(Path.Combine(sandbox,"steam-localconfig")).FullName;
        var lcApps=Directory.CreateDirectory(Path.Combine(lcSteam,"steamapps")).FullName;
        var lcGameA=Directory.CreateDirectory(Path.Combine(lcApps,"common","FallbackGame")).FullName;
        var lcGameB=Directory.CreateDirectory(Path.Combine(lcApps,"common","AcfNewerGame")).FullName;
        File.WriteAllBytes(Path.Combine(lcGameA,"a.bin"),new byte[512]);
        File.WriteAllBytes(Path.Combine(lcGameB,"b.bin"),new byte[512]);
        File.WriteAllText(Path.Combine(lcApps,"appmanifest_570.acf"),
            "\"AppState\"\n{\n\"appid\" \"570\"\n\"name\" \"FallbackGame\"\n\"installdir\" \"FallbackGame\"\n\"LastPlayed\" \"0\"\n}\n");
        File.WriteAllText(Path.Combine(lcApps,"appmanifest_730.acf"),
            "\"AppState\"\n{\n\"appid\" \"730\"\n\"name\" \"AcfNewerGame\"\n\"installdir\" \"AcfNewerGame\"\n\"LastPlayed\" \"1710000000\"\n}\n");
        var u1Cfg=Directory.CreateDirectory(Path.Combine(lcSteam,"userdata","11111","config")).FullName;
        var u2Cfg=Directory.CreateDirectory(Path.Combine(lcSteam,"userdata","22222","config")).FullName;
        File.WriteAllText(Path.Combine(u1Cfg,"localconfig.vdf"),
            "\"UserLocalConfigStore\"\n{\n\"Software\"\n{\n\"Valve\"\n{\n\"Steam\"\n{\n\"apps\"\n{\n\"570\"\n{\n\"LastPlayed\" \"1700000100\"\n}\n\"730\"\n{\n\"LastPlayed\" \"1705000000\"\n}\n}\n}\n}\n}\n}\n");
        File.WriteAllText(Path.Combine(u2Cfg,"localconfig.vdf"),
            "\"UserLocalConfigStore\"\n{\n\"Software\"\n{\n\"Valve\"\n{\n\"Steam\"\n{\n\"apps\"\n{\n\"570\"\n{\n\"LastPlayed\" \"1708000200\"\n}\n}\n}\n}\n}\n}\n");
        var lcLib=new GameLibrary();
        lcLib.Steam(lcSteam);
        var fbGame=lcLib.Games.Single(g=>g.name=="FallbackGame");
        var acfGame=lcLib.Games.Single(g=>g.name=="AcfNewerGame");
        check(fbGame.played==DateTimeOffset.FromUnixTimeSeconds(1708000200)&&
            acfGame.played==DateTimeOffset.FromUnixTimeSeconds(1710000000),
            "Steam localconfig.vdf recovers missing/zero LastPlayed using max timestamp across accounts");

        // 2c. CleanupCore.Scan determinate onStep progress callback
        var stepRoot=Directory.CreateDirectory(Path.Combine(sandbox,"cleanup-step-progress")).FullName;
        var stepLocal=Directory.CreateDirectory(Path.Combine(stepRoot,"local")).FullName;
        var stepRoaming=Directory.CreateDirectory(Path.Combine(stepRoot,"roaming")).FullName;
        var stepTemp=Directory.CreateDirectory(Path.Combine(stepLocal,"Temp")).FullName;
        var stepTempFile=Path.Combine(stepTemp,"a.tmp");
        File.WriteAllBytes(stepTempFile,new byte[2048]);
        var oldUtc=DateTime.UtcNow.AddDays(-30);
        File.SetCreationTimeUtc(stepTempFile,oldUtc);
        File.SetLastWriteTimeUtc(stepTempFile,oldUtc);
        var steps=new System.Collections.Generic.List<(int Done,int Total,long Bytes,string Id)>();
        var stepEngine=new CleanupCore(stepLocal,stepRoaming,userProfile:stepRoot);
        var stepPlans=stepEngine.Scan(_=>false,System.Threading.CancellationToken.None,ignoreProcesses:true,
            onStep:(d,tot,b,id)=>steps.Add((d,tot,b,id)));
        check(stepPlans.Length>0&&steps.Count==stepPlans.Length+1&&
            steps[0].Done==0&&steps[0].Total==stepPlans.Length&&
            steps[^1].Done==stepPlans.Length&&steps[^1].Bytes>=2048,
            "CleanupCore.Scan reports determinate 0..total step counts and cumulative bytes");

        string offlineMod=Path.Combine(pApps,"workshop","content","1001","mod.bin");
        File.SetAttributes(offlineMod,FileAttributes.Offline);
        try{
            var partialLibrary=new GameLibrary();
            partialLibrary.Steam(pSteam);
            check(partialLibrary.Games.Single(g=>g.name=="Game 1") is {partial:true,workshop:0}&&
                partialLibrary.Games.Count(g=>g.partial)==1&&partialLibrary.skipped==1,
                "Offline Workshop content marks only its own game as partial");
        }finally{File.SetAttributes(offlineMod,FileAttributes.Normal);}

        // 3. StartupManager parallel publisher pre-warming (>= 4 unique exe files)
        var pStartup=Directory.CreateDirectory(Path.Combine(sandbox,"par-startup")).FullName;
        for(int s=1;s<=5;s++)File.WriteAllBytes(Path.Combine(pStartup,$"App{s}.exe"),new byte[64]);
        var sm=new StartupManager([new StartupSourceConfig{
            Hive=Microsoft.Win32.RegistryHive.CurrentUser,
            View=Microsoft.Win32.RegistryView.Default,
            ApprovedSubKey="",
            ApprovedView=Microsoft.Win32.RegistryView.Default,
            FolderPath=pStartup,
            Source=StartupSource.UserStartupFolder,
            RequiresAdmin=false
        }],()=>false);
        var loaded=sm.LoadAll();
        check(loaded.Length==5&&loaded.Select(x=>x.Name).SequenceEqual(["App1","App2","App3","App4","App5"]),
            "Parallel StartupManager LoadAll preserves deterministic order for >=4 executables");
    }
}
