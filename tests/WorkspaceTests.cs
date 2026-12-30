using System;
using System.IO;
using CleanupStudio;
internal static class WorkspaceTests {
    internal static void Run(string root,Action<bool,string> check,Action<Action,string> reject){
        var boot=new Shell.BootEntry("1","Demo","HkcuRun","ABC",true);
        check(Shell.BootDiff([boot],[boot]).Length==0&&Shell.BootDiff([boot],[boot with {Digest="D"}]).Length==1&&
            Shell.BootDiff([boot],[boot with {Key="2"}]).Length==2,"Startup snapshot addition, removal and command change");
        check(ProjectGit.Describe(new(){Output=" M file"},new(){Output=""})=="dirty-local"&&
            ProjectGit.Describe(new(){TimedOut=true},new())=="unknown","Git warnings never report timeout as clean");
        check(ProjectGit.PassiveConfig(new(){Output="core.bare\0remote.origin.url\0"})&&
            !ProjectGit.PassiveConfig(new(){Output="filter.lfs.process\0"})&&
            !ProjectGit.PassiveConfig(new(){Output="includeIf.onbranch:main.path\0"})&&
            !ProjectGit.PassiveConfig(new(){Output="",Truncated=true}),"Git status refuses external filters and indirect config");
        var timeline=new System.Collections.Generic.Dictionary<string,Shell.BootEntry[]>();
        for(int i=0;i<15;i++)timeline.Add(i.ToString("D2"),[boot]);
        Shell.Rotate(timeline,"00");
        check(timeline.Count==12&&timeline.ContainsKey("!00")&&!timeline.ContainsKey("01"),"Pinned startup baseline survives rotation");
        check(ProjectGit.IgnoredOutput(new(){Output=""},new())&&!ProjectGit.IgnoredOutput(new(){Output="dist/main.js"},new())&&
            !ProjectGit.IgnoredOutput(new(){Output=""},new(){ExitCode=1}),"Outputs require both ignored and untracked evidence");
        var project=Directory.CreateDirectory(Path.Combine(root,"git-fixture")).FullName;
        var manifest=Path.Combine(project,"package.json");
        File.WriteAllText(manifest,"{}");
        check(!ProjectGit.BuildScript(project),"Package without a build command stays protected");
        File.WriteAllText(manifest,"""{"scripts":{"build":"vite build"}}""");
        check(ProjectGit.BuildScript(project),"Project build command found without executing it");
        var app=new InstalledAppEntry{DisplayName="ExampleTool",Publisher="ExampleVendor",Scope="HKCU",InstallLocation=@"C:\Demo\ExampleTool"};
        var remnant=Shell.Candidate(app);
        bool removed=false;
        var reg=Path.Combine(root,"fixture.reg");
        Shell.BackupValue(remnant,reg,()=>true,()=>removed=true);
        check(removed&&File.ReadAllText(reg).Contains(@"C:\\Demo\\ExampleTool"),"Verified UTF16 registry backup precedes removal");
        app.Publisher="Microsoft Corporation";
        check(Shell.Candidate(app)==null,"Shared publisher registry branch blocked");
        var bytes=File.ReadAllBytes(reg);
        var sha=Shell.HashReg(bytes);
        check(Shell.ParseBackup(bytes,sha)==remnant,"Registry syntax and checksum round trip");
        bytes[4]^=1;
        reject(()=>Shell.ParseBackup(bytes,sha),"Tampered backup rejected");
        reject(()=>Shell.ParseBackup(bytes,Shell.HashReg(bytes)),"Rehashed malformed registry header rejected");
        int reads=0;
        reject(()=>Shell.BackupValue(remnant,Path.Combine(root,"stale.reg"),()=>++reads==1,()=>throw new Exception()),"Changed registry value retained");
        app.Publisher=@"X]\bad";
        check(Shell.Candidate(app)==null,"Reject registry path injection");
        var src=Path.Combine(root,"модель 🧪.gguf");
        File.WriteAllBytes(src,new byte[300000]);
        var fileInfo=FileGuard.Capture(src);
        var dest=Directory.CreateDirectory(Path.Combine(root,"verified-copy")).FullName;
        reject(()=>Shell.VerifiedCopy(fileInfo,dest,1,default,[]),"Insufficient space blocks model copy");
        var model=new AiRadarItem{Platform="Local",Path=src,Kind="model",Expected=fileInfo,SizeBytes=fileInfo.Length};
        check(Shell.Transferable(model),"Standalone GGUF eligible for verified copy");
        model.Linked=true;
        check(!Shell.Transferable(model),"Linked model retained");
        model.Linked=false;model.Platform="Ollama";
        check(!Shell.Transferable(model),"Ollama files retained");
        try{Shell.VerifiedCopy(fileInfo,dest,300000,new System.Threading.CancellationToken(true),[]);throw new Exception();}
        catch(OperationCanceledException){check(Directory.GetFiles(dest).Length==0&&File.Exists(src),"Cancelled copy removes temporary file only");}
        var hash=Shell.VerifiedCopy(fileInfo,dest,300000,default,[]);
        check(File.Exists(src)&&Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(dest,Path.GetFileName(src)))))==hash,"Stream copy verified without removing source");
        reject(()=>Shell.VerifiedCopy(fileInfo,dest,300000,default,[]),"Existing model never overwritten");
        var shard=Path.Combine(root,"part-01.gguf");
        File.WriteAllBytes(shard,[1,2,3]);
        reject(()=>Shell.VerifiedSet([FileGuard.Capture(shard),fileInfo],dest,500000,default,[],null),"Shard collision aborts group");
        check(Directory.GetFiles(dest).Length==1&&File.Exists(shard),"Already published shard rolled back on collision");
        // AI directory junction relocation + durable rollback journal + Ollama blob graph summary
        var hfModel=Directory.CreateDirectory(Path.Combine(root,"models--demo--tiny")).FullName;
        Directory.CreateDirectory(Path.Combine(hfModel,"snapshots","rev1"));
        File.WriteAllBytes(Path.Combine(hfModel,"snapshots","rev1","model.safetensors"),[9,8,7,6,5,4,3,2]);
        File.WriteAllText(Path.Combine(hfModel,"snapshots","rev1","config.json"),"""{"arch":"llama"}""");
        var relocTargetParent=Directory.CreateDirectory(Path.Combine(root,"reloc-drive")).FullName;
        var relocJournal=new HistoryFile<Shell.RelocationEntry>(Path.Combine(root,"reloc-journal"),"ai-relocations.json");
        var hfItem=new AiRadarItem{Platform="HuggingFace",Path=hfModel,Kind="model",Name="demo/tiny",IsDirectory=true,SizeBytes=24};
        check(Shell.Relocatable(hfItem),"HF directory model eligible for NTFS junction relocation");
        var (relocId,relocEntry)=Shell.RelocateDirectory(hfModel,relocTargetParent,"HuggingFace","demo/tiny",1_000_000,true,relocJournal,default,[]);
        check(FileGuard.TryReadJunctionTarget(hfModel,out var jTarget)&&
            string.Equals(jTarget.TrimEnd('\\'),relocEntry.TargetPath.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)&&
            File.ReadAllBytes(Path.Combine(hfModel,"snapshots","rev1","model.safetensors")).Length==8&&
            relocJournal.Load().ContainsKey(relocId),"Verified directory relocation creates NTFS junction and journal entry");
        check(Shell.VerifyDirectoryManifest(relocEntry.TargetPath,relocEntry.ManifestSha256,2,default),"Relocated manifest SHA-256 passes");
        File.WriteAllText(Path.Combine(relocEntry.TargetPath,"snapshots","rev1","config.json"),"""{"arch":"tampered"}""");
        check(Shell.RollbackRelocation(relocId,relocJournal,default,[])=="conflict","Tampered target aborts rollback safely");
        File.WriteAllText(Path.Combine(relocEntry.TargetPath,"snapshots","rev1","config.json"),"""{"arch":"llama"}""");
        check(Shell.RollbackRelocation(relocId,relocJournal,default,[])=="ok"&&
            !FileGuard.TryReadJunctionTarget(hfModel,out _)&&
            File.Exists(Path.Combine(hfModel,"snapshots","rev1","model.safetensors"))&&
            !relocJournal.Load().ContainsKey(relocId),"Emergency rollback restores real directory and clears journal");
        var ollamaA=new AiRadarItem{Platform="Ollama",Kind="model",Name="m1",Path="m1",SizeBytes=1000,LogicalBytesOverride=1000};
        var ollamaB=new AiRadarItem{Platform="Ollama",Kind="model",Name="m2",Path="m2",SizeBytes=1000,LogicalBytesOverride=1000};
        var phys=new System.Collections.Generic.Dictionary<string,PhysicalBlobEntry>{
            ["shared-1"]=new(){Bytes=800,Links=1,FirstRef=ollamaA.Id},
            ["uniq-a"]=new(){Bytes=200,Links=1,FirstRef=ollamaA.Id},
            ["uniq-b"]=new(){Bytes=200,Links=1,FirstRef=ollamaB.Id}
        };
        phys["shared-1"].AddRef(ollamaB.Id);
        var blobSummary=AiBlobGraph.Build([ollamaA,ollamaB],phys).Summarize();
        check(blobSummary.TotalBlobs==3&&blobSummary.SharedBlobs==1&&blobSummary.DedupSavedBytes==800,"Ollama blob graph summarizes shared deduplication savings");
        var inventory=Shell.CheckEnvironment(new(2,["Vendor.Tool"],[],[],[new("*.tmp",31,true)],[[],[],[],[]],["dev"]));
        reject(()=>Shell.CheckEnvironment(inventory with {Packages=[@"C:\User\private"]}),"Environment rejects paths");
        reject(()=>Shell.CheckEnvironment(inventory with {Rules=[new("*.*",1,true)]}),"Environment rejects unsafe broad masks");
        check(Shell.PackageState("Vendor.Tool",true,[new("vendor.tool","2","winget")],[new("Vendor.Tool","1","winget")])=="Conflict"&&
            Shell.PackageState("Vendor.Tool",false,[],[])=="Missing locally","Import preview detects pin conflicts without installing");
        var script=Shell.MigrationScript(["Vendor.Tool"]);
        check(script.Contains("Read-Host")&&script.Contains("--exact")&&!script.Contains("EncodedCommand"),"Migration script confirms each exact ID");
        File.WriteAllText(Path.Combine(root,"migration-test.ps1"),script);
        reject(()=>Shell.MigrationScript(["a';cmd"]), "Migration rejects command injection");
        var legacy=System.Text.Json.JsonSerializer.Serialize(inventory).Replace("\"SchemaVersion\":2","\"Schema\":1",StringComparison.Ordinal);
        using(var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(legacy)))
            check(Shell.ReadProfile(input,Rpc.Options).SchemaVersion==2,"Legacy profile migrates to schema 2");
        var dir=Directory.CreateDirectory(Path.Combine(root,"rules-demo")).FullName;
        var f=new Shell.Filter("demo",dir,"*.tmp",30,true);
        var now=DateTime.UtcNow;
        foreach(var name in new[]{"old.TMP","recent.tmp","keep.txt"}){
            var file=Path.Combine(dir,name);
            File.WriteAllBytes(file,[1,2]);
            File.SetLastWriteTimeUtc(file,now.AddDays(name=="recent.tmp"?-1:-31));
        }
        var preview=Shell.PreviewFilter(f,now,default,[]);
        check(preview.Count==1&&preview.Bytes==2&&Directory.GetFiles(dir).Length==3,"Dry run checks age and mask without deletion");
        reject(()=>Shell.ValidateFilter(f with {Depth=9}),"Depth capped at eight");
        var nested=Directory.CreateDirectory(Path.Combine(dir,"sub")).FullName;
        var extra=Path.Combine(nested,"nested.tmp");
        File.WriteAllText(extra,"saved");
        File.SetLastWriteTimeUtc(extra,now.AddDays(-40));
        var deep=Shell.PreviewFilter(f with {Depth=1},now,default,[]);
        check(deep.Count==2&&Shell.PreviewFilter(f,now,default,[]).Count==1,"Rule recursion is opt-in");
        var prevLocal=ProtectedPaths.LocalAppDataProvider;
        var prevWsl=ProtectedPaths.LxssBasePathsProvider;
        try{
            ProtectedPaths.LocalAppDataProvider=()=>Path.Combine(root,"synthetic-appdata");
            ProtectedPaths.LxssBasePathsProvider=()=>[];
            var store=new QuarantineStore(Path.Combine(root,"rule-vault"));
            File.WriteAllText(Path.Combine(dir,"old.TMP"),"changed after preview");
            check(Shell.MoveFilter(deep,store,_=>false,default,[])==1&&!File.Exists(extra),"Rule vault excludes stale candidates");
            store.RestoreEntry(store.ListEntries()[0].Id,default);
            check(File.ReadAllText(extra)=="saved","Rule quarantine round trip");
        }finally{ProtectedPaths.LocalAppDataProvider=prevLocal;ProtectedPaths.LxssBasePathsProvider=prevWsl;}
        reject(()=>Shell.ValidateFilter(f with {Mask="../*"}),"Reject traversal glob");
        reject(()=>Shell.PreviewFilter(f with {Enabled=false},now,default,[]),"Disabled filter cannot run");
        reject(()=>Shell.ValidateFolder(dir,[dir]),"Protected root rejected");
    }
}
