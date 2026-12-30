using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;
internal static class HardeningTests {
    internal static void Run(string dir,string manifest,Action<bool,string> check,Action<Action,string> reject){
        foreach(var flag in new[]{"--help","--version"})
            check(Program.Preflight([flag],()=>throw new Exception("unexpected privilege check"))==0,flag+" before elevation guard");
        foreach(string[] args in new string[][]{[],["--probe"],["--portable"],["--visible-timing"],["--help","--portable"],["--version","--probe"]})
            check(Program.Preflight(args,()=>true)==5,"elevated UI blocked "+string.Join(" ",args));

        check(Program.Preflight([],()=>false)==null,"normal UI allowed");
        check(Program.Preflight([],()=>throw new UnauthorizedAccessException())==5,"unknown token blocks UI");
        check(Program.ShouldShowElevatedNotice([],true,"alice")&&Program.ShouldShowElevatedNotice(["--portable"],true,"alice"),
            "elevated notice shown for interactive GUI launches");
        check(!Program.ShouldShowElevatedNotice(["--probe"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["--timing"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["--version"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["scan"],true,"alice")&&
            !Program.ShouldShowElevatedNotice([],false,"alice")&&
            !Program.ShouldShowElevatedNotice([],true,"WDAGUtilityAccount"),
            "elevated notice suppressed for CLI, probe, non-interactive, and sandbox accounts");
        var vault=new QuarantineStore(Path.Combine(dir,"hardening"));
        FileGuard.CreateSettingsDirectory(vault.RootDirectory);
        foreach(var bad in new[]{""," ",manifest[..^2],manifest.Replace("4294967297","false"),
            """{"Version":1,"Entries":[null]}""","""{"Version":1,"Entries":{}}"""}){
            File.WriteAllText(vault.ManifestPath,bad);
            reject(()=>{
                try{vault.ListEntries();}
                catch(ArgumentException e) when(e.InnerException is System.Text.Json.JsonException){throw new InvalidDataException("JSON",e);}
            },"invalid quarantine manifest");
            check(StorageChanges.LoadSaved(dir,"last",null,Path.Combine(dir,"absent"),vault).QuarantineCount==null,"Unreadable vault is not empty");
            check(File.ReadAllText(vault.ManifestPath)==bad,"bad manifest unchanged");
        }
        File.WriteAllText(vault.ManifestPath,"""{"Version":1,"Entries":[]}""");
        foreach(string log in new[]{"pending.log","restore.log"}){
            string path=Path.Combine(vault.RootDirectory,log);
            foreach(string record in new[]{"Prepared {","Prepared null","Unknown 1","Prepared {\"Id\":\"abc\"}","Prepared {\"Id\":\"abc\",\"Id\":\"def\"}"}){
                File.WriteAllText(path,record);
                reject(()=>vault.ListEntries(),"refuse malformed "+log);
                check(File.ReadAllText(path)==record,"retain malformed "+log);
            }
            File.Delete(path);
        }
        string startup=Path.Combine(vault.RootDirectory,"startup-history.json");
        var history=new HistoryFile<Shell.Previous>(vault.RootDirectory,"startup-history.json");
        foreach(var content in new[]{"{\"a\":null}","{\"x\":{},\"x\":{}}","null","{"}){
            File.WriteAllText(startup,content);
            reject(()=>history.Load(),"malformed startup history");
        }
        foreach(var suffix in new byte[][]{[0xC3],[0xE2,0x82],[0xFF]}){
            File.WriteAllBytes(startup,suffix);
            reject(()=>history.Load(),"truncated or invalid UTF-8 history");
        }
        check(!DiskAnalyzer.ValidSnapshot(new(){Version=2,RootPath=dir,Folders=[]})&&
            !DiskAnalyzer.ValidSnapshot(new(){Version=1,RootPath=dir,Folders=[null]}),"unsupported snapshot schema or null folder");
        void Locked(Action action,string name){
            try{action();}
            catch(Win32Exception e) when(e.NativeErrorCode==32){check(true,name);return;}
            catch(IOException e) when((e.HResult&65535)==32){check(true,name);return;}
            throw new Exception(name);
        }
        using(var lease=File.Open(vault.ManifestPath,FileMode.Open,FileAccess.Read,FileShare.None))
            Locked(()=>vault.ListEntries(),"locked manifest refuses read");
        var folder=Path.Combine(dir,new string('a',120),new string('b',120));
        Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"東京 [файл] # & %.txt");
        File.WriteAllText(file,"☃");
        var entry=FileGuard.Capture(file);
        string zone=file+":Zone.Identifier";
        File.WriteAllText(zone,"[ZoneTransfer]\r\nZoneId=3");
        File.SetAttributes(file,FileAttributes.ReadOnly|FileAttributes.Hidden);
        try{
            reject(()=>vault.QuarantineFile(FileGuard.NativePath(file),QuarantineKind.Downloads,default,forceCrossVolume:true),
                "protected long extended Unicode file blocked before cross-volume copy");
            check(File.ReadAllText(zone).EndsWith("ZoneId=3")&&File.ReadAllText(file)=="☃","blocked file retains ADS and contents");
        }finally{File.SetAttributes(file,FileAttributes.Normal);}
        reject(()=>FileGuard.TryRecycleDuplicate(entry,"",default),"Shell duplicate transfer remains disabled");
        using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            Locked(()=>FileGuard.OpenRegularRead(file,false).Dispose(),"locked long path");
        var item=vault.QuarantineFile(file,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        check(!File.Exists(file)&&vault.ListEntries().Single().OriginalPath==file,"long Unicode quarantine");
        string purge=Path.Combine(vault.RootDirectory,"purge.log");
        foreach(var malformed in new[]{"[","null","[null]","[{\"Id\":\"abc\",\"Files\":{\"..\":\"1\"}}]"}){
            File.WriteAllText(purge,malformed);
            reject(()=>vault.PurgeEntry(item.Id,default),"invalid purge journal blocks deletion");
            check(File.Exists(Path.Combine(vault.ItemsDirectory,item.Id)),"purge failure preserves payload");
        }
        File.Delete(purge);
        vault.RestoreEntry(item.Id,default);
        check(File.ReadAllText(file)=="☃"&&vault.ListEntries().Length==0,"long Unicode restore");

        // Semantic Duplicate Selection: real LastWriteTimeUtc propagation, ordering, ties, missing dates & keeper guard
        string dupRoot=Path.Combine(dir,"dup-semantic");
        Directory.CreateDirectory(dupRoot);
        byte[] payloadA=new byte[1048577]; Array.Fill(payloadA,(byte)0x41);
        byte[] payloadB=new byte[1048577]; Array.Fill(payloadB,(byte)0x42);
        byte[] payloadC=new byte[1048577]; Array.Fill(payloadC,(byte)0x43);
        string aOlder=Path.Combine(dupRoot,"a_older.bin"), zNewer=Path.Combine(dupRoot,"z_newer.bin");
        string aNewer=Path.Combine(dupRoot,"a_newer.bin"), zOlder=Path.Combine(dupRoot,"z_older.bin");
        string aSame=Path.Combine(dupRoot,"a_same.bin"), bSame=Path.Combine(dupRoot,"b_same.bin");
        File.WriteAllBytes(aOlder,payloadA); File.WriteAllBytes(zNewer,payloadA);
        File.WriteAllBytes(aNewer,payloadB); File.WriteAllBytes(zOlder,payloadB);
        File.WriteAllBytes(aSame,payloadC); File.WriteAllBytes(bSame,payloadC);
        var tOld=new DateTime(2024,3,1,10,0,0,DateTimeKind.Utc);
        var tMid=new DateTime(2025,5,5,12,0,0,DateTimeKind.Utc);
        var tNew=new DateTime(2026,6,20,15,30,0,DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(aOlder,tOld); File.SetLastWriteTimeUtc(zNewer,tNew);
        File.SetLastWriteTimeUtc(aNewer,tNew); File.SetLastWriteTimeUtc(zOlder,tOld);
        File.SetLastWriteTimeUtc(aSame,tMid); File.SetLastWriteTimeUtc(bSame,tMid);
        var dupScan=DuplicateFinder.Find(dupRoot,default,null);
        check(dupScan.Groups.Count==3,"duplicate semantic scan finds 3 groups");
        var dupMap=new System.Collections.Generic.Dictionary<Guid,(DuplicateSet group,ScanEntry file)>();
        var dtos=Shell.FormatDuplicateGroups(dupScan.Groups,dupMap);
        check(dtos.Length==3&&dtos.All(g=>g.rows.All(r=>r.hasDate&&!string.IsNullOrEmpty(r.lastWriteUtc))),
            "native duplicate DTO propagates real lastWriteUtc and hasDate");
        var grpA=dupScan.Groups.Single(g=>g.Files.Any(f=>f.Name=="a_older.bin"));
        var grpB=dupScan.Groups.Single(g=>g.Files.Any(f=>f.Name=="a_newer.bin"));
        var grpC=dupScan.Groups.Single(g=>g.Files.Any(f=>f.Name=="a_same.bin"));
        check(DuplicateSelectionPolicy.ChooseByStrategy(grpA,"newest")?.Name=="z_newer.bin",
            "Keep newest selects alphabetically-last file when newer");
        check(DuplicateSelectionPolicy.ChooseByStrategy(grpA,"oldest")?.Name=="a_older.bin",
            "Keep oldest selects alphabetically-first file when older");
        check(DuplicateSelectionPolicy.ChooseByStrategy(grpB,"newest")?.Name=="a_newer.bin",
            "Keep newest selects alphabetically-first file when newer");
        check(DuplicateSelectionPolicy.ChooseByStrategy(grpB,"oldest")?.Name=="z_older.bin",
            "Keep oldest selects alphabetically-last file when older");
        check(DuplicateSelectionPolicy.ChooseByStrategy(grpC,"newest")?.Name=="a_same.bin"&&
              DuplicateSelectionPolicy.ChooseByStrategy(grpC,"oldest")?.Name=="a_same.bin",
            "Equal duplicate timestamps break ties deterministically by path");
        var dtoA=dtos.Single(d=>d.rows.Any(r=>r.name==aOlder));
        var rowAOlder=dtoA.rows.Single(r=>r.name==aOlder);
        var rowZNewer=dtoA.rows.Single(r=>r.name==zNewer);
        check(DateTime.Parse(rowZNewer.lastWriteUtc,null,System.Globalization.DateTimeStyles.RoundtripKind)>
              DateTime.Parse(rowAOlder.lastWriteUtc,null,System.Globalization.DateTimeStyles.RoundtripKind),
            "DTO lastWriteUtc preserves real chronological order");
        var kept=Shell.ValidateKeepers(dupMap,[rowAOlder.id],[rowZNewer.id]);
        check(kept[grpA].Path==zNewer,"ValidateKeepers keeps z_newer.bin and marks a_older.bin for quarantine");
        reject(()=>Shell.ValidateKeepers(dupMap,[rowAOlder.id,rowZNewer.id],[]),
            "ValidateKeepers blocks deleting last remaining duplicate copy");
        var missingSet=new DuplicateSet{
            Hash="missing",
            Files=[
                new ScanEntry{Path=Path.Combine(dupRoot,"m1.bin"),Name="m1.bin",Length=1048577,Written=DateTime.MinValue},
                new ScanEntry{Path=Path.Combine(dupRoot,"m2.bin"),Name="m2.bin",Length=1048577,Written=new DateTime(1601,1,1,0,0,0,DateTimeKind.Utc)},
                new ScanEntry{Path=Path.Combine(dupRoot,"m3.bin"),Name="m3.bin",Length=1048577,Written=new DateTime(DateTime.MaxValue.Ticks,DateTimeKind.Utc)}
            ]
        };
        var missingDto=Shell.FormatDuplicateGroups([missingSet],new System.Collections.Generic.Dictionary<Guid,(DuplicateSet,ScanEntry)>()).Single();
        check(missingDto.rows.All(r=>!r.hasDate&&r.lastWriteUtc==null),
            "Invalid/missing FILETIME emits hasDate=false and null lastWriteUtc");
        check(DuplicateSelectionPolicy.ChooseByStrategy(missingSet,"newest")==null&&
              DuplicateSelectionPolicy.ChooseByStrategy(missingSet,"oldest")==null&&
              DuplicateSelectionPolicy.ChooseByStrategy(missingSet,"shortest")?.Name=="m1.bin",
            "Missing dates refuse newest/oldest without falling back to list position while shortest still works");

        // P0: ProtectedPaths fail-closed on inaccessible Lxss, malformed/volume root, and custom WSL roots
        try{
            string customWsl=Path.Combine(dir,"CustomWslDistro");
            string customWslFile=Path.Combine(customWsl,"rootfs","etc","hosts");
            string normalFile=Path.Combine(dir,"safe-outside-wsl.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(customWslFile));
            File.WriteAllText(customWslFile,"127.0.0.1 localhost");
            File.WriteAllText(normalFile,"ok");
            ProtectedPaths.LocalAppDataProvider=()=>Path.Combine(dir,"fake-local");
            ProtectedPaths.LxssBasePathsProvider=()=>[$@"\\?\{customWsl}"];
            var okSnap=ProtectedPaths.DiscoverVirtualDiskRoots();
            check(okSnap.Complete&&okSnap.FailureReason==null,"custom WSL root discovery completes cleanly");
            reject(()=>ProtectedPaths.EnsureFileAllowed(customWslFile),"custom non-standard WSL root file is blocked");
            reject(()=>ProtectedPaths.EnsureDirectoryAllowed(customWsl),"custom non-standard WSL root directory is blocked");
            ProtectedPaths.EnsureFileAllowed(normalFile);
            check(true,"file outside WSL/Docker roots remains allowed when discovery is complete");

            // Inaccessible Lxss registry -> fail-closed across Ensure*, CreatePlan(OldFolders), and Clean(OldFolders)
            ProtectedPaths.LxssBasePathsProvider=()=>throw new UnauthorizedAccessException("simulated Lxss ACL deny");
            var failSnap=ProtectedPaths.DiscoverVirtualDiskRoots();
            check(!failSnap.Complete&&failSnap.FailureReason=="lxssDiscoveryIncomplete",
                "inaccessible Lxss reports incomplete protected roots snapshot");
            reject(()=>ProtectedPaths.EnsureFileAllowed(normalFile),
                "EnsureFileAllowed fails closed when Lxss discovery is incomplete");
            reject(()=>ProtectedPaths.EnsureDirectoryAllowed(dir),
                "EnsureDirectoryAllowed fails closed when Lxss discovery is incomplete");
            string oldLocal=Path.Combine(dir,"old-local"), oldRoaming=Path.Combine(dir,"old-roaming");
            string oldFoldersRoot=Path.Combine(oldLocal,"old-folders-test");
            string staleSub=Path.Combine(oldFoldersRoot,"stale-sub");
            Directory.CreateDirectory(staleSub);
            Directory.CreateDirectory(oldRoaming);
            string staleFile=Path.Combine(staleSub,"old.dat");
            File.WriteAllText(staleFile,"keep-me");
            var oldTime=DateTime.UtcNow.AddDays(-60);
            File.SetCreationTimeUtc(staleFile,oldTime); File.SetLastWriteTimeUtc(staleFile,oldTime);
            Directory.SetCreationTimeUtc(staleSub,oldTime); Directory.SetLastWriteTimeUtc(staleSub,oldTime);
            var blockedPlan=CleanupCore.CreatePlan("OldTest",[oldFoldersRoot],[],[],"OldFolders",false,
                DateTime.UtcNow.AddDays(-7),100,_=>false,default,ignoreProcesses:true);
            check(blockedPlan.Items.Length==0&&blockedPlan.Errors>0,
                "OldFolders plan fails closed with error when Lxss discovery is incomplete");
            // Even a pre-built stale OldFolders plan must refuse deletion during Clean when Lxss becomes unreadable
            ProtectedPaths.LxssBasePathsProvider=()=>Array.Empty<string>();
            var stalePlan=CleanupCore.CreatePlan("OldTest",[oldFoldersRoot],[],[],"OldFolders",false,
                DateTime.UtcNow.AddDays(-7),100,_=>false,default,ignoreProcesses:true);
            check(stalePlan.Items.Length>0,"OldFolders plan populates when Lxss discovery succeeds");
            ProtectedPaths.LxssBasePathsProvider=()=>throw new UnauthorizedAccessException("Lxss denied at Clean time");
            var cleaner=new CleanupCore(oldLocal,oldRoaming,userProfile:dir);
            var cleanOut=cleaner.Clean([stalePlan],default,quarantine:vault);
            check(File.Exists(staleFile)&&cleanOut.Categories.Single().Skipped>=stalePlan.Items.Length&&cleanOut.Categories.Single().IncompleteScan,
                "Clean(OldFolders) refuses mutation and preserves files when Lxss fails closed");

            // Malformed / volume GUID WSL path -> fail-closed
            ProtectedPaths.LxssBasePathsProvider=()=>[@"\\?\Volume{11111111-2222-3333-4444-555555555555}\wsl"];
            var volSnap=ProtectedPaths.DiscoverVirtualDiskRoots();
            check(!volSnap.Complete&&volSnap.FailureReason=="volumeGuidProtectedRoot",
                "unresolvable Volume GUID WSL BasePath fails closed");
        }finally{
            ProtectedPaths.LocalAppDataProvider=null;
            ProtectedPaths.LxssBasePathsProvider=null;
        }

        // AuditLogStore write failure is observable via LastWriteFailed instead of silent success
        string auditLocal=Path.Combine(dir,"audit-fail");
        Directory.CreateDirectory(auditLocal);
        var audit=new AuditLogStore(auditLocal);
        audit.Append("cleanup",1,100,"ok",true,"baseline");
        check(!audit.LastWriteFailed,"AuditLogStore normal append succeeds");
        string auditFile=Path.Combine(AppSettings.AppDataDirectory(auditLocal),"audit-log.json");
        using(var lockAudit=File.Open(auditFile,FileMode.Open,FileAccess.Read,FileShare.None)){
            audit.Append("cleanup",1,200,"ok",true,"locked");
            check(audit.LastWriteFailed,"AuditLogStore exposes LastWriteFailed when audit-log.json is locked");
        }

        // Multi-group quarantine restore failure on occupied destination preserves payload and sibling groups
        string qMultiA=Path.Combine(dir,"multi-a.txt"), qMultiB=Path.Combine(dir,"multi-b.txt");
        File.WriteAllText(qMultiA,"alpha"); File.WriteAllText(qMultiB,"beta");
        var entryA=vault.QuarantineFile(qMultiA,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        var entryB=vault.QuarantineFile(qMultiB,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        File.WriteAllText(qMultiA,"occupant");
        reject(()=>vault.RestoreEntry(entryA.Id,default),"occupied target rejects restore");
        check(File.ReadAllText(qMultiA)=="occupant"&&File.Exists(Path.Combine(vault.ItemsDirectory,entryA.Id)),
            "failed restore preserves occupant and quarantined payload");
        vault.RestoreEntry(entryB.Id,default);
        check(File.ReadAllText(qMultiB)=="beta"&&vault.ListEntries().Single().Id==entryA.Id,
            "sibling quarantine group restores cleanly after occupied restore failure");
        File.Delete(qMultiA);
        vault.RestoreEntry(entryA.Id,default);
        check(File.ReadAllText(qMultiA)=="alpha"&&vault.ListEntries().Length==0,
            "previously blocked group restores cleanly once occupant is removed");

        // Batch quarantine purge: partial failures stay honest and cancellation preserves remaining payloads
        const string versions="Name           Id               Version    Available  Source\n---------------------------------------------------------------\n"+
            "Ollama         Ollama.Ollama    0.40.25    0.40.25    winget\n"+
            "Example        Test.Example     1.0        1.1        winget\n";
        var upgrades=WinGet.Parse(versions,0);
        check(upgrades.Packages.Count==1&&upgrades.Packages[0].Id=="Test.Example","WinGet excludes equal versions");
        var sample=new Package{Id="Demo.App",Source="winget",Name="Demo"};
        string[] expected=["upgrade","--id","Demo.App","--exact","--source","winget","--silent",
            "--accept-package-agreements","--accept-source-agreements","--disable-interactivity"];
        check(WinGet.UpdateArguments(sample).SequenceEqual(expected),"WinGet upgrade uses distinct arguments");
        var unknownArgs=WinGet.UpdateArguments(sample,true);
        check(unknownArgs.Length==expected.Length+1&&unknownArgs[6]=="--include-unknown"&&
            unknownArgs.Where(a=>a!="--include-unknown").SequenceEqual(expected),"WinGet unknown version opt-in only");
        reject(()=>WinGet.UpdateArguments(new Package{Id="Demo.App",Source="winget --force"}),"reject extra source arguments");
        reject(()=>WinGet.UpdateArguments(new Package{Id="--all",Source="winget"}),"reject option as upgrade id");
        var module=UpdateSources.Arguments("PowerShell",new Package{Manager="PowerShell",Id="Demo.Module"}).Single();
        check(module.Contains("$env:CLEANUP_MODULE")&&!module.Contains("Demo.Module"),"module name stays outside PowerShell code");
        static UpdateSources.Report Inventory(string name,string text,int code=0)=>
            UpdateSources.Parse(name,new WinGetOutput{Output=text,ExitCode=code});
        var npmRows=Inventory("npm","""{"@org/pkg":{"current":"1","wanted":"2","latest":"3"},"same":{"current":"1","wanted":"1"}}""",1);
        check(npmRows.Rows.Length==1&&UpdateSources.Arguments("npm",npmRows.Rows.Single()).Contains("@org/pkg@2"),"npm respects wanted, scopes and unchanged versions");
        check(Inventory("npm","""{"--prefix":{"current":"1","wanted":"2"}}""",1) is {Rows.Length:0,Error:"Partial"},"reject option-like package");
        check(Inventory("npm","""{"error":{"code":"E401"}}""",1).Error=="Failed","registry error is not current");
        check(Inventory("npm","""{"error":"boom"}""",1).Error=="Failed","string npm error fails cleanly");
        check(Inventory("pip","{}").Error=="Failed","non-array pip json fails cleanly");
        var process=WinGet.StartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile","-NonInteractive","-Command","[Console]::Write($env:CLEANUP_TEST_JSON); exit 1"]);
        process.Environment["CLEANUP_TEST_JSON"]="""{"broken":null,"other":42,"ok":{"current":"1","wanted":"2"}}""";
        var mixed=UpdateSources.Parse("npm",WinGet.Capture(process,TimeSpan.FromSeconds(15),default));
        check(mixed.Error=="Partial"&&mixed.Rows.Single().Id=="ok","bad npm rows preserve valid siblings");
        check(Inventory("npm","""{"bad":{"current":"1","wanted":""}}""",1) is {Rows.Length:0,Error:"Partial"},"empty npm target is not an on-demand action");
        check(Inventory("pip","""[{"name":"bad","version":"1","latest_version":""}]""") is {Rows.Length:0,Error:"Partial"},"empty pip target is not an on-demand action");
        check(Inventory("Chocolatey","test|1||false",2) is {Rows.Length:0,Error:"Partial"},"Chocolatey requires a target version");
        check(Inventory("Skills","""[{"name":"demo","scope":"global","status":"outdated","modified":false,"hash":"abc","latestHash":""}]""",1) is {Rows.Length:0,Error:"Partial"},"Skills requires a target hash");
        reject(()=>Inventory("npm","""{"pkg":{"current":"1","wanted":"2","wanted":"3"}}""",1),"reject ambiguous npm version fields");
        reject(()=>Inventory("pip","[{"),"reject incomplete pip JSON");
        check(UpdateSources.Parse("npm",new WinGetOutput{TimedOut=true,Output="{"}) is {Rows.Length:0,Error:"TimedOut"},"timeout takes precedence over broken JSON");
        check(Inventory("npm","""{"error":{"current":"1","wanted":"2"}}""",1).Rows.Single().Id=="error","npm package named error remains valid");
        check(Inventory("npm","""{"@тест/pkg":{"current":"1","wanted":"2"}}""",1) is {Rows.Length:0,Error:"Partial"},"reject non-ascii npm scope");
        check(Inventory("GitHub CLI","gh bad  -owner/gh-ext  v1") is {Rows.Length:0,Error:"Partial"},"reject leading hyphen in gh owner");
        check(Inventory("VS Code","-pub.ext@1.2") is {Rows.Length:0,Error:"Partial"},"reject leading hyphen in vscode publisher");
        reject(()=>UpdateSources.Arguments("PowerShell",new Package{Manager="PowerShell",Source="PowerShell",Id="a';calc;'",Installed="1"}),"reject shell metachars in powershell module");
        reject(()=>UpdateSources.Arguments("pip",new Package{Manager="pip",Source="pip",Id="../evil",Installed="1",Available="2"}),"reject path traversal in pip id");
        reject(()=>UpdateSources.Arguments("npm",new Package{Manager="npm",Source="npm",Id="pkg",Installed="1",Available="-bad"}),"reject leading hyphen in version");
        check(Inventory("pip","""[{"name":"foo","version":"1","latest_version":"2"},{"name":"FOO","version":"1","latest_version":"3"}]""").Rows.Length==0,"exclude conflicting pip targets");
        check(Inventory("uv","ruff v1 [latest: 2]\n- ruff\nruff v1 [latest: 2]").Rows.Length==1,"uv deduplicates and skips commands");
        check(WinGet.ParsePinList("unexpected format",0).Incomplete&&!WinGet.ParsePinList("Закрепления не настроены.",0).Incomplete,"distinguish unknown pins from empty pins");
        check(new[]{"Go","Poetry","vcpkg"}.All(m=>!Shell.HubPlan.ValidRows(Shell.HubAction.Update,[new Package{Manager=m}])),
            "inventory-only providers cannot apply broad or unrelated upgrades");
        var trackedRelease=new Package{Manager="GitHub Releases",Id="owner/repo",Available="v2"};
        check(!Shell.HubPlan.ValidRows(Shell.HubAction.Update,[trackedRelease])&&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Copy,[trackedRelease]),"tracked releases cannot enter executable plans");
        check(!Shell.HubPlan.ValidRows(Shell.HubAction.Update,[new Package{PinsUnknown=true},new Package()]),"reject batch with unknown pins");
        var held=Inventory("Chocolatey","test|1|2|true",2).Rows.Single();
        check(held.Pinned&&Inventory("Scoop","Name Installed Latest\nfoo 1 2 Held").Rows.Single().Pinned,"preserve holds");
        reject(()=>UpdateSources.Arguments("Chocolatey",held),"cannot upgrade held package");
        check(Inventory("Skills","""[{"name":"demo","scope":"global","status":"outdated","modified":false,"hash":"abc","latestHash":"def"},{"name":"local","scope":"global","status":"outdated","modified":true,"hash":"a","latestHash":"b"}]""",1) is {Rows.Length:1,Error:"Partial"},"skip modified skills");
        foreach(var sampleTool in new[]{("VS Code","editor.tool@1.2"),(".NET","dotnet-x  1.0  dotnet-x"),("GitHub CLI","gh demo  org/gh-demo  v1"),("PowerShell","""[{"name":"Test","version":"1"}]""")})
            check(Inventory(sampleTool.Item1,sampleTool.Item2).Rows.Single().Available=="",sampleTool.Item1+" on demand only");
        check(UpdateSources.Parse("uv",new WinGetOutput{Output="ruff v1 [latest: 2]",Truncated=true}) is {Rows.Length:0,Error:"Failed"},"reject truncated results");
        var savedUpdate=new WinGetHistoryEntry{Success=true,Manager="pip",Source="pip",Id="demo",FromVersion="1",ToVersion="2"};
        check(UpdateSources.Reverse(savedUpdate) is {Installed:"2",Available:"1"},"restore exact previous version");
        savedUpdate.Success=false;
        check(UpdateSources.Reverse(savedUpdate)==null,"no reverse for failed install");

        // Cargo updater and on-demand parsing + argument validation
        const string cargoUpdateOut="Updating registry 'https://github.com/rust-lang/crates.io-index'\n\n"+
            "Package        Installed  Latest   Needs update\n"+
            "ripgrep        v14.0.0    v14.1.0  Yes\n"+
            "bat            v0.24.0    v0.24.0  No\n"+
            "git-tool       abcd123    ef56789  Yes\n";
        var cargoOutdated=Inventory("Cargo",cargoUpdateOut);
        check(cargoOutdated.Error==null&&cargoOutdated.Rows.Length==2&&
              cargoOutdated.Rows.Any(r=>r.Id=="ripgrep"&&r.Installed=="v14.0.0"&&r.Available=="v14.1.0")&&
              cargoOutdated.Rows.Any(r=>r.Id=="git-tool"&&r.Installed=="abcd123"&&r.Available=="ef56789"),
            "Cargo install-update parses outdated crates and skips current rows");
        check(UpdateSources.Arguments("Cargo",cargoOutdated.Rows.First(r=>r.Id=="ripgrep")).SequenceEqual(["install-update","ripgrep"]),
            "Cargo updater upgrade uses install-update with separate crate argument");
        var cargoMixed=Inventory("Cargo","Package Installed Latest Needs update\n--bad v1 v2 Yes\nfd-find v9.0.0 v10.0.0 Yes\n");
        check(cargoMixed.Error=="Partial"&&cargoMixed.Rows.Single().Id=="fd-find",
            "Cargo updater rejects option-like crate while preserving valid siblings");
        var cargoOnDemand=UpdateSources.Parse("Cargo",new WinGetOutput{
            Output="ripgrep v14.1.0:\n    rg.exe\nlocal-tool v0.1.0 (C:\\src\\local):\n    local.exe\n",ExitCode=0},cargoOnDemand:true);
        check(cargoOnDemand.Error==null&&cargoOnDemand.Rows.Single() is {Id:"ripgrep",Installed:"14.1.0",Available:""},
            "Cargo on-demand parses crates.io entries and skips binaries and local paths");
        check(UpdateSources.Arguments("Cargo",cargoOnDemand.Rows.Single()).SequenceEqual(["install","ripgrep"]),
            "Cargo on-demand upgrade uses cargo install");
        check(UpdateSources.Parse("Cargo",new WinGetOutput{Output="--evil v1.0.0:\n    evil.exe\n",ExitCode=0},cargoOnDemand:true) is {Rows.Length:0,Error:"Partial"},
            "Cargo on-demand rejects option-like crate");
        reject(()=>UpdateSources.Arguments("Cargo",new Package{Manager="Cargo",Source="Cargo",Id="--all",Installed="1",Available="2"}),"reject option-like cargo crate");

        // CLI path discovery across nvm, fnm, volta, DOTNET_ROOT, Python venv, Scoop shims and CARGO_HOME
        string probeRoot=Path.Combine(dir,"cli-discovery");
        static void Touch(string p){Directory.CreateDirectory(Path.GetDirectoryName(p)!);File.WriteAllText(p,"");}
        UpdateSources.ProbeEnv MakeEnv(string name,Dictionary<string,string> vars){
            string r=Path.Combine(probeRoot,name);
            Directory.CreateDirectory(r);
            return new UpdateSources.ProbeEnv(
                Path.Combine(r,"home"),Path.Combine(r,"local"),Path.Combine(r,"roaming"),
                Path.Combine(r,"programs"),Path.Combine(r,"programdata"),Path.Combine(r,"docs"),
                Path.Combine(r,"sys32"),k=>vars.TryGetValue(k,out var v)?v:null);
        }
        var emptyProbes=UpdateSources.Probe(MakeEnv("empty",new(){["NVM_SYMLINK"]="relative\\dir",["CARGO_HOME"]=""}));
        check(emptyProbes.Length==28&&emptyProbes.All(p=>p.Tool==null&&p.Reason=="NotInstalled"),
            "empty discovery reports NotInstalled across all 28 external probes and ignores non-rooted env vars");

        var nvmVars=new Dictionary<string,string>();
        var nvmEnv=MakeEnv("nvm",nvmVars);
        string nvmDir=Path.Combine(probeRoot,"nvm","active-node");
        Touch(Path.Combine(nvmDir,"node.exe"));
        Touch(Path.Combine(nvmDir,@"node_modules\npm\bin\npm-cli.js"));
        nvmVars["NVM_SYMLINK"]=nvmDir;
        var nvmProbes=UpdateSources.Probe(nvmEnv).ToDictionary(p=>p.Name);
        check(nvmProbes["npm"] is {Tool.Exe:var ne,Location:"nvm",Reason:null}&&ne.Equals(Path.Combine(nvmDir,"node.exe"),StringComparison.OrdinalIgnoreCase)&&
              nvmProbes["Skills"] is {Tool:null,Reason:"MissingSkills"},
            "nvm symlink detects npm and reports MissingSkills when skills package is absent");

        var fnmVars=new Dictionary<string,string>();
        var fnmEnv=MakeEnv("fnm",fnmVars);
        string fnmDir=Path.Combine(probeRoot,"fnm","fnm-root");
        Touch(Path.Combine(fnmDir,@"node-versions\v9.0.0\installation\node.exe"));
        Touch(Path.Combine(fnmDir,@"node-versions\v9.0.0\installation\node_modules\npm\bin\npm-cli.js"));
        Touch(Path.Combine(fnmDir,@"node-versions\v22.1.0\installation\node.exe"));
        Touch(Path.Combine(fnmDir,@"node-versions\v22.1.0\installation\node_modules\npm\bin\npm-cli.js"));
        fnmVars["FNM_DIR"]=fnmDir;
        var fnmNpm=UpdateSources.Probe(fnmEnv).Single(p=>p.Name=="npm");
        check(fnmNpm.Location=="fnm"&&fnmNpm.Tool!.Exe.Contains("v22.1.0",StringComparison.OrdinalIgnoreCase),
            "fnm version-aware sort picks v22.1.0 over v9.0.0");

        var voltaVars=new Dictionary<string,string>();
        var voltaEnv=MakeEnv("volta",voltaVars);
        string voltaDir=Path.Combine(probeRoot,"volta","volta-home");
        Touch(Path.Combine(voltaDir,@"tools\image\node\20.11.0\node.exe"));
        Touch(Path.Combine(voltaDir,@"tools\image\node\20.11.0\node_modules\npm\bin\npm-cli.js"));
        voltaVars["VOLTA_HOME"]=voltaDir;
        var voltaNpm=UpdateSources.Probe(voltaEnv).Single(p=>p.Name=="npm");
        check(voltaNpm.Location=="volta"&&voltaNpm.Tool!=null,"Volta image detects node and npm");

        var devVars=new Dictionary<string,string>();
        var devEnv=MakeEnv("dev",devVars);
        string dotnetRoot=Path.Combine(probeRoot,"dev","custom-dotnet");
        string venvRoot=Path.Combine(probeRoot,"dev","my-venv");
        string scoopRoot=Path.Combine(probeRoot,"dev","scoop-root");
        string cargoHome=Path.Combine(probeRoot,"dev","cargo-home");
        Touch(Path.Combine(dotnetRoot,"dotnet.exe"));
        Touch(Path.Combine(venvRoot,@"Scripts\python.exe"));
        Touch(Path.Combine(scoopRoot,@"shims\uv.exe"));
        Touch(Path.Combine(scoopRoot,@"shims\gh.exe"));
        Touch(Path.Combine(scoopRoot,@"apps\scoop\current\bin\scoop.ps1"));
        Touch(Path.Combine(devEnv.SystemDir,@"WindowsPowerShell\v1.0\powershell.exe"));
        Touch(Path.Combine(cargoHome,@"bin\cargo.exe"));
        devVars["DOTNET_ROOT"]=dotnetRoot;
        devVars["VIRTUAL_ENV"]=venvRoot;
        devVars["SCOOP"]=scoopRoot;
        devVars["CARGO_HOME"]=cargoHome;
        var devProbes=UpdateSources.Probe(devEnv).ToDictionary(p=>p.Name);
        check(devProbes[".NET"] is {Tool:null,Reason:"NoGlobalTools",Location:"dotnet-root"}&&
              devProbes["pip"] is {Tool.Variant:"venv",Location:"venv",Reason:null}&&
              devProbes["uv"] is {Tool:not null,Location:"scoop"}&&
              devProbes["GitHub CLI"] is {Tool:null,Reason:"NoExtensions",Location:"scoop"}&&
              devProbes["Scoop"] is {Tool:not null,Location:"scoop"}&&
              devProbes["PowerShell"] is {Tool:null,Reason:"NoUserModules"}&&
              devProbes["Cargo"] is {Tool.Variant:"on-demand",Reason:"CargoOnDemand",Location:"cargo-home"},
            "discovery resolves DOTNET_ROOT, venv, Scoop shims, Cargo on-demand and specific missing reasons");
        Directory.CreateDirectory(Path.Combine(devEnv.Home,@".dotnet\tools"));
        Touch(Path.Combine(cargoHome,@"bin\cargo-install-update.exe"));
        var devProbes2=UpdateSources.Probe(devEnv).ToDictionary(p=>p.Name);
        check(devProbes2[".NET"] is {Tool:not null,Reason:null,Location:"dotnet-root"}&&
              devProbes2["Cargo"] is {Tool.Variant:"updater",Reason:null,Location:"cargo-home"},
            "adding .dotnet/tools and cargo-install-update activates full modes");

        // Anonymized support diagnostics: strict allowlist, path masking, CLI and RPC contract
        const string secretUser="AliceSecretUser42",secretHost="ALICE-WORKSTATION-99";
        string diagRoot=Path.Combine(dir,"support-diag");
        string secretHome=Path.Combine(diagRoot,"Users",secretUser);
        string secretLocal=Path.Combine(secretHome,"AppData","Local");
        string secretRoaming=Path.Combine(secretHome,"AppData","Roaming");
        string secretDocs=Path.Combine(secretHome,"Documents");
        string secretNvm=Path.Combine(secretHome,"custom-nvm-secret");
        string secretCargo=Path.Combine(secretHome,".cargo-secret");
        Touch(Path.Combine(secretNvm,"node.exe"));
        Touch(Path.Combine(secretNvm,@"node_modules\npm\bin\npm-cli.js"));
        Touch(Path.Combine(secretCargo,@"bin\cargo.exe"));
        var diagVars=new Dictionary<string,string>{["NVM_SYMLINK"]=secretNvm,["CARGO_HOME"]=secretCargo};
        var diagEnv=new UpdateSources.ProbeEnv(secretHome,secretLocal,secretRoaming,
            Path.Combine(diagRoot,"ProgramFiles"),Path.Combine(diagRoot,"ProgramData"),secretDocs,
            Path.Combine(diagRoot,"System32"),k=>diagVars.TryGetValue(k,out var v)?v:null);
        var diagErrors=new Dictionary<string,string>{
            ["npm"]="Partial",
            ["WinGet"]="TimedOut",
            ["Cargo"]=@"C:\Users\"+secretUser+@"\secret-leak http://127.0.0.1:8080"
        };
        var diagReport=SupportDiagnostics.Collect("2.1.0","Lite",true,diagErrors,diagEnv,winGetAvailable:true);
        string diagText=SupportDiagnostics.FormatText(diagReport,diagEnv,secretUser,secretHost);
        string diagJson=SupportDiagnostics.FormatJson(diagReport,diagEnv,secretUser,secretHost);
        check(diagReport.Sources.Length==29&&
              diagReport.Sources.Single(s=>s.Name=="WinGet") is {Status:"error",Reason:"TimedOut"}&&
              diagReport.Sources.Single(s=>s.Name=="npm") is {Status:"partial",Reason:"Partial",Location:"nvm"}&&
              diagReport.Sources.Single(s=>s.Name=="Skills") is {Status:"not_found",Reason:"MissingSkills",Location:null}&&
              diagReport.Sources.Single(s=>s.Name=="Cargo") is {Status:"found",Reason:"CargoOnDemand",Location:"cargo-home"},
            "support diagnostics captures version, mode, all 29 sources and canonical statuses/reasons");
        foreach(string secret in new[]{secretUser,secretHost,secretHome,secretNvm,secretCargo,"secret-leak","http://","127.0.0.1"})
            check(!diagText.Contains(secret,StringComparison.OrdinalIgnoreCase)&&!diagJson.Contains(secret,StringComparison.OrdinalIgnoreCase),
                "support diagnostics excludes private token "+secret);
        string masked=SupportDiagnostics.MaskPaths(
            $"Local={secretLocal}\\app Roaming={secretRoaming}\\cfg Home={secretHome}\\file Other=C:\\Users\\BobSecret\\Desktop\\doc.txt Host={secretHost} User={secretUser}",
            diagEnv,secretUser,secretHost);
        check(masked.Contains("%LOCALAPPDATA%\\app",StringComparison.Ordinal)&&
              masked.Contains("%APPDATA%\\cfg",StringComparison.Ordinal)&&
              masked.Contains("%USERPROFILE%\\file",StringComparison.Ordinal)&&
              masked.Contains("%USERPROFILE%\\Desktop\\doc.txt",StringComparison.Ordinal)&&
              !masked.Contains(secretUser,StringComparison.OrdinalIgnoreCase)&&
              !masked.Contains("BobSecret",StringComparison.OrdinalIgnoreCase)&&
              !masked.Contains(secretHost,StringComparison.OrdinalIgnoreCase),
            "MaskPaths replaces profile directories, usernames and hostnames with environment tokens");
        string cliTxt=Path.Combine(diagRoot,"diag.txt");
        string cliJson=Path.Combine(diagRoot,"diag.json");
        var cliInputs=new Cli.Inputs(secretHome,secretLocal,secretRoaming,()=>new{},(_, _)=>"",diagEnv,true,"Standalone");
        check(Cli.Run(["--support-diagnostics","--output",cliTxt,"--silent"],inputs:cliInputs)==0&&
              File.ReadAllText(cliTxt).Contains("(Standalone,",StringComparison.Ordinal)&&
              !File.ReadAllText(cliTxt).Contains(secretUser,StringComparison.OrdinalIgnoreCase),
            "CLI --support-diagnostics writes anonymized text report");
        check(Cli.Run(["--support-diagnostics","--json","--output",cliJson,"--silent"],inputs:cliInputs)==0&&
              JsonDocument.Parse(File.ReadAllText(cliJson)).RootElement.GetProperty("sources").GetArrayLength()==29&&
              !File.ReadAllText(cliJson).Contains(secretUser,StringComparison.OrdinalIgnoreCase),
            "CLI --support-diagnostics --json writes anonymized 29-source JSON report");
        string other=Path.Combine(diagRoot,"other.txt");
        check(Cli.Run(["--support-diagnostics","--output","","--silent"],inputs:cliInputs)==2,
            "CLI rejects empty destination instead of reporting success");
        check(Cli.Run(["--support-diagnostics","--output",cliTxt,"--output",other],inputs:cliInputs)==2&&!File.Exists(other),
            "CLI rejects duplicate destinations before writing");
        check(Cli.Run(["--support-diagnostics","--unknown"],inputs:cliInputs)==2,
            "CLI --support-diagnostics rejects unknown flags");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":91,"method":"trust.diagnostics","params":{"save":false}}""").Method=="trust.diagnostics",
            "RPC accepts trust.diagnostics copy payload");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":93,"method":"trust.diagnostics","params":{"preview":true}}""").Method=="trust.diagnostics",
            "Diagnostics preview without clipboard or save flag");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":94,"method":"trust.diagnostics","params":{"preview":true,"save":false}}"""),
            "Diagnostics preview cannot also copy");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":95,"method":"trust.diagnostics","params":{"preview":false}}"""),
            "Disabled preview cannot implicitly copy");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":92,"method":"trust.diagnostics","params":{}}"""),
            "RPC rejects trust.diagnostics without save boolean");

        // Edge-case masking: Cyrillic/spaced/short usernames, custom TEMP, forward slashes, UNC, URLs, IPs, SystemStorage ArgumentList
        string customTemp=Path.Combine(diagRoot,"CustomTemp","Иван Петров");
        var cyrVars=new Dictionary<string,string>{["TEMP"]=customTemp,["TMP"]=customTemp};
        var cyrEnv=new UpdateSources.ProbeEnv(@"C:\Users\Иван Петров",@"C:\Users\Иван Петров\AppData\Local",
            @"C:\Users\Иван Петров\AppData\Roaming",@"C:\Program Files",@"C:\ProgramData",
            @"C:\Users\Иван Петров\Documents",@"C:\Windows\System32",k=>cyrVars.TryGetValue(k,out var v)?v:null);
        string rawException=
            $"Failed reading {customTemp}\\job.tmp and C:/Users/Иван Петров/AppData/Local/file.log "+
            "or C:\\Users\\John Doe\\Desktop\\secret.txt via \\\\CORP-NAS01\\private\\share https://internal.corp/api 10.20.30.40:8443 by Ян on ПК-ДОМ";
        string maskedEdge=SupportDiagnostics.MaskPaths(rawException,cyrEnv,"Ян","ПК-ДОМ");
        check(maskedEdge.Contains("%TEMP%\\job.tmp",StringComparison.Ordinal)&&
              maskedEdge.Contains("%LOCALAPPDATA%/file.log",StringComparison.Ordinal)&&
              maskedEdge.Contains("%USERPROFILE%\\Desktop\\secret.txt",StringComparison.Ordinal)&&
              maskedEdge.Contains(@"\\<host>\private\share",StringComparison.Ordinal)&&
              maskedEdge.Contains("<url>",StringComparison.Ordinal)&&
              maskedEdge.Contains("<ip>",StringComparison.Ordinal)&&
              maskedEdge.Contains("%USERNAME%",StringComparison.Ordinal)&&
              maskedEdge.Contains("%COMPUTERNAME%",StringComparison.Ordinal),
            "MaskPaths masks custom TEMP, forward slashes, spaced/Cyrillic profile paths, UNC, URLs, IPs and 2-char Cyrillic names");
        foreach(string leak in new[]{"Иван","Петров","John","Doe","CORP-NAS01","internal.corp","10.20.30.40","Ян","ПК-ДОМ"})
            check(!maskedEdge.Contains(leak,StringComparison.OrdinalIgnoreCase),"MaskPaths leaks no "+leak);
        string maskedExtended=SupportDiagnostics.MaskPaths(@"\\?\C:\Windows\System32\cmd.exe",cyrEnv,"Ян","ПК-ДОМ");
        check(maskedExtended.StartsWith(@"\\?\",StringComparison.Ordinal),"MaskPaths preserves extended-length prefix");
        // Usernames colliding with JSON schema keys or reason codes must never corrupt structured report output
        foreach(string tricky in new[]{"status","name","mode","version","reason","location","NotInstalled","TimedOut","v2"}) {
            string trickyJson=SupportDiagnostics.FormatJson(diagReport,diagEnv,tricky,tricky);
            using var parsed=JsonDocument.Parse(trickyJson);
            var root=parsed.RootElement;
            check(root.GetProperty("mode").GetString()=="support-diagnostics"&&
                  root.GetProperty("version").GetString()=="2.1.0"&&
                  root.GetProperty("sources")[0].GetProperty("status").GetString()=="error"&&
                  root.GetProperty("sources")[0].GetProperty("reason").GetString()=="TimedOut",
                "FormatJson schema stays intact when username matches "+tricky);
        }
        var sysInfo=SystemStorageAnalyzer.BuildSystemCommandInfo(@"C:\Windows\System32\dism.exe",["/Online","/English","/Cleanup-Image"]);
        check(!sysInfo.UseShellExecute&&string.IsNullOrEmpty(sysInfo.Arguments)&&
              sysInfo.ArgumentList.SequenceEqual(["/Online","/English","/Cleanup-Image"])&&
              string.Equals(sysInfo.WorkingDirectory,Environment.SystemDirectory,StringComparison.OrdinalIgnoreCase),
            "SystemStorageAnalyzer uses ArgumentList and SystemDirectory without shell execution");

        // pnpm & pipx adapters + Cargo/parser/discovery edge cases
        var pnpmRows=Inventory("pnpm","""{"@scope/cli":{"current":"2.0.0","wanted":"2.1.0","latest":"3.0.0"},"bad":null,"same":{"current":"1.0.0","wanted":"1.0.0"}}""",1);
        check(pnpmRows.Error=="Partial"&&pnpmRows.Rows.Single() is {Manager:"pnpm",Id:"@scope/cli",Installed:"2.0.0",Available:"2.1.0"},
            "pnpm parses scoped packages, preserves valid siblings on bad row and skips equal versions");
        check(UpdateSources.Arguments("pnpm",pnpmRows.Rows.Single()).SequenceEqual(["add","--global","@scope/cli@2.1.0"]),
            "pnpm upgrade uses add --global with pinned wanted version");
        check(Inventory("pnpm","   ",0) is {Rows.Length:0,Error:null},"pnpm empty output on exit 0 means up to date");
        check(Inventory("pnpm","""{"error":{"code":"ERR_PNPM"}}""",1).Error=="Failed","pnpm error payload fails cleanly");
        reject(()=>UpdateSources.Arguments("pnpm",new Package{Manager="pnpm",Source="pnpm",Id="--global",Installed="1",Available="2"}),"reject option-like pnpm id");
        reject(()=>UpdateSources.Arguments("pnpm",new Package{Manager="pnpm",Source="pnpm",Id="pkg",Installed="1",Available=""}),"pnpm requires explicit version");

        var pipxRows=Inventory("pipx","""{"venvs":{"black":{"metadata":{"main_package":{"package_version":"24.10.0"}}},"broken":null,"--bad":{"metadata":{"main_package":{"package_version":"1.0"}}}}}""");
        check(pipxRows.Error=="Partial"&&pipxRows.Rows.Single() is {Manager:"pipx",Id:"black",Installed:"24.10.0",Available:""},
            "pipx parses on-demand venvs and preserves valid siblings");
        check(UpdateSources.Arguments("pipx",pipxRows.Rows.Single()).SequenceEqual(["upgrade","black"]),
            "pipx upgrade uses upgrade with separate package argument");
        check(Inventory("pipx","{}").Error=="Failed","pipx missing venvs object fails cleanly");
        reject(()=>Inventory("pipx","""{"venvs":{"a":{"metadata":{"main_package":{"package_version":"1"}}},"a":{"metadata":{"main_package":{"package_version":"2"}}}}}"""),
            "pipx rejects duplicate JSON keys");

        check(Inventory("Cargo","   \nNo packages need updating.\nAll packages are up to date.\n",0) is {Rows.Length:0,Error:null},
            "Cargo empty/up-to-date messages return zero rows without error");
        check(Inventory("Cargo","Package Installed Latest Needs update\nripgrep v1 v2 Yes\nRIPGREP v1 v3 Yes\n",0) is {Rows.Length:0,Error:"Partial"},
            "Cargo excludes conflicting duplicate crate rows");
        check(UpdateSources.Parse("Cargo",new WinGetOutput{Output="ripgrep v1 v2 Yes",ExitCode=1}) is {Rows.Length:0,Error:"Failed"},
            "Cargo non-zero exit code fails cleanly");
        check(UpdateSources.Parse("Cargo",new WinGetOutput{TimedOut=true,Output="broken"}) is {Rows.Length:0,Error:"TimedOut"},
            "Cargo timeout takes precedence over partial output");

        var extraVars=new Dictionary<string,string>();
        var extraEnv=MakeEnv("pnpm-pipx",extraVars);
        string pnpmHome=Path.Combine(probeRoot,"pnpm-pipx","pnpm-home");
        string pipxBin=Path.Combine(probeRoot,"pnpm-pipx","pipx-bin");
        Touch(Path.Combine(pnpmHome,"pnpm.exe"));
        Touch(Path.Combine(pipxBin,"pipx.exe"));
        extraVars["PNPM_HOME"]=pnpmHome;
        extraVars["PIPX_BIN_DIR"]=pipxBin;
        var extraProbes=UpdateSources.Probe(extraEnv).ToDictionary(p=>p.Name);
        check(extraProbes["pnpm"] is {Tool.Exe:var pe,Location:"pnpm-home",Reason:null}&&pe.EndsWith("pnpm.exe",StringComparison.OrdinalIgnoreCase)&&
              extraProbes["pipx"] is {Tool.Exe:var pxe,Location:"standard",Reason:null}&&pxe.EndsWith("pipx.exe",StringComparison.OrdinalIgnoreCase),
            "discovery resolves PNPM_HOME and PIPX_BIN_DIR");
        // Node-hosted pnpm.cjs fallback when pnpm.exe is absent
        var cjsVars=new Dictionary<string,string>();
        var cjsEnv=MakeEnv("pnpm-cjs",cjsVars);
        string cjsNode=Path.Combine(probeRoot,"pnpm-cjs","node");
        Touch(Path.Combine(cjsNode,"node.exe"));
        Touch(Path.Combine(cjsNode,@"node_modules\pnpm\bin\pnpm.cjs"));
        cjsVars["NVM_SYMLINK"]=cjsNode;
        var cjsPnpm=UpdateSources.Probe(cjsEnv).Single(p=>p.Name=="pnpm");
        check(cjsPnpm.Tool!=null&&cjsPnpm.Tool.Prefix.Single().EndsWith("pnpm.cjs",StringComparison.OrdinalIgnoreCase)&&cjsPnpm.Location=="nvm",
            "discovery falls back to node + pnpm.cjs without cmd.exe");

        // CommandPreview & targeted source retry RPC contract
        check(UpdateSources.CommandPreview(new Package{Manager="WinGet",Source="winget",Id="Demo.App",Installed="1",Available="2"})
            .StartsWith("winget upgrade --id Demo.App --exact --source winget ",StringComparison.Ordinal),
            "CommandPreview formats validated WinGet command");
        check(UpdateSources.CommandPreview(new Package{Manager="npm",Source="npm",Id="@org/pkg",Installed="1.0",Available="1.1"})
            =="npm install --global @org/pkg@1.1 --no-audit --no-fund",
            "CommandPreview formats npm command without host paths");
        check(UpdateSources.CommandPreview(new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Installed="14.0",Available="14.1"})
            =="cargo install-update ripgrep"&&
              UpdateSources.CommandPreview(new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Installed="14.0",Available=""})
            =="cargo install ripgrep",
            "CommandPreview distinguishes Cargo updater and on-demand modes");
        check(UpdateSources.CommandPreview(new Package{Manager="pnpm",Source="pnpm",Id="@scope/cli",Installed="1.0",Available="1.1"})
            =="pnpm add --global @scope/cli@1.1"&&
              UpdateSources.CommandPreview(new Package{Manager="pipx",Source="pipx",Id="black",Installed="24.0",Available=""})
            =="pipx upgrade black"&&
              UpdateSources.CommandPreview(new Package{Manager="PowerShell",Source="PowerShell",Id="Demo.Mod",Installed="1.0",Available=""})
            =="Update-Module -Name Demo.Mod -Scope CurrentUser -Confirm:$false",
            "CommandPreview formats pnpm, pipx and PowerShell safely");
        reject(()=>UpdateSources.CommandPreview(new Package{Manager="npm",Source="npm",Id="--bad",Installed="1",Available="2"}),
            "CommandPreview rejects unsafe package ID");
        reject(()=>UpdateSources.CommandPreview(new Package{Manager="Chocolatey",Source="Chocolatey",Id="demo",Installed="1",Available="2",Pinned=true}),
            "CommandPreview rejects pinned non-WinGet package");
        check(Shell.HubPlan.ValidRows(Shell.HubAction.Copy,[new Package{Manager="Cargo",Id="ripgrep",Installed="1",Available="2"}])&&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Copy,[new Package{Manager="Scoop",Id="foo",Installed="1",Available="2",Pinned=true}]),
            "HubPlan.ValidRows enforces Copy action constraints");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":93,"method":"hub.list","params":{"tab":"center","unknown":false,"sources":["npm","Cargo"]}}""").Method=="hub.list",
            "RPC accepts hub.list center with valid retry source list");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":94,"method":"hub.list","params":{"tab":"center","unknown":false,"sources":["UnknownMgr"]}}"""),
            "RPC rejects unknown source name in hub.list retry");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":95,"method":"hub.list","params":{"tab":"winget","unknown":false,"sources":["WinGet"]}}"""),
            "RPC rejects sources filter on non-center tab");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":96,"method":"hub.prepare","params":{"action":"copy","ids":["11111111-1111-1111-1111-111111111111"]}}""").Method=="hub.prepare",
            "RPC accepts hub.prepare copy action");

        // Bun, Composer, PowerShell 7, Cursor & VSCodium adapters + discovery + command preview
        var bunRows=Inventory("Bun","C:\\Users\\x\\.bun\\install\\global node_modules (2)\n├── @biomejs/biome@1.9.4\n└── typescript@5.7.2\n");
        check(bunRows.Error==null&&bunRows.Rows.Length==2&&bunRows.Rows.Any(r=>r.Id=="@biomejs/biome"&&r.Installed=="1.9.4"&&r.Available==""),
            "Bun parses global packages in on-demand mode");
        check(UpdateSources.Arguments("Bun",bunRows.Rows.First(r=>r.Id=="@biomejs/biome")).SequenceEqual(["update","--global","@biomejs/biome"])&&
              UpdateSources.CommandPreview(bunRows.Rows.First(r=>r.Id=="typescript"))=="bun update --global typescript",
            "Bun update args and command preview are validated");
        reject(()=>UpdateSources.Arguments("Bun",new Package{Manager="Bun",Source="Bun",Id="--evil",Installed="1",Available=""}),
            "Bun rejects option-like package id");

        var compRows=Inventory("Composer","""{"installed":[{"name":"laravel/installer","version":"v5.8.0","latest":"v5.11.0"},{"name":"same/pkg","version":"1.0.0","latest":"1.0.0"},{"name":"bad;cmd","version":"1","latest":"2"}]}""");
        check(compRows.Error=="Partial"&&compRows.Rows.Single() is {Manager:"Composer",Id:"laravel/installer",Installed:"v5.8.0",Available:"v5.11.0"},
            "Composer parses outdated JSON, skips equal versions and isolates invalid vendor/name");
        check(UpdateSources.Arguments("Composer",compRows.Rows.Single()).SequenceEqual(["global","require","laravel/installer:v5.11.0","--no-interaction","--no-ansi"])&&
              UpdateSources.CommandPreview(compRows.Rows.Single())=="composer global require laravel/installer:v5.11.0 --no-interaction --no-ansi",
            "Composer update args and command preview require explicit target version");
        reject(()=>UpdateSources.Arguments("Composer",new Package{Manager="Composer",Source="Composer",Id="laravel/installer",Installed="1.0",Available=""}),
            "Composer rejects missing target version");
        reject(()=>UpdateSources.Arguments("Composer",new Package{Manager="Composer",Source="Composer",Id="no-vendor",Installed="1.0",Available="2.0"}),
            "Composer rejects non vendor/package id");

        var cursorRows=Inventory("Cursor","ms-python.python@2026.2.0\n");
        var codiumRows=Inventory("VSCodium","esbenp.prettier-vscode@11.0.0\n");
        var ps7Rows=Inventory("PowerShell 7","""[{"name":"PSReadLine","version":"2.3.5"}]""");
        check(cursorRows.Rows.Single() is {Manager:"Cursor",Id:"ms-python.python",Installed:"2026.2.0",Available:""}&&
              UpdateSources.CommandPreview(cursorRows.Rows.Single())=="cursor --install-extension ms-python.python --force"&&
              codiumRows.Rows.Single() is {Manager:"VSCodium",Id:"esbenp.prettier-vscode",Installed:"11.0.0",Available:""}&&
              UpdateSources.CommandPreview(codiumRows.Rows.Single())=="codium --install-extension esbenp.prettier-vscode --force"&&
              ps7Rows.Rows.Single() is {Manager:"PowerShell 7",Id:"PSReadLine",Installed:"2.3.5",Available:""}&&
              UpdateSources.CommandPreview(ps7Rows.Rows.Single()).StartsWith("pwsh -NoProfile -Command \"Update-Module -Name PSReadLine ",StringComparison.Ordinal),
            "Cursor, VSCodium and PowerShell 7 parse inventories and build safe command previews");

        var newSrcVars=new Dictionary<string,string>();
        var newSrcEnv=MakeEnv("new-sources",newSrcVars);
        string newRoot=Path.Combine(probeRoot,"new-sources");
        string bunHome=Path.Combine(newRoot,"bun-home");
        string phpHome=Path.Combine(newRoot,"php-home");
        string compHome=Path.Combine(newRoot,"comp-home");
        string uvDir=Path.Combine(newRoot,"uv-bin");
        Touch(Path.Combine(bunHome,@"bin\bun.exe"));
        Touch(Path.Combine(phpHome,"php.exe"));
        Touch(Path.Combine(compHome,"composer.phar"));
        Touch(Path.Combine(uvDir,"uv.exe"));
        Touch(Path.Combine(newRoot,@"local\Programs\cursor\Cursor.exe"));
        Touch(Path.Combine(newRoot,@"local\Programs\cursor\resources\app\out\cli.js"));
        Touch(Path.Combine(newRoot,@"local\Programs\VSCodium\VSCodium.exe"));
        Touch(Path.Combine(newRoot,@"local\Programs\VSCodium\resources\app\out\cli.js"));
        Touch(Path.Combine(newRoot,@"programs\PowerShell\7\pwsh.exe"));
        Directory.CreateDirectory(Path.Combine(newRoot,@"docs\PowerShell\Modules"));
        newSrcVars["BUN_INSTALL"]=bunHome;
        newSrcVars["PHP_HOME"]=phpHome;
        newSrcVars["COMPOSER_HOME"]=compHome;
        newSrcVars["UV_INSTALL_DIR"]=uvDir;
        var insiders=Path.Combine(newRoot,@"local\Programs\Microsoft VS Code Insiders");
        Touch(Path.Combine(insiders,"Code - Insiders.exe"));
        check(UpdateSources.Probe(newSrcEnv).Single(p=>p.Name=="VS Code Insiders").Tool==null,
            "Insiders requires a matching CLI beside the editor");
        Touch(Path.Combine(insiders,@"abcdef0123\resources\app\out\cli.js"));
        var ext=Inventory("VS Code Insiders","ms-python.python@2026.1.0\n").Rows.Single();
        check(UpdateSources.CommandPreview(ext)=="code-insiders --install-extension ms-python.python --force"&&
            UpdateSources.InstallPreview(ext.Manager,ext.Id)=="code-insiders --install-extension ms-python.python"&&
            UpdateSources.Arguments(ext.Manager,ext).SequenceEqual(new[]{"--install-extension","ms-python.python","--force"}),
            "Insiders inventory uses a separate editor and exact arguments");
        check(Inventory("VS Code Insiders","--bad.option@1.2.3\n") is {Rows.Length:0,Error:"Partial"},
            "Insiders rejects option-like extension names");
        var newProbes1=UpdateSources.Probe(newSrcEnv).ToDictionary(p=>p.Name);
        check(newProbes1["VS Code Insiders"].Tool?.Prefix.Single()==Path.Combine(insiders,@"abcdef0123\resources\app\out\cli.js"),
            "Insiders discovers versioned CLI independently of stable");
        check(newProbes1["Bun"] is {Tool:null,Reason:"NoGlobalPackages",Location:"bun-install"}&&
              newProbes1["Composer"] is {Tool:null,Reason:"NoGlobalPackages",Location:"composer-home"}&&
              newProbes1["uv"] is {Tool.Exe:var uve,Location:"uv-env"}&&uve.EndsWith("uv.exe",StringComparison.OrdinalIgnoreCase)&&
              newProbes1["Cursor"].Tool!=null&&newProbes1["VSCodium"].Tool!=null&&newProbes1["PowerShell 7"].Tool!=null,
            "discovery finds Cursor, VSCodium, PowerShell 7, UV_INSTALL_DIR and distinguishes NoGlobalPackages for Bun/Composer");
        Touch(Path.Combine(bunHome,@"install\global\package.json"));
        Touch(Path.Combine(compHome,"composer.json"));
        var newProbes2=UpdateSources.Probe(newSrcEnv).ToDictionary(p=>p.Name);
        check(newProbes2["Bun"] is {Tool.Exe:var be,Reason:null,Location:"bun-install"}&&be.EndsWith("bun.exe",StringComparison.OrdinalIgnoreCase)&&
              newProbes2["Composer"] is {Tool.Exe:var pe2,Reason:null,Location:"composer-home"}&&pe2.EndsWith("php.exe",StringComparison.OrdinalIgnoreCase)&&
              newProbes2["Composer"].Tool.Prefix.Single().EndsWith("composer.phar",StringComparison.OrdinalIgnoreCase),
            "Bun and Composer activate via direct executables once global manifests exist");

        if(Environment.GetEnvironmentVariable("CLEANUP_STRESS_VAULT")=="1")StressVault(dir,check);
        var batchVault=new QuarantineStore(Path.Combine(dir,"batch-purge"));
        FileGuard.CreateSettingsDirectory(batchVault.RootDirectory);
        string batchSource=Path.Combine(dir,"batch-src");
        Directory.CreateDirectory(batchSource);
        QuarantineEntry MakeBatch(string name){
            string p=Path.Combine(batchSource,name);
            File.WriteAllText(p,"batch-"+name);
            return batchVault.QuarantineFile(p,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        }
        var b1=MakeBatch("b1.txt"); var bLocked=MakeBatch("blocked.txt");
        var bCorrupt=MakeBatch("corrupt.txt"); var b4=MakeBatch("b4.txt");
        string lockedPayload=Path.Combine(batchVault.ItemsDirectory,bLocked.Id);
        string corruptPayload=Path.Combine(batchVault.ItemsDirectory,bCorrupt.Id);
        File.SetAttributes(corruptPayload,FileAttributes.Normal);
        File.WriteAllText(corruptPayload,"tampered");
        long auditedBytes=0; int progressCalls=0;
        QuarantineStore.PurgeBatchResult batchResult;
        using(var hold=File.Open(lockedPayload,FileMode.Open,FileAccess.Read,FileShare.Read)){
            batchResult=batchVault.PurgeSelected([[b1],[bLocked],[bCorrupt],[b4]],0,default,
                e=>auditedBytes+=e.SizeBytes,(done,total)=>progressCalls=done);
        }
        check(batchResult.Deleted==2&&batchResult.Locked==1&&batchResult.Unverified==1&&batchResult.Failed==0&&
              batchResult.NotProcessed==0&&batchResult.EntriesDeleted==2&&batchResult.Items.Length==4&&
              batchResult.Items[0].Status=="deleted"&&batchResult.Items[1].Status=="locked"&&
              batchResult.Items[2].Status=="unverified"&&batchResult.Items[3].Status=="deleted",
            "batch purge reports deleted, locked and unverified results honestly");
        check(auditedBytes>0&&progressCalls==4,"batch purge reports deleted bytes and progress");
        var remainingIds=batchVault.ListEntries().Select(e=>e.Id).OrderBy(x=>x).ToArray();
        check(remainingIds.SequenceEqual(new[]{bLocked.Id,bCorrupt.Id}.OrderBy(x=>x))&&
              !File.Exists(Path.Combine(batchVault.ItemsDirectory,b1.Id))&&
              !File.Exists(Path.Combine(batchVault.ItemsDirectory,b4.Id))&&
              File.Exists(lockedPayload)&&File.Exists(corruptPayload),
            "batch purge keeps failed payloads and removes only deleted ones");
        using(var cancelled=new System.Threading.CancellationTokenSource()){
            cancelled.Cancel();
            var cancelledGroups=batchVault.ListEntries().Select(e=>new[]{e}).ToArray();
            var stopped=batchVault.PurgeSelected(cancelledGroups,0,cancelled.Token);
            check(stopped.Deleted==0&&stopped.NotProcessed==2&&stopped.Items.All(i=>i.Status=="notProcessed")&&
                  batchVault.ListEntries().Length==2,
                "cancelled batch purge processes nothing and keeps payloads");
        }
        var final=batchVault.ListEntries().Select(e=>new[]{e}).ToArray();
        var finished=batchVault.PurgeSelected(final,0,default);
        check(finished.Deleted==1&&finished.Unverified==1&&finished.EntriesDeleted==1&&
              batchVault.ListEntries().Single().Id==bCorrupt.Id&&File.Exists(corruptPayload),
            "batch purge deletes the unlocked entry while tampered payload remains blocked");
        var fresh=MakeBatch("dup.txt");
        var dupGroup=new[]{fresh};
        var dupResult=batchVault.PurgeSelected([dupGroup,dupGroup],0,default);
        check(dupResult.Deleted==1&&dupResult.Failed==1&&dupResult.Items[1].Reason=="Duplicate quarantine group"&&
              batchVault.ListEntries().Length==1&&batchVault.ListEntries().Single().Id==bCorrupt.Id,
            "batch purge rejects duplicate groups without double deleting");

        // WebView2 recovery drain timeout prevents hang when an in-flight RPC does not finish
        int activeCalls=1;
        bool timedOut=!Shell.DrainActiveRequestsAsync(()=>false,()=>activeCalls,timeoutMs:80,pollMs:15).GetAwaiter().GetResult();
        check(timedOut,"WebView2 recovery drain times out cleanly on hung RPC instead of hanging forever");
        int transientCalls=2;
        bool drainedOk=Shell.DrainActiveRequestsAsync(()=>false,()=>transientCalls>0?--transientCalls:0,timeoutMs:500,pollMs:10).GetAwaiter().GetResult();
        check(drainedOk,"WebView2 recovery drain succeeds when active RPC completes within deadline");

        // Typed ToolPlan & HubPlan validation
        check(Shell.ToolPlan.TryParseVerb("purge14",out var pv,out int pd)&&pv==Shell.ToolVerb.Purge&&pd==14&&
              Shell.ToolPlan.TryParseVerb("copies",out var cv,out _)&&cv==Shell.ToolVerb.QuarantineCopies&&
              !Shell.ToolPlan.TryParseVerb("unknown",out _,out _)&&!Shell.ToolPlan.TryParseVerb(null,out _,out _),
            "Typed ToolPlan rejects unknown verbs and parses valid actions");
        check(Shell.HubPlan.TryParseAction("rollback",out var ha)&&ha==Shell.HubAction.Rollback&&
              !Shell.HubPlan.TryParseAction("bogus",out _)&&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Move,["not-a-scan-entry"])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Export,["export"]),
            "Typed HubPlan rejects unknown actions and mismatched row contracts");

        // Regression checks: hardlink quarantine breaks link cleanly, ProtectedPaths ancestor check, HoldDirectory trailing slash, human size & localized VSS parsing
        string hlDir=Directory.CreateDirectory(Path.Combine(dir,"hardlink-quarantine")).FullName;
        var hlVault=new QuarantineStore(Path.Combine(hlDir,"vault"));
        string hlOriginal=Path.Combine(hlDir,"orig.txt"),hlAlias=Path.Combine(hlDir,"alias.txt");
        File.WriteAllText(hlOriginal,"hardlink-payload-123");
        bool linkCreated=CreateHardLinkW(hlAlias,hlOriginal,IntPtr.Zero);
        if(linkCreated){
            var hlScan=FastScanner.Walk(hlDir,new ScanTotals(),default,false,false,DateTime.MinValue,false)
                .Single(e=>!e.Directory&&e.Path.Equals(hlOriginal,StringComparison.OrdinalIgnoreCase));
            File.SetAttributes(hlOriginal,FileAttributes.ReadOnly);
            try {
                reject(()=>hlVault.QuarantineFile(hlScan,null,QuarantineKind.DiskAnalyzer,default,allowHardLinks:true,allowReadOnly:true),
                    "Reject shared read-only attributes before mutation");
                check(File.GetAttributes(hlAlias).HasFlag(FileAttributes.ReadOnly),"Read-only sibling stays protected");
            } finally {File.SetAttributes(hlOriginal,FileAttributes.Normal);}
            using(var abort=new System.Threading.CancellationTokenSource()){
                bool cancelled=false;
                try {hlVault.QuarantineFile(hlScan,null,QuarantineKind.DiskAnalyzer,abort.Token,allowHardLinks:true,verifyReferences:abort.Cancel);}
                catch(OperationCanceledException){cancelled=true;}
                check(cancelled&&File.Exists(hlOriginal)&&File.Exists(hlAlias)&&!Directory.EnumerateFiles(hlVault.ItemsDirectory).Any(),
                    "Cancellation at hardlink commit preserves both names and removes staging");
            }
            var hlEntry=hlVault.QuarantineFile(hlScan,null,QuarantineKind.DiskAnalyzer,default,allowHardLinks:true);
            string hlPayload=Path.Combine(hlVault.ItemsDirectory,hlEntry.Id);
            check(!File.Exists(hlOriginal)&&File.Exists(hlAlias)&&File.Exists(hlPayload)&&
                  FileGuard.OpenRegularRead(hlPayload).Stream is var hlStream && DisposeTrue(hlStream),
                "Same-volume quarantine of hardlinked file copies+unlinks so vault payload has link count 1");
            hlVault.RestoreEntry(hlEntry.Id,default);
            check(File.Exists(hlOriginal)&&File.ReadAllText(hlOriginal)=="hardlink-payload-123",
                "Hardlinked file quarantined via copy+unlink restores cleanly");
        }
        string fakeProtectedRoot=Path.Combine(dir,"protected-parent","wsl-root");
        Directory.CreateDirectory(fakeProtectedRoot);
        var snap=new ProtectedPaths.ProtectedRootsSnapshot([fakeProtectedRoot],true,null);
        reject(()=>ProtectedPaths.EnsureDirectoryAllowed(Path.GetDirectoryName(fakeProtectedRoot),snap),
            "ProtectedPaths blocks ancestor directory containing a protected root");
        using(var heldTrailing=FileGuard.HoldDirectory(hlDir+@"\")){
            check(heldTrailing!=null,"FileGuard.HoldDirectory normalizes trailing backslash on non-root directory");
        }
        check(SystemStorageAnalyzer.TryParseHumanSize("1,024 MB",out long mb1024)&&mb1024==1024L*1024*1024&&
              SystemStorageAnalyzer.TryParseHumanSize("1 024 \u041c\u0411",out long ru1024)&&ru1024==1024L*1024*1024&&
              SystemStorageAnalyzer.TryParseHumanSize("2,5 Go",out long fr25)&&fr25==(long)(2.5*1024*1024*1024),
            "SystemStorageAnalyzer parses thousands separators and French Go units");
        foreach(var (unit,shift) in new[]{("Ko",10),("Mo",20),("Go",30),("To",40)})
            check(SystemStorageAnalyzer.TryParseHumanSize("1\u202f024\u00a0"+unit,out var bytesFr)&&bytesFr==(1024L<<shift),
                "French thin and nonbreaking space "+unit);
        string deVss="Schattenkopie-Speicherassoziation\r\n   F\u00fcr Volume: (C:)\\\\?\\Volume{00000000-0000-0000-0000-000000000001}\\\r\n   Schattenkopie-Speichervolume: (C:)\\\\?\\Volume{00000000-0000-0000-0000-000000000001}\\\r\n   Verwendeter Schattenkopie-Speicherbereich: 512 MB (1%)\r\n   Zugewiesener Schattenkopie-Speicherbereich: 1 GB (2%)\r\n   Maximaler Schattenkopie-Speicherbereich: UNBEGRENZT\r\n";
        var parsedDeVss=SystemStorageAnalyzer.ParseVssShadowStorage(deVss);
        check(parsedDeVss.Available&&parsedDeVss.Volumes.Count==1&&parsedDeVss.Volumes[0].Volume=="C:\\"&&
              parsedDeVss.Volumes[0].UsedBytes==512L*1024*1024&&parsedDeVss.Volumes[0].MaxUnbounded,
            "ParseVssShadowStorage parses German vssadmin output structurally");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLinkW(string lpFileName,string lpExistingFileName,IntPtr lpSecurityAttributes);
    static bool DisposeTrue(Stream s){s.Dispose();return true;}

    static void StressVault(string dir,Action<bool,string> check){
        var store=new QuarantineStore(Path.Combine(dir,"stress-vault"));
        FileGuard.CreateSettingsDirectory(store.RootDirectory);
        FileGuard.CreateSettingsDirectory(store.ItemsDirectory);
        var groups=new QuarantineEntry[15017][];
        byte[] content=[1,2,3];
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content));
        for(int i=0;i<groups.Length;i++){
            string id=Guid.NewGuid().ToString("N");
            File.WriteAllBytes(Path.Combine(store.ItemsDirectory,id),content);
            groups[i]=[new QuarantineEntry {
                Id=id,OriginalPath=Path.Combine(dir,id),Kind=QuarantineKind.DiskAnalyzer,
                SizeBytes=content.Length,FileCount=1,Sha256=hash,QuarantinedAtUtc=DateTime.UtcNow.ToString("O")
            }];
        }
        var manifest=new QuarantineManifest {Version=1,Entries=groups.Select(g=>g[0]).ToArray()};
        using(var file=new FileStream(FileGuard.CreateExclusiveNewFile(store.ManifestPath),FileAccess.Write))
            System.Text.Json.JsonSerializer.Serialize(file,manifest,LegacyJson.Options);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        using var cancel=new System.Threading.CancellationTokenSource();
        var stopped=store.PurgeSelected(groups,0,cancel.Token,progress:(done,_)=>{if(done==11)cancel.Cancel();});
        check(stopped.Deleted==11&&stopped.NotProcessed==15006&&store.ReadTotals().Count==15006,"vault stress cancellation checkpoint");
        int deleted=0;
        foreach(var chunk in groups.Skip(11).Chunk(4096)){
            var result=store.PurgeSelected(chunk,0,default);
            deleted+=result.Deleted;
            check(result.Deleted==chunk.Length,"vault stress verified batch");
        }
        check(deleted==15006&&store.ReadTotals().Count==0&&!Directory.EnumerateFiles(store.ItemsDirectory).Any(),"vault stress purge and resume");
        Console.WriteLine($"Vault stress 15017 groups, cancelled after 11, resumed {deleted} in {timer.ElapsedMilliseconds} ms");
    }
}
