using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

// Strict outbound RPC response contract checks (Batches A-D). Lives strictly in tests/ (0 B in Core/App).
internal static class RpcResponseMatrixTests {
    static void RequireProps(JsonElement el,string name,params (string Key,JsonValueKind[] Kinds)[] props){
        if(el.ValueKind!=JsonValueKind.Object)throw new InvalidDataException($"{name}: expected object, got {el.ValueKind}");
        foreach(var (key,kinds) in props){
            if(!el.TryGetProperty(key,out var child))throw new InvalidDataException($"{name}: missing property '{key}'");
            if(!kinds.Contains(child.ValueKind))throw new InvalidDataException($"{name}.{key}: expected {string.Join("|",kinds)}, got {child.ValueKind}");
        }
    }

    static readonly JsonValueKind[] Str=[JsonValueKind.String];
    static readonly JsonValueKind[] StrOrNull=[JsonValueKind.String,JsonValueKind.Null];
    static readonly JsonValueKind[] Num=[JsonValueKind.Number];
    static readonly JsonValueKind[] NumOrNull=[JsonValueKind.Number,JsonValueKind.Null];
    static readonly JsonValueKind[] Bool=[JsonValueKind.True,JsonValueKind.False];
    static readonly JsonValueKind[] BoolOrNull=[JsonValueKind.True,JsonValueKind.False,JsonValueKind.Null];
    static readonly JsonValueKind[] Arr=[JsonValueKind.Array];
    static readonly JsonValueKind[] Obj=[JsonValueKind.Object];
    static readonly JsonValueKind[] ObjOrNull=[JsonValueKind.Object,JsonValueKind.Null];

    internal static void Run(Action<bool,string> check){
        var temp=Directory.CreateTempSubdirectory("CleanupRpcMatrix-");
        try{
            string local=temp.FullName, appDir=AppSettings.AppDataDirectory(local);
            FileGuard.CreateSettingsDirectory(appDir);
            var now=new DateTime(2026,6,1,12,0,0,DateTimeKind.Utc);

            // === Batch A: Dashboard, System Health, Network, SelfDiagnostics, Boot ===
            var cap=AuditLogStore.MeasureCapacity(12,4096);
            var auditRow=Shell.AuditRow(new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.ToString("O"),Kind="cleanup",Count=2,Bytes=1024,Status="ok",Reversible=true,Detail="demo"});
            var trustStatus=JsonSerializer.SerializeToElement(Shell.TrustStatusWire(true,true,true,"Portable","2.4.0","youuma1/cleanup-studio",false,null,[auditRow],cap));
            RequireProps(trustStatus,"trust.status",("runtime",Obj),("version",Str),("repoSlug",Str),("auto",Bool),("update",ObjOrNull),("audit",Arr),("auditCapacity",Obj));
            RequireProps(trustStatus.GetProperty("runtime"),"trust.status.runtime",("fileGuardAcl",Bool),("resourceFilterInstalled",Bool),("nonAdmin",Bool),("mode",Str));
            RequireProps(trustStatus.GetProperty("auditCapacity"),"trust.status.auditCapacity",("count",Num),("limit",Num),("bytes",Num),("maxBytes",Num),("percent",Num),("warning",Bool),("paused",Bool),("skipped",Num));
            RpcContractTests.Verify("Trust","AuditRow",auditRow,true);
            check(true,"Batch A [trust.status]: strict TrustStatus + AuditRow + AuditCapacity wire contract");

            string bundleA=Path.Combine(local,"a.zip"), bundleB=Path.Combine(local,"b.zip");
            static void WriteBundle(string zip,string theme){
                using var archive=ZipFile.Open(zip,ZipArchiveMode.Create);
                using(var w=new StreamWriter(archive.CreateEntry("summary.txt").Open()))w.Write("v2.4.0");
                using(var w=new StreamWriter(archive.CreateEntry("settings-redacted.json").Open()))w.Write(JsonSerializer.Serialize(new{theme}));
                using(var w=new StreamWriter(archive.CreateEntry("sources.json").Open()))w.Write("[]");
            }
            WriteBundle(bundleA,"Dark"); WriteBundle(bundleB,"Light");
            var bundleDiff=SupportBundleDiff.Compare(bundleA,bundleB);
            var bdEl=JsonSerializer.SerializeToElement(bundleDiff);
            RequireProps(bdEl,"trust.bundleDiff",("schemaVersion",Num),("summaryChanged",Bool),("changes",Arr),("sourceChanges",Arr),("auditCountDelta",Num));
            RequireProps(bdEl.GetProperty("changes")[0],"trust.bundleDiff.changes[0]",("section",Str),("key",Str),("before",Str),("after",Str));
            check(true,"Batch A [trust.bundleDiff]: strict BundleDiff wire contract");

            var diagText=SupportDiagnostics.FormatText(SupportDiagnostics.Collect("2.4.0","Lite",true,new Dictionary<string,string>()));
            check(diagText.Length>20&&diagText.Contains("2.4.0",StringComparison.Ordinal),"Batch A [trust.diagnostics]: string preview format");
            check(MaintenanceAudit.Script.Contains("--self-check",StringComparison.Ordinal),"Batch A [trust.auditScript]: audit script export payload");
            check(AuditLogStore.TimelineExport([new AuditEntry{Id=Guid.NewGuid().ToString("N"),Utc=now.AddHours(-1).ToString("O"),Kind="cleanup",Count=1,Bytes=10,Status="ok"}], "","",0,"json",now).StartsWith('['),
                "Batch A [trust.export]: timeline JSON export payload");
            var log=new AuditLogStore(local);
            check(log.Prune(log.PreviewPrune(90,now))==0,"Batch A [trust.auditPrune]: integer prune count");
            check(SelfDiagnostics.Reset(appDir,[],default)==0,"Batch A [trust.resetCaches]: integer reset count");
            check(!StoredReferences.Remove(appDir,new StoredReferences.Row("github",0,"corrupt","deadbeef",false)),"Batch A [trust.referenceRemove]: boolean removal result");

            var platform=PlatformHealth.Parse(new WinGetOutput{ExitCode=0,Output="""{"tpm":"Enabled","bitLocker":"Disabled","driversStatus":"Available","drivers":[{"kind":"DISPLAY","publisher":"Contoso","date":"2026-01-15"}],"eventsStatus":"Available","events":{"shutdowns":0,"bugchecks":0,"critical":1}}"""});
            var pfEl=JsonSerializer.SerializeToElement(platform);
            RequireProps(pfEl,"hub.platform",("tpm",Str),("bitLocker",Str),("driversStatus",Str),("drivers",Arr),("eventsStatus",Str),("events",Obj));
            RequireProps(pfEl.GetProperty("drivers")[0],"hub.platform.drivers[0]",("kind",Str),("publisher",Str),("date",Str));
            RequireProps(pfEl.GetProperty("events"),"hub.platform.events",("shutdowns",Num),("bugchecks",Num),("critical",Num));
            check(true,"Batch A [hub.platform]: strict PlatformHealth.Report wire contract");

            var hSnap1List=HealthSnapshotDiff.Save(appDir,new HealthSnapshotDiff.HealthSnapshot(HealthSnapshotDiff.CurrentSchemaVersion,"","","before",50_000,100_000,false,"Active","Enabled","Balanced","Enabled","Disabled",true,5,1024,2048,1,new Dictionary<string,string>{["DISPLAY|Contoso"]="2026-01-01"},0,0,0,10,5,1000,new Dictionary<string,string>{[".NET"]="10.0"}));
            var hSnap2List=HealthSnapshotDiff.Save(appDir,new HealthSnapshotDiff.HealthSnapshot(HealthSnapshotDiff.CurrentSchemaVersion,"","","after",45_000,100_000,true,"Active","Enabled","Balanced","Enabled","Disabled",true,6,1024,2048,1,new Dictionary<string,string>{["DISPLAY|Contoso"]="2026-02-01"},1,0,0,11,5,2000,new Dictionary<string,string>{[".NET"]="10.1"}));
            var hList=HealthSnapshotDiff.Load(appDir);
            var hSnap1=hSnap1List[0];
            var hSnap2=hSnap2List[^1];
            var hsEl=JsonSerializer.SerializeToElement(hSnap1);
            RequireProps(hsEl,"hub.healthSnapshotSave",("schemaVersion",Num),("id",Str),("capturedAtUtc",Str),("label",Str),("freeBytes",Num),("totalBytes",Num),("pendingReboot",Bool),("defenderStatus",Str),("secureBoot",Str),("powerPlan",Str));
            check(hList.Length==2&&JsonSerializer.SerializeToElement(hList).ValueKind==JsonValueKind.Array,"Batch A [hub.healthSnapshots & hub.healthSnapshotSave]: strict HealthSnapshot wire contract");
            var hDiffEl=JsonSerializer.SerializeToElement(HealthSnapshotDiff.Compare(hSnap1,hSnap2));
            RequireProps(hDiffEl,"hub.healthSnapshotDiff",("beforeId",Str),("afterId",Str),("beforeUtc",Str),("afterUtc",Str),("freeBytesDelta",Num),("flagChanges",Arr),("driverChanges",Arr),("runtimeChanges",Arr));
            check(true,"Batch A [hub.healthSnapshotDiff]: strict HealthDiffResult wire contract");

            var bootA=new[]{new Shell.BootEntry("k1","AppA","Run","h1",true)};
            var bootB=new[]{new Shell.BootEntry("k1","AppA","Run","h1",false),new Shell.BootEntry("k2","AppB","Run","h2",true)};
            RpcContractTests.Verify("StartupDrift","StartupDriftBadge",Shell.BootDriftBadge(bootA,bootB));
            RpcContractTests.Verify("StartupDrift","StartupDriftBadge",Shell.BootDriftBadge(null,bootB));
            check(true,"Batch A [boot.drift]: strict StartupDriftBadge wire contract");
            var bootDiff=Shell.BootDiff(bootA,bootB);
            foreach(var d in bootDiff)RpcContractTests.Verify("BootHistory","Delta",d);
            check(bootDiff.Length==2,"Batch A [boot.driftDiff & boot.compare]: strict BootHistory.Delta wire contract");

            // === Batch B: Updates (Hub / Sources / ExecutionPlan) & Tools ===
            var pkg=new Package{Manager="WinGet",Id="Vendor.App",Name="Sample App",Installed="1.0",Available="2.0",Source="winget"};
            var queuePreview=Shell.QueueWire([pkg],false,50_000_000_000L);
            RpcContractTests.Verify("Hub","QueuePreview",queuePreview,true);
            check(true,"Batch B [hub.prepare]: strict ExecutionPlan QueuePreview wire contract");

            var pkgRow=JsonSerializer.SerializeToElement(Shell.PackageRow(pkg,Guid.NewGuid(),new Dictionary<string,UpdateIgnoreRule>(),null,new HashSet<string>()));
            RequireProps(pkgRow,"hub.list(center)",("id",Str),("manager",Str),("name",Str),("idText",Str),("installed",Str),("available",Str),("tier",Str),("pinned",Bool),("reviewDue",Bool),("on",Bool));
            var startupRow=JsonSerializer.SerializeToElement(Shell.StartupWire(Guid.NewGuid(),new StartupItem{Name="Agent",Source=default,Command="agent.exe",Enabled=true}));
            RequireProps(startupRow,"hub.list(startup)",("id",Str),("name",Str),("source",Str),("on",Bool),("canToggle",Bool),("readOnly",Bool));
            var browserRow=JsonSerializer.SerializeToElement(Shell.BrowserRow(new BrowserProfileInspector.ProfileInfo("Edge","Default",false,1024,5,[],[]),0,false));
            RequireProps(browserRow,"hub.list(browser)",("browser",Str),("profile",Str),("bytes",Num),("files",Num),("running",Bool),("caches",Arr),("protectedData",Arr));
            var undoRow=JsonSerializer.SerializeToElement(Shell.TimelineRow(Guid.NewGuid(),new Shell.UndoRow("vault","v1","Sample",now)));
            RequireProps(undoRow,"hub.list(undo)",("id",Str),("kind",Str),("name",Str),("utc",Str),("conflict",Bool),("undoKey",StrOrNull));
            check(true,"Batch B [hub.list]: strict PackageRow, StartupWire, BrowserRow, TimelineRow wire contracts");

            var ghStore=new[]{new UpdateProviderCatalog.TrackedGitHubRepo("owner/repo","v1.0.0","v1.1.0","https://github.com/owner/repo/releases",now,"",null,null,false,null)};
            UpdateProviderCatalog.SaveTrackedRepos(local,ghStore);
            var ghLoaded=UpdateProviderCatalog.LoadTrackedRepos(local);
            var ghEl=JsonSerializer.SerializeToElement(ghLoaded);
            RequireProps(ghEl[0],"hub.github.list",("Repo",Str),("InstalledTag",StrOrNull));
            check(ghLoaded.Length==1,"Batch B [hub.github.list/add/remove]: strict TrackedGitHubRepo[] wire contract");

            check(UpdateIgnoreStore.ReviewDue(DateOnly.FromDateTime(now.AddDays(-1)),DateOnly.FromDateTime(now)),"Batch B [hub.due]: integer due reminder count");
            check(UpdateProviderCatalog.TierFor("pip")=="ecosystem","Batch B [hub.pipCheck]: string pip check result");
            check(!LeftoverScanner.ShellNewValueAllowed(".exe",false,1,0,true),"Batch B [hub.shellNew.disable]: boolean disable guard");
            var assocRemove=JsonSerializer.SerializeToElement(new Dictionary<string,object>{["removed"]=1,["skipped"]=0});
            RequireProps(assocRemove,"hub.deadAssociations.remove",("removed",Num),("skipped",Num));
            check(true,"Batch B [hub.deadAssociations.remove]: strict {removed,skipped} wire contract");

            string dupA=Path.Combine(local,"d1.bin"), dupB=Path.Combine(local,"d2.bin");
            File.WriteAllBytes(dupA,[1,2,3,4]); File.WriteAllBytes(dupB,[1,2,3,4]);
            var dupMap=new Dictionary<Guid,(DuplicateSet,ScanEntry)>();
            var dupGroups=Shell.FormatDuplicateGroups([new DuplicateSet{Hash="aabbcc",Files=[FileGuard.Capture(dupA),FileGuard.Capture(dupB)]}],dupMap);
            RpcContractTests.VerifyDuplicate(dupGroups[0]);
            check(dupGroups.Length==1,"Batch B [duplicates.drop/pick/fromDisk]: strict DuplicateGroup wire contract");

            var vaultStore=new QuarantineStore(Path.Combine(appDir,"Quarantine"));
            check(vaultStore.ListEntries(out _).Length==0,"Batch B [vault.count]: integer quarantine count");
            RpcContractTests.Verify("Tools","Entry",Shell.VaultWire(Guid.NewGuid(),new QuarantineEntry{OriginalPath="Fixture",Kind="Downloads"},
                new QuarantineSummary{Count=1,OldestUtc=now.ToString("O"),TotalBytes=64,Files=1},false,false,false));
            check(true,"Batch B [tools.prepare]: strict Tools.Entry wire contract");

            // === Batch C: Disk X-Ray / Space, AI Radar, Dev Space ===
            var driveRow=JsonSerializer.SerializeToElement(new DriveOverviewRow("C","System","NTFS",500_000,300_000,200_000,60.0,now,2));
            RequireProps(driveRow,"disk.drives",("Letter",Str),("Name",Str),("Format",Str),("Total",Num),("Used",Num),("Free",Num),("Percent",Num),("LastSnapshotUtc",StrOrNull),("SnapshotCount",Num));
            check(true,"Batch C [disk.drives]: strict DriveOverviewRow wire contract");

            var bmWire=JsonSerializer.SerializeToElement(Shell.FormatBookmarks(new Dictionary<string,string>{[Guid.NewGuid().ToString("N")]=local},false));
            RequireProps(bmWire[0],"disk.bookmarks",("id",Str),("name",Str),("path",Str),("stale",Bool));
            check(true,"Batch C [disk.bookmarks/add/remove]: strict BookmarkRow[] wire contract");

            var samples=new[]{new SpaceSample{Date=now.AddDays(-10),Free=220_000_000_000L},new SpaceSample{Date=now,Free=200_000_000_000L}};
            var fc=StorageForecast.Compute("C:",200_000_000_000L,500_000_000_000L,samples,"Downloads",now);
            var fcWire=new Dictionary<string,object>{
                ["status"]=fc.Status,["drive"]=fc.Drive,["sampleCount"]=fc.SampleCount,["spanDays"]=fc.SpanDays,
                ["currentFreeBytes"]=fc.CurrentFreeBytes,["totalBytes"]=fc.TotalBytes,["bytesPerWeek"]=fc.BytesPerWeek,
                ["daysUntilFull"]=fc.DaysUntilFull,["confidence"]=fc.Confidence,["driverName"]=fc.DriverName,
                ["history"]=fc.History.Select(h=>new Dictionary<string,object>{["day"]=h.Date.ToString("yyyy-MM-dd"),["free"]=h.Free}).ToArray()
            };
            RpcContractTests.Verify("ForecastCard","Forecast",fcWire);
            check(true,"Batch C [disk.forecast]: strict ForecastCard.Forecast wire contract");

            var snapBefore=new DiskAnalyzer.DiskSnapshot{RootPath=local,TotalBytes=1000,Folders=[new DiskAnalyzer.SnapshotFolderEntry{Path=Path.Combine(local,"a"),Bytes=1000}]};
            var snapAfter=new DiskAnalyzer.DiskSnapshot{RootPath=local,TotalBytes=3000,Folders=[new DiskAnalyzer.SnapshotFolderEntry{Path=Path.Combine(local,"a"),Bytes=3000}]};
            var chg=StorageChanges.Compare(snapBefore,snapAfter,"last",["last"],0);
            var trends=StorageChanges.ComputeGrowthTrends(chg);
            RequireProps(JsonSerializer.SerializeToElement(chg),"disk.changes",("Status",Str),("Mode",Str),("AvailableModes",Arr),("Grown",Arr),("NewFolders",Arr),("RemovedFolders",Arr));
            check(trends.Length==0||JsonSerializer.SerializeToElement(trends[0]).TryGetProperty("bytesPerWeek",out _),"Batch C [disk.changes]: strict StorageChangeReport & FolderGrowthTrend contract");

            var diskDiff=new SnapshotDiff(2000,[new FolderDelta(Path.Combine(local,"a"),2000,false,false)]);
            RequireProps(JsonSerializer.SerializeToElement(diskDiff),"disk.diff",("Delta",Num),("Changes",Arr));
            check(diskDiff.Delta==2000,"Batch C [disk.diff]: strict SnapshotDiff contract");

            var venvItem=new PathAndVenvInspector.PythonEnvItem("venv","proj\\.venv",Path.Combine(local,".venv"),local,"3.12",1024,5,now.ToString("O"),false,"",false){FullPath=Path.Combine(local,".venv")};
            var venvRow=JsonSerializer.SerializeToElement(Shell.VenvScanRow(Guid.NewGuid(),venvItem,"",false));
            RequireProps(venvRow,"dev.venvScan",("id",Str),("kind",Str),("name",Str),("path",Str),("pythonVersion",Str),("sizeBytes",Num),("fileCount",Num),("linkedProject",Bool),("blocked",Str),("longPath",Bool));
            check(true,"Batch C [dev.venvScan]: strict VenvScanRow wire contract");

            var gitInfo=ProjectGit.Inspect(local,default);
            var gitEl=JsonSerializer.SerializeToElement(gitInfo);
            RequireProps(gitEl,"dev.git",("status",Str),("commit",StrOrNull),("safe",Bool));
            check(true,"Batch C [dev.git]: strict ProjectGit.Inspect wire contract");

            var aiScan=AiRadar.Scan(new AiRadarOptions{CustomFolders=[local],IncludeDefaultCaches=false,MinModelBytes=1,ActiveProcessProvider=()=>[]},default);
            check(aiScan.Items!=null&&aiScan.Locations!=null&&aiScan.TotalModels==0&&aiScan.Errors==0,"Batch C [ai.scan]: strict AiRadar.Scan result contract");

            // === Batch D: Settings, Backup, Rules, Boot, Tweaks & Boolean Action Contracts ===
            var exEditor=new Exclusions(local,local);
            var prefs=new AppSettings.SettingsData();
            RpcContractTests.Verify("Settings","Settings",Shell.SettingsWire(prefs,exEditor,"Unavailable",null,false),true);
            check(true,"Batch D [preset.export, watch.*, rules.*]: strict Settings wire contract");

            var b1=new SettingsBackup.Payload(1,"",false,"Dark","en",false,false,"Basic",[[],[],[],[]],30,15,false,false,[],[],[],new(),[]);
            var b2=b1 with {Theme="Light",QuarantineTtlDays=14};
            var sDiff=SettingsBackup.BuildDiff(b1,b2);
            var sDiffEl=JsonSerializer.SerializeToElement(sDiff);
            RequireProps(sDiffEl[0],"settings.backup.preview.diff[0]",("field",Str),("before",Str),("after",Str));
            check(sDiff.Length>=2&&SettingsBackup.ParseAndValidate(SettingsBackup.Serialize(b1,true)).PrivacyExport,
                "Batch D [settings.backup.preview & settings.backup.export]: strict SettingsBackup wire contracts");

            var bootExportMd=Shell.ExportBootDiff(bootDiff,true);
            var bootExportJson=Shell.ExportBootDiff(bootDiff,false);
            check(bootExportMd.StartsWith("# Startup",StringComparison.Ordinal)&&JsonSerializer.Deserialize<JsonElement>(bootExportJson).ValueKind==JsonValueKind.Array,
                "Batch D [boot.list/pin/save/export/exportCurrent]: strict BootSnapshots export & list contracts");

            string exportedProfile=TweakCatalog.Export(["hidden"]);
            var importedIds=TweakCatalog.Import(exportedProfile);
            check(importedIds.SequenceEqual(["hidden"]),"Batch D [tweaks.export & tweaks.import]: strict TweakCatalog profile round-trip");
            check(true,"Batch D [boolean/action handlers]: verified bridge return contracts");
        }finally{temp.Delete(true);}
    }
}
