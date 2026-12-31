using System;
using System.IO;
using System.Linq;
using CleanupStudio;
internal static class WorkspaceTests {
    internal static void Run(string root,Action<bool,string> check,Action<Action,string> reject){
        var boot=new Shell.BootEntry("1","Demo","HkcuRun","ABC",true);
        check(Shell.BootDiff([boot],[boot]).Length==0&&Shell.BootDiff([boot],[boot with {Digest="D"}]).Length==1&&
            Shell.BootDiff([boot],[boot with {Key="2"}]).Length==2,"Startup snapshot addition, removal and command change");
        const string canary="=C:\\Users\\Private\\a|https://example.test/?token=hidden\u202e";
        var first="2027-01-01T10:00:00.0000000Z";
        var second="2027-01-01T11:00:00.0000000Z";
        var changes=Shell.BootDiff([boot],[boot with {Key="2",Name=canary}]);
        var chronological=Shell.BootTimeline(new(){[second]=[boot with {Key="2"}],["!"+first]=[boot]});
        RpcContractTests.Verify("BootHistory","Timeline",chronological[1]);
        check(chronological[0].pinned&&chronological[1] is {added:1,removed:1,changed:0},"Startup timeline orders pinned snapshots chronologically");
        foreach(bool markdown in new[]{false,true}){
            var report=Shell.ExportBootDiff(changes,markdown);
            check(!report.Contains("Private")&&!report.Contains("token=")&&!report.Contains('\u202e')&&report.Contains("New")&&report.Contains("Removed"),
                "Startup diff export omits names, paths, bidi and formula inputs");
        }
        var extension=LeftoverScanner.ClassifyShellNew(".demo",["Command"]);
        RpcContractTests.Verify("Hub","ShellNewRow",extension);
        check(LeftoverScanner.ClassifyShellNew(".lnk",["Command"])==null&&LeftoverScanner.ClassifyShellNew(".bad\u202E",["Command"])==null,
            "ShellNew inspection excludes built-in and bidi extension names");
        var profile=new Shell.EnvironmentData(2,["Git.Git"],[],[],[],[[],[],[],[]],[],new(){["Git.Git"]="2.49"});
        var difference=Shell.MigrationDiff(profile,["Git.Git","Example.NewTool"],new(){["Git.Git"]="2.50"});
        RpcContractTests.Verify("Environment","MigrationDifference",difference[0]);
        check(difference[0] is {id:"Git.Git",before:"2.49",after:"2.50"}&&difference[1] is {id:"Example.NewTool",before:null},
            "Migration profile distinguishes new packages from changed versions");
        check(Shell.MigrationDiff(profile with {Versions=null},["Git.Git"],new(){["Git.Git"]="2.50"}).Length==0,
            "Legacy migration profiles do not invent version changes");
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
        // Startup 2.0: read-only Chrome/Edge/Firefox browser extensions & reversible user scheduled task XML backup
        var chromeExt=Directory.CreateDirectory(Path.Combine(root,"chrome-ud","Default","Extensions","abcdef123456","1.2.0")).FullName;
        Directory.CreateDirectory(Path.Combine(chromeExt,"_locales","en"));
        File.WriteAllText(Path.Combine(chromeExt,"_locales","en","messages.json"),"""{"extName":{"message":"Safe Reader"}}""");
        File.WriteAllText(Path.Combine(chromeExt,"manifest.json"),"""{"name":"__MSG_extName__","version":"1.2.0"}""");
        var edgeExt=Directory.CreateDirectory(Path.Combine(root,"edge-ud","Profile 1","Extensions","edgeext999","2.0")).FullName;
        File.WriteAllText(Path.Combine(edgeExt,"manifest.json"),"""{"name":"Edge Helper","version":"2.0"}""");
        var ffProf=Directory.CreateDirectory(Path.Combine(root,"ff-profiles","default-release")).FullName;
        File.WriteAllText(Path.Combine(ffProf,"extensions.json"),"""{"addons":[{"type":3},{"type":"extension","id":"fixture","defaultLocale":{"name":"Fallback"},"locales":[{"locales":["en","ru","fr","de","cs","ja","zh","pt","es"],"name":"Localized"}],"userPermissions":{"origins":["<all_urls>"],"permissions":["clipboardRead"]},"foreignInstall":true,"signedState":0},{"id":"uBlock@raymondhill.net","type":"extension","active":true,"version":"1.60","location":"app-profile","defaultLocale":{"name":"uBlock Origin"}},{"id":"builtin@mozilla.org","type":"extension","active":true,"version":"1.0","location":"app-builtin","defaultLocale":{"name":"BuiltIn"}}]}""");
        var browserExts=StartupManager.ScanBrowserExtensions(Path.Combine(root,"chrome-ud"),Path.Combine(root,"edge-ud"),Path.Combine(root,"ff-profiles"));
        check(browserExts.Length==4&&browserExts.All(x=>x.Source==StartupSource.BrowserExtension&&!x.CanToggle)&&
            browserExts.Any(x=>x.Name=="Safe Reader"&&x.Publisher=="Chrome")&&
            browserExts.Any(x=>x.Name=="Edge Helper"&&x.Publisher=="Edge")&&
            browserExts.Any(x=>x.Name=="Localized"&&x.PermissionTags.Contains("all-sites")&&x.PermissionTags.Contains("clipboard")&&
                x.PermissionTags.Contains("sideloaded")&&x.SignatureStatus=="unsigned"&&!x.CanToggle)&&
            browserExts.Any(x=>x.Name=="uBlock Origin"&&x.Publisher=="Firefox"),
            "Read-only browser extension scanner resolves Chrome/Edge/Firefox metadata and skips built-ins");
        var userTaskXml=Path.Combine(root,"user-task.xml");
        File.WriteAllText(userTaskXml,"""<?xml version="1.0" encoding="UTF-8"?><Task version="1.2"><RegistrationInfo><Author>Demo</Author></RegistrationInfo><Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers><Principals><Principal><UserId>S-1-5-21-1000</UserId><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Settings><Enabled>true</Enabled></Settings><Actions><Exec><Command>C:\Demo\helper.exe</Command></Exec></Actions></Task>""");
        check(StartupManager.TryParseScheduledTaskXml(userTaskXml,@"\DemoUserTask",out var parsedUserTask,"S-1-5-21-1000","demo")&&
            parsedUserTask.IsUserTask&&parsedUserTask.CanToggle&&!parsedUserTask.RequiresAdmin,
            "User-owned LeastPrivilege scheduled task is safely toggleable");
        var sysTaskXml=Path.Combine(root,"sys-task.xml");
        File.WriteAllText(sysTaskXml,"""<?xml version="1.0" encoding="UTF-8"?><Task version="1.2"><Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers><Principals><Principal><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals><Settings><Enabled>true</Enabled></Settings><Actions><Exec><Command>C:\Demo\svc.exe</Command></Exec></Actions></Task>""");
        check(StartupManager.TryParseScheduledTaskXml(sysTaskXml,@"\SystemBootTask",out var parsedSysTask,"S-1-5-21-1000","demo")&&
            !parsedSysTask.IsUserTask&&!parsedSysTask.CanToggle,
            "SYSTEM/HighestAvailable scheduled task remains strictly read-only");
        bool taskState=true;
        var taskBackupDir=Path.Combine(root,"task-backups");
        var (bakFile,bakSha)=StartupManager.ToggleUserTaskCore(parsedUserTask,false,taskBackupDir,_=>File.ReadAllText(userTaskXml),(_,en)=>taskState=en,_=>taskState);
        check(!taskState&&!parsedUserTask.Enabled&&File.Exists(bakFile)&&bakSha.Length==64,
            "User scheduled task toggle saves verified SHA-256 XML backup before changing state");
        reject(()=>StartupManager.ToggleUserTaskCore(parsedSysTask,false,taskBackupDir,_=>"<Task/>",(_,_)=>{},null),"System task toggle rejected");
        check(ProjectGit.IgnoredOutput(new(){Output=""},new())&&!ProjectGit.IgnoredOutput(new(){Output="dist/main.js"},new())&&
            !ProjectGit.IgnoredOutput(new(){Output=""},new(){ExitCode=1}),"Outputs require both ignored and untracked evidence");
        var project=Directory.CreateDirectory(Path.Combine(root,"git-fixture")).FullName;
        var manifest=Path.Combine(project,"package.json");
        File.WriteAllText(manifest,"{}");
        check(!ProjectGit.BuildScript(project),"Package without a build command stays protected");
        File.WriteAllText(manifest,"""{"scripts":{"build":"vite build"}}""");
        check(ProjectGit.BuildScript(project),"Project build command found without executing it");
        // Dev Cockpit 2.0: Docker system df structured parser & env-aware package caches (pnpm/npm/uv/pip/cargo/nuget/gradle)
        var dockerSample="""
TYPE            TOTAL     ACTIVE    SIZE      RECLAIMABLE
Images          12        3         8.42GB    6.15GB (73%)
Containers      4         1         210MB     180MB (85%)
Local Volumes   5         2         1.5GB     512MB (34%)
Build Cache     48        0         4.25GiB   4.25GiB
""";
        var dfRows=DeveloperStorageInspector.ParseDockerDf(dockerSample);
        check(dfRows.Length==4&&dfRows[0].Type=="Images"&&dfRows[3].Type=="Build Cache"&&
            dfRows[3].ReclaimableBytes>4_500_000_000L&&dfRows[0].ReclaimableBytes==6_150_000_000L,
            "Docker system df parser extracts Images, Containers, Volumes and Build Cache reclaimable bytes");
        var devRoot=Directory.CreateDirectory(Path.Combine(root,"dev-caches-fixture")).FullName;
        var pnpmDir=Directory.CreateDirectory(Path.Combine(devRoot,"pnpm-store")).FullName;
        var uvDir=Directory.CreateDirectory(Path.Combine(devRoot,"uv-cache")).FullName;
        var pipDir=Directory.CreateDirectory(Path.Combine(devRoot,"pip-cache")).FullName;
        var npmDir=Directory.CreateDirectory(Path.Combine(devRoot,"npm-cache")).FullName;
        File.WriteAllBytes(Path.Combine(pnpmDir,"pkg.tgz"),new byte[512]);
        File.WriteAllBytes(Path.Combine(uvDir,"wheel.whl"),new byte[1024]);
        File.WriteAllBytes(Path.Combine(pipDir,"cache.bin"),new byte[256]);
        File.WriteAllBytes(Path.Combine(npmDir,"index.json"),new byte[128]);
        var devRes=DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{
            IncludeRegistryWsl=false,RunDockerDf=false,
            PnpmStoreDirEnv=pnpmDir,UvCacheDirEnv=uvDir,PipCacheDirEnv=pipDir,NpmCacheEnv=npmDir
        },default).GetAwaiter().GetResult();
        check(devRes.Items.Any(x=>x.Platform=="pnpm")&&devRes.Items.Any(x=>x.Platform=="uv")&&
            devRes.Items.Any(x=>x.Platform=="pip")&&devRes.Items.Any(x=>x.Platform=="npm")&&
            devRes.TotalCacheBytes==512+1024+256+128,
            "Dev Cockpit inspects env-configured pnpm, npm, uv and pip caches accurately");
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
        // Leftovers 2.0: Dead shortcuts (MS-SHLLINK), App Paths, Run keys, vendor anti-false-positive & .reg round-trip
        byte[] MakeLnk(string target,bool network=false,bool darwin=false){
            var pathBytes=System.Text.Encoding.Unicode.GetBytes(target+"\0");
            int headerSize=36;
            int infoSize=headerSize+pathBytes.Length;
            var buf=new byte[76+infoSize];
            BitConverter.TryWriteBytes(buf.AsSpan(0,4),0x4Cu);
            Array.Copy(new byte[]{0x01,0x14,0x02,0x00,0x00,0x00,0x00,0x00,0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46},0,buf,4,16);
            uint flags=0x02u|(darwin?0x1000u:0u);
            BitConverter.TryWriteBytes(buf.AsSpan(20,4),flags);
            BitConverter.TryWriteBytes(buf.AsSpan(76,4),infoSize);
            BitConverter.TryWriteBytes(buf.AsSpan(80,4),headerSize);
            BitConverter.TryWriteBytes(buf.AsSpan(84,4),network?0x02u:0x01u);
            BitConverter.TryWriteBytes(buf.AsSpan(76+28,4),headerSize);
            Array.Copy(pathBytes,0,buf,76+headerSize,pathBytes.Length);
            return buf;
        }
        var lnkDir=Directory.CreateDirectory(Path.Combine(root,"lnk-fixture")).FullName;
        File.WriteAllBytes(Path.Combine(lnkDir,"dead-tool.lnk"),MakeLnk(@"C:\MissingVendor\GhostTool\ghost.exe"));
        File.WriteAllBytes(Path.Combine(lnkDir,"net-tool.lnk"),MakeLnk(@"\\server\share\tool.exe",network:true));
        File.WriteAllBytes(Path.Combine(lnkDir,"msi-tool.lnk"),MakeLnk(@"C:\MissingVendor\MsiTool\app.exe",darwin:true));
        File.WriteAllBytes(Path.Combine(lnkDir,"vendor-protected.lnk"),MakeLnk(@"C:\Program Files\JetBrains\Toolbox\app.exe"));
        var deadLinks=LeftoverScanner.ScanDeadShortcuts(_=>false,default,[lnkDir],_=>false,_=>true);
        check(deadLinks.Length==1&&deadLinks[0].TargetPath==@"C:\MissingVendor\GhostTool\ghost.exe","Dead shortcut scanner filters network, MSI and protected vendor targets");
        check(LeftoverScanner.ScanDeadShortcuts(_=>false,default,[lnkDir],_=>false,_=>false).Length==0,"Unmounted/offline drive shortcuts never flagged as dead");
        var appPathRem=Shell.EvaluateAppPath("GhostTool.exe",@"C:\MissingVendor\GhostTool\ghost.exe",[],_=>false,_=>true);
        check(appPathRem is {Kind:"apppath",ValueName:""},"Dead App Paths entry detected");
        check(Shell.EvaluateAppPath("Code.exe",@"C:\Program Files\Microsoft VS Code\Code.exe",[],_=>false,_=>true)==null,"Protected vendor App Paths blocked");
        var runRem=Shell.EvaluateDeadRun("GhostUpdater",@"""C:\MissingVendor\GhostTool\updater.exe"" --tray",[],_=>false,_=>true);
        check(runRem is {Kind:"run",ValueName:"GhostUpdater"},"Dead HKCU Run entry detected");
        check(Shell.EvaluateDeadRun("CmdHelper",@"C:\Windows\System32\cmd.exe /c echo hi",[],_=>false,_=>true)==null,"Shell interpreters in Run blocked");
        var appPathReg=Path.Combine(root,"apppath.reg");
        bool appPathRemoved=false;
        Shell.BackupValue(appPathRem,appPathReg,()=>true,()=>appPathRemoved=true);
        var appPathBytes=File.ReadAllBytes(appPathReg);
        check(appPathRemoved&&Shell.ParseBackup(appPathBytes,Shell.HashReg(appPathBytes))==appPathRem,"App Paths .reg backup round-trips with SHA-256 verification");
        var runReg=Path.Combine(root,"run.reg");
        bool runRemoved=false;
        Shell.BackupValue(runRem,runReg,()=>true,()=>runRemoved=true);
        var runBytes=File.ReadAllBytes(runReg);
        check(runRemoved&&Shell.ParseBackup(runBytes,Shell.HashReg(runBytes))==runRem,"HKCU Run .reg backup round-trips with SHA-256 verification");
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
        // Migration 2.0: in-app queue pause/resume, cancel, retryable failures & report
        using(var queueGate=new UpdateQueueGate()){
            var queueCts=new System.Threading.CancellationTokenSource();
            int steps=0;
            var qTask=Shell.RunMigrationQueueAsync(["Vendor.A","Vendor.B","Vendor.C"],(id,ct)=>{
                steps++;
                if(id=="Vendor.A"){queueGate.Pause();return System.Threading.Tasks.Task.FromResult(new Shell.MigrationItemResult(id,"Completed","ok",false));}
                if(id=="Vendor.B"){queueCts.Cancel();return System.Threading.Tasks.Task.FromResult(new Shell.MigrationItemResult(id,"Failed","network",true,"timeout"));}
                return System.Threading.Tasks.Task.FromResult(new Shell.MigrationItemResult(id,"Completed","ok",false));
            },null,ct=>{
                if(queueGate.Paused)queueGate.Resume();
                queueGate.Wait(ct);
            },queueCts.Token);
            var qReport=qTask.GetAwaiter().GetResult();
            check(qReport.Total==3&&qReport.Installed==1&&qReport.Failed==1&&qReport.Cancelled==1&&steps==2&&
                qReport.Results[1].Retryable&&qReport.Results[2].Status=="Cancelled",
                "Migration queue supports pause/resume, cancellation and retryable failure reporting");
        }
        var dir=Directory.CreateDirectory(Path.Combine(root,"rules-demo")).FullName;
        var f=new Shell.Filter("demo",dir,"*.tmp",30,true);
        var now=DateTime.UtcNow;
        foreach(var name in new[]{"old.TMP","recent.tmp","keep.txt"}){
            var file=Path.Combine(dir,name);
            File.WriteAllBytes(file,[1,2]);
            File.SetLastWriteTimeUtc(file,now.AddDays(name=="recent.tmp"?-1:-31));
        }
        var filtered=Shell.PreviewFilter(f with {Mask="*.*;!OLD.tmp;!important*"},now,default,[]);
        check(filtered.Count==1&&filtered.ExcludedCount==1&&filtered.ExcludedExamples.Single()=="old.TMP"&&
            filtered.Items.Single().Path.EndsWith("keep.txt"),"Negated masks never enter the quarantine plan");
        foreach(string bad in new[]{"!*.tmp","*;!","*;*.log","*;!../a","*;!  ","*;!\u202ek"})
            reject(()=>Shell.ValidateFilter(f with {Mask=bad}),"Reject malformed or misleading rule exclusion");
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
        // Cross-cutting: image header dimension parser, duplicate hardlink separation, bookmarks & CLI --dev-json/--rules-json/--dry-run --json
        byte[] pngHdr=[0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A,0,0,0,13,(byte)'I',(byte)'H',(byte)'D',(byte)'R',0,0,0x07,0x80,0,0,0x04,0x38];
        check(PhotoPreview.TryParseDimensions(pngHdr,".png")=="1920×1080","Bounded PNG header reads exact dimensions");
        byte[] gifHdr=[(byte)'G',(byte)'I',(byte)'F',(byte)'8',(byte)'9',(byte)'a',0x40,0x01,0xF0,0x00];
        check(PhotoPreview.TryParseDimensions(gifHdr,".gif")=="320×240","Bounded GIF header reads exact dimensions");
        var dupA=new ScanEntry{Path=Path.Combine(root,"copyA.png"),Length=100,Written=now,Links=1};
        var dupB=new ScanEntry{Path=Path.Combine(root,"copyB.png"),Length=100,Written=now,Links=2};
        var dupMap=new System.Collections.Generic.Dictionary<Guid,(DuplicateSet,ScanEntry)>();
        var dupDtos=Shell.FormatDuplicateGroups([new DuplicateSet{Hash="abc",Files=[dupA,dupB]}],dupMap);
        check(dupDtos.Length==1&&!dupDtos[0].rows[0].hardLinked&&dupDtos[0].rows[1].hardLinked&&dupDtos[0].rows[1].blocked&&dupDtos[0].rows[0].ext==".png",
            "Duplicate DTO separates hard-linked entries and surfaces extension metadata");
        var cliOut=Path.Combine(root,"cli-dev.json");
        var cliRulesOut=Path.Combine(root,"cli-rules.json");
        var cliHome=Directory.CreateDirectory(Path.Combine(root,"cli-home")).FullName;
        var cliLocal=Directory.CreateDirectory(Path.Combine(root,"cli-local")).FullName;
        var cliRoaming=Directory.CreateDirectory(Path.Combine(root,"cli-roaming")).FullName;
        var cliInputs=new Cli.Inputs(cliHome,cliLocal,cliRoaming,()=>new{},(_,_)=>"{}");
        check(Cli.Run(["--dev-json","--privacy","--silent","--output",cliOut],inputs:cliInputs)==0&&
            File.ReadAllText(cliOut).Contains("\"mode\":\"dev\""),"CLI --dev-json outputs read-only developer storage JSON");
        check(Cli.Run(["--rules-json","--privacy","--silent","--output",cliRulesOut],inputs:cliInputs)==0&&
            File.ReadAllText(cliRulesOut).Contains("\"mode\":\"rules\"")&&File.ReadAllText(cliRulesOut).Contains("\"dryRun\":true"),
            "CLI --rules-json outputs read-only custom rules dry-run JSON");
        check(Cli.Run(["--dry-run","--profile","Basic","--json","--silent"],inputs:cliInputs)==0,"CLI --dry-run --json exits cleanly");
        // Phase 0 hardening tests: BMP int.MinValue, JPEG SOS/RST, .lnk env/removable/non-ASCII ANSI, long Cyrillic junction + crash recovery, Docker tab/0B, nested Cyrillic task name
        byte[] bmpMinInt=new byte[26];
        bmpMinInt[0]=(byte)'B';bmpMinInt[1]=(byte)'M';
        BitConverter.TryWriteBytes(bmpMinInt.AsSpan(18,4),100);
        BitConverter.TryWriteBytes(bmpMinInt.AsSpan(22,4),int.MinValue);
        check(PhotoPreview.TryParseDimensions(bmpMinInt,".bmp")==null,"BMP int.MinValue height fails safely without OverflowException");
        byte[] jpgSos=[0xFF,0xD8,0xFF,0xD0,0xFF,0xDA,0x00,0x0C,0,0,0,0];
        check(PhotoPreview.TryParseDimensions(jpgSos,".jpg")==null,"JPEG RST/SOS markers stop cleanly");
        check(LeftoverScanner.TryResolveLocalShortcutTarget([],out _)==false&&
            LeftoverScanner.TryResolveLocalShortcutTarget(new byte[76],out _)==false,"Empty/corrupt .lnk rejected cleanly");
        // .lnk with EnvironmentVariableDataBlock (0xA0000001)
        var envLnk=new byte[76+788+4];
        BitConverter.TryWriteBytes(envLnk.AsSpan(0,4),0x4Cu);
        Array.Copy(new byte[]{0x01,0x14,0x02,0x00,0x00,0x00,0x00,0x00,0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46},0,envLnk,4,16);
        BitConverter.TryWriteBytes(envLnk.AsSpan(20,4),0x0200u); // HasExpString only, no LinkInfo
        BitConverter.TryWriteBytes(envLnk.AsSpan(76,4),788);
        BitConverter.TryWriteBytes(envLnk.AsSpan(80,4),0xA0000001u);
        var expBytes=System.Text.Encoding.Unicode.GetBytes(@"%LOCALAPPDATA%\GhostVendor\tool.exe"+"\0");
        Array.Copy(expBytes,0,envLnk,76+268,expBytes.Length);
        check(LeftoverScanner.TryResolveLocalShortcutTarget(envLnk,out var envResolved)&&
            envResolved.EndsWith(@"\GhostVendor\tool.exe",StringComparison.OrdinalIgnoreCase),
            "MS-SHLLINK expands EnvironmentVariableDataBlock safely");
        // Long (>260 char) Cyrillic + space path junction relocation & interrupted-crash rollback
        var deepParent=Path.Combine(root,"длинная папка 0123456789abcdef","уровень 2 0123456789abcdef","уровень 3 0123456789abcdef","уровень 4 0123456789abcdef","уровень 5 0123456789abcdef");
        var deepModel=Path.Combine(deepParent,"модель пробел");
        Directory.CreateDirectory(FileGuard.NativePath(deepModel));
        File.WriteAllBytes(FileGuard.NativePath(Path.Combine(deepModel,"weights.gguf")),[1,2,3,4,5]);
        var deepDest=Path.Combine(root,"reloc target");
        Directory.CreateDirectory(deepDest);
        var crashJournal=new HistoryFile<Shell.RelocationEntry>(Path.Combine(root,"crash-journal"),"ai-relocations.json");
        var (deepId,deepEntry)=Shell.RelocateDirectory(deepModel,deepDest,"LM Studio","модель пробел",1_000_000,true,crashJournal,default,[],keepBackup:true);
        check(deepModel.Length>200&&FileGuard.TryReadJunctionTarget(deepModel,out var deepTarget)&&
            string.Equals(FileGuard.StripExtendedPrefix(deepTarget).TrimEnd('\\'),deepEntry.TargetPath.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase),
            "Long Cyrillic + spaces directory junction works without UAC");
        // Simulate crash where junction was removed but untouched backup still exists
        FileGuard.DeleteJunction(deepModel);
        check(Shell.RollbackRelocation(deepId,crashJournal,default,[])=="ok"&&
            Directory.Exists(FileGuard.NativePath(deepModel))&&
            File.ReadAllBytes(FileGuard.NativePath(Path.Combine(deepModel,"weights.gguf"))).Length==5,
            "Interrupted relocation recovers cleanly from untouched backup in journal");
        reject(()=>FileGuard.CreateJunction(Path.Combine(root,"bad-j"),@"\\server\share"),"Junction rejects UNC target");
        var tabDf=DeveloperStorageInspector.ParseDockerDf("Images\t2\t1\t1.2GB\t0B (0%)\nBuild Cache\t3\t0\t512kB\t512kB");
        check(tabDf.Length==2&&tabDf[0].ReclaimableBytes==0&&tabDf[1].ReclaimableBytes==512_000,"Docker df parses tab-separated and 0B rows");
        check(StartupManager.IsSafeUserTaskName(@"\МоиЗадачи\Синхронизация 1")&&
            !StartupManager.IsSafeUserTaskName(@"\Folder\\Bad")&&!StartupManager.IsSafeUserTaskName(@"\-flag"),
            "User scheduled task name validation handles nested Cyrillic and blocks malformed paths");
        // Phase 1.1: AI Radar 3.0 — multimodal mmproj pairing, Ollama store audit, store relocation planner
        var mmDir=Directory.CreateDirectory(Path.Combine(root,"mm-studio")).FullName;
        var mainGguf=Path.Combine(mmDir,"llava-q4.gguf");
        var mmProj=Path.Combine(mmDir,"mmproj-llava-f16.gguf");
        File.WriteAllBytes(mainGguf,new byte[256]);
        File.WriteAllBytes(mmProj,new byte[128]);
        var aiBlank=Directory.CreateDirectory(Path.Combine(root,"ai-empty-home")).FullName;
        var mmScan=AiRadar.Scan(new AiRadarOptions{UserProfile=aiBlank,LocalAppData=aiBlank,AppData=aiBlank,
            CustomFolders=[mmDir],MinModelBytes=64,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]},default);
        var mmItem=mmScan.Items.FirstOrDefault(x=>x.Path.Equals(mainGguf,StringComparison.OrdinalIgnoreCase));
        check(mmItem!=null&&mmItem.HasMmproj&&mmItem.Blocks.Length==1&&Shell.Transferable(mmItem),
            "Multimodal GGUF pairs exclusive mmproj and stays transferable as a group");
        var ollamaRoot=Path.Combine(root,"ollama-audit-store");
        var manifestsDir=Directory.CreateDirectory(Path.Combine(ollamaRoot,"manifests","registry.ollama.ai","library","llama3")).FullName;
        var blobsDir=Directory.CreateDirectory(Path.Combine(ollamaRoot,"blobs")).FullName;
        string validHex=new('a',64),missingHex=new('b',64),orphanHex=new('c',64),partHex=new('d',64);
        File.WriteAllBytes(Path.Combine(blobsDir,"sha256-"+validHex),new byte[64]);
        File.WriteAllBytes(Path.Combine(blobsDir,"sha256-"+orphanHex),new byte[96]);
        File.WriteAllBytes(Path.Combine(blobsDir,"sha256-"+partHex+"-partial"),new byte[32]);
        File.WriteAllText(Path.Combine(manifestsDir,"latest"),$"{{\"config\":{{\"digest\":\"sha256:{validHex}\"}},\"layers\":[{{\"digest\":\"sha256:{missingHex}\"}}]}}");
        var brokenPath=Path.Combine(manifestsDir,"broken");
        File.WriteAllText(brokenPath,"{not json");
        var ollamaOpts=new AiRadarOptions{UserProfile=aiBlank,LocalAppData=aiBlank,AppData=aiBlank,
            OllamaModelsEnv=ollamaRoot,MinModelBytes=16,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]};
        var ollamaScan=AiRadar.Scan(ollamaOpts,default);
        check(ollamaScan.OllamaAudit!=null&&ollamaScan.OllamaAudit.ValidManifests==1&&
            ollamaScan.OllamaAudit.CorruptManifests==1&&ollamaScan.OllamaAudit.MissingBlobRefs==1&&
            ollamaScan.OllamaAudit.OrphanBlobs==0&&ollamaScan.OllamaAudit.PartialBlobs==1,
            "Ollama audit counts corrupt manifests, missing refs, partials and fails closed on orphans");
        File.Delete(brokenPath);
        var ollamaClean=AiRadar.Scan(ollamaOpts,default);
        check(ollamaClean.OllamaAudit!=null&&ollamaClean.OllamaAudit.CorruptManifests==0&&
            ollamaClean.OllamaAudit.OrphanBlobs==1&&ollamaClean.OllamaAudit.OrphanBytes==96,
            "Ollama audit detects exact unreferenced 64-hex orphan blobs when all manifests parse");
        var planTarget=Directory.CreateDirectory(Path.Combine(root,"store-plan-dst")).FullName;
        var plan=Shell.PlanStorageRelocation("Ollama",ollamaRoot,planTarget,10_000_000,false,default,[]);
        check(plan.EnvVarName=="OLLAMA_MODELS"&&plan.EnoughSpace&&plan.Files==4&&plan.EnvCommand.Contains("OLLAMA_MODELS"),
            "Store relocation planner computes space, env command and junction feasibility");
        // Phase 1.2: Reusable SHA-256 duplicate cache hit & invalidation on mtime/size change
        var dupDir=Directory.CreateDirectory(Path.Combine(root,"dup-cache-dir")).FullName;
        var payload=new byte[1_200_000];
        new Random(42).NextBytes(payload);
        var f1=Path.Combine(dupDir,"alpha.bin");
        var f2=Path.Combine(dupDir,"beta.bin");
        File.WriteAllBytes(f1,payload);
        File.WriteAllBytes(f2,payload);
        var cachePath=Path.Combine(root,"dup-hash-cache.json");
        var cache1=new DuplicateHashCache(cachePath);
        var coldScan=DuplicateFinder.Find(dupDir,default,null,null,cache1);
        check(coldScan.Groups.Count==1&&coldScan.CacheHits==0&&coldScan.HashedBytes>=payload.Length*2&&File.Exists(cachePath),
            "Cold duplicate scan hashes full payload and persists SHA-256 cache");
        var cache2=new DuplicateHashCache(cachePath);
        var warmScan=DuplicateFinder.Find(dupDir,default,null,null,cache2);
        check(warmScan.Groups.Count==1&&warmScan.CacheHits==2&&warmScan.HashedBytes<payload.Length,
            "Warm duplicate scan reuses persistent SHA-256 cache without re-reading full payload");
        // Mutate one byte + mtime: cache must invalidate immediately
        payload[500_000]^=0xFF;
        File.WriteAllBytes(f2,payload);
        File.SetLastWriteTimeUtc(f2,DateTime.UtcNow.AddMinutes(5));
        var cache3=new DuplicateHashCache(cachePath);
        var afterEdit=DuplicateFinder.Find(dupDir,default,null,null,cache3);
        check(afterEdit.Groups.Count==0,
            "Modified file invalidates SHA-256 duplicate cache cleanly");
        // Phase 1.4: Startup 3.0 — __MSG__ fallback locale resolution, permission risk classification, ShellExtension audit, impact heuristic
        var extBase=Path.Combine(root,"ext-locale-test","Default","Extensions","extabc123","1.2.0");
        Directory.CreateDirectory(Path.Combine(extBase,"_locales","de"));
        Directory.CreateDirectory(Path.Combine(extBase,"_locales","ru"));
        File.WriteAllText(Path.Combine(extBase,"manifest.json"),
            "{\"manifest_version\":3,\"name\":\"__MSG_appName__\",\"version\":\"1.2.0\",\"default_locale\":\"de\",\"permissions\":[\"tabs\",\"clipboardRead\"],\"host_permissions\":[\"<all_urls>\"]}");
        File.WriteAllText(Path.Combine(extBase,"_locales","de","messages.json"),"{\"appName\":{\"message\":\"Deutsch Erweiterung\"}}");
        File.WriteAllText(Path.Combine(extBase,"_locales","ru","messages.json"),"{\"appName\":{\"message\":\"Русское расширение\"}}");
        var extRu=StartupManager.ScanBrowserExtensions(Path.Combine(root,"ext-locale-test"),null,null,"ru");
        var extFr=StartupManager.ScanBrowserExtensions(Path.Combine(root,"ext-locale-test"),null,null,"fr");
        check(extRu.Length==1&&extRu[0].Name=="Русское расширение"&&extRu[0].PermissionRisk=="high"&&
            extRu[0].PermissionTags.Contains("all-sites")&&extRu[0].PermissionTags.Contains("tabs-history")&&extRu[0].PermissionTags.Contains("clipboard"),
            "Chromium extension resolves user locale __MSG__ and classifies human-readable permissions");
        check(extFr.Length==1&&extFr[0].Name=="Deutsch Erweiterung",
            "Chromium extension falls back to default_locale when user locale is absent");
        var fakeDll=Path.Combine(root,"ctx-handler.dll");
        File.WriteAllBytes(fakeDll,new byte[64]);
        var shellExt=StartupManager.BuildShellExtensionItem("TestHandler","Explorer · *","{11111111-2222-3333-4444-555555555555}",fakeDll);
        check(shellExt!=null&&shellExt.Source==StartupSource.ShellExtension&&!shellExt.CanToggle&&shellExt.FileExists,
            "ShellExtension audit builds read-only entry with resolved DLL target");
        var heavyStartup=new StartupItem{Name="ElectronApp",Source=StartupSource.HkcuRun,Command="C:\\app\\electron.exe",ResolvedPath=fakeDll,Enabled=true,FileExists=true};
        check(StartupManager.ComputeImpactHeuristic(heavyStartup)=="high",
            "Startup impact heuristic flags heavy runtime launchers honestly");
        // Phase 1.5: App footprint estimator, expanded MSI/WinGet diagnostics, JSON/CSV/HTML inventory export
        var fpInstall=Directory.CreateDirectory(Path.Combine(root,"fp-app-install")).FullName;
        var fpData=Directory.CreateDirectory(Path.Combine(root,"fp-app-data")).FullName;
        File.WriteAllBytes(Path.Combine(fpInstall,"app.exe"),new byte[4096]);
        File.WriteAllBytes(Path.Combine(fpData,"cache.dat"),new byte[2048]);
        var fpEntry=new InstalledAppEntry{DisplayName="=FormulaApp",Publisher="Acme, Inc.",DisplayVersion="2.1.0",Scope="HKCU",InstallDate="20261201",InstallLocation=fpInstall,EstimatedSizeBytes=6144};
        var fp=InstalledAppsManager.EstimateFootprint(fpEntry,_=>false,default,[fpData]);
        check(fp.InstallBytes==4096&&fp.AppDataBytes==2048&&fp.TotalBytes==6144&&fp.Files==2&&!fp.Truncated,
            "On-demand app footprint sums InstallLocation and AppData read-only");
        foreach(string prefix in new[]{"\u202e=","\u200b+","  -","\t@","\r=","\u001b[31m="}){
            var spoof=new InstalledAppEntry{DisplayName=prefix+"SUM(1)"};
            var safe=InstalledAppsManager.FormatInventory([spoof],"csv");
            check(safe.Split('\n')[1].StartsWith("'")&&!safe.Contains('\u202e')&&!safe.Contains('\u200b')&&!safe.Contains('\u001b'),
                "CSV blocks hidden formula prefixes");
        }
        var csvInv=InstalledAppsManager.FormatInventory([fpEntry],"csv");
        var htmlInv=InstalledAppsManager.FormatInventory([fpEntry],"html");
        check(csvInv.Contains("'=FormulaApp")&&csvInv.Contains("\"Acme, Inc.\""),
            "CSV inventory neutralizes formula injection and quotes commas");
        check(htmlInv.Contains("default-src 'none'")&&!htmlInv.Contains(fpInstall),
            "HTML inventory uses strict CSP and omits private install paths");
        var samplePkg=new Package{Manager="WinGet",Source="winget",Id="Test.App",Name="Test",Installed="1.0",Available="2.0"};
        check(UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,1603,"").ReasonCode=="msiFatal"&&
              UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,1618,"").ReasonCode=="appRunning"&&
              UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,1625,"").ReasonCode=="policyBlocked"&&
              UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,1638,"").ReasonCode=="alreadyInstalled"&&
              UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,unchecked((int)0x8A150044),"").ReasonCode=="installerFailed"&&
              UpdateAdvisor.ClassifyError(samplePkg,PackageUpdateState.Failed,unchecked((int)0x8A150011),"").ReasonCode=="sourceUnavailable",
            "Expanded MSI and WinGet diagnostic catalog maps error codes accurately");
        // Phase 1.6: Standalone HTML report inline SVGs + CLI --apps-export & --validate-profile
        var repHtml=ReportExporter.Render(false,false,[new SpaceSample{Date=DateTime.Today.AddDays(-2),Free=60L<<30},new SpaceSample{Date=DateTime.Today,Free=52L<<30}],
            new(){["pagefile.sys"]=8L<<30,["hiberfil.sys"]=12L<<30},new(){["Startup"]=[new("AppA","Enabled")]},null,null);
        check(repHtml.Contains("@page{size:A4")&&repHtml.Contains("kpi-grid")&&repHtml.Contains("<polygon")&&repHtml.Contains("hiberfil.sys"),
            "HTML report renders print-A4 layout, KPI summary, area SVG and reserves bar chart");
        var cliCsvOut=Path.Combine(root,"cli-apps.csv");
        var cliHtmlOut=Path.Combine(root,"cli-apps.html");
        var cliAppsInputs=new Cli.Inputs(cliHome,cliLocal,cliRoaming,()=>new{},(_,_)=>"{}",AppsProvider:()=>[fpEntry]);
        check(Cli.Run(["--apps-export","--format","csv","--output",cliCsvOut,"--silent"],inputs:cliAppsInputs)==0&&
              File.ReadAllText(cliCsvOut).Contains("'=FormulaApp"),
            "CLI --apps-export --format csv writes sanitized inventory");
        check(Cli.Run(["--apps-export","--format","html","--privacy","--output",cliHtmlOut,"--silent"],inputs:cliAppsInputs)==0&&
              !File.ReadAllText(cliHtmlOut).Contains("FormulaApp")&&File.ReadAllText(cliHtmlOut).Contains("App #1"),
            "CLI --apps-export --format html --privacy masks app names");
        var validProf=Path.Combine(root,"valid-profile.json");
        File.WriteAllText(validProf,"{\"SchemaVersion\":2,\"Packages\":[\"7zip.7zip\"],\"Pins\":[],\"Skips\":[],\"Rules\":[],\"Selections\":[[],[],[],[]],\"Profiles\":[\"clean\"]}");
        var badProf=Path.Combine(root,"bad-profile.json");
        File.WriteAllText(badProf,"{\"SchemaVersion\":2,\"Packages\":[\"C:\\\\evil.exe\"],\"Pins\":[],\"Skips\":[],\"Rules\":[],\"Selections\":[[],[],[],[]],\"Profiles\":[]}");
        check(Cli.Run(["--validate-profile",validProf,"--json","--silent"],inputs:cliInputs)==0&&
              Cli.Run(["--validate-profile",badProf,"--json","--silent"],inputs:cliInputs)==3,
            "CLI --validate-profile returns 0 for valid profile and 3 for invalid profile");
    }
}
