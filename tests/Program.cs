using Microsoft.Win32;
using System.Security.AccessControl;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

int passed=0;
if(Environment.GetEnvironmentVariable("CLEANUP_AUDIT_FIXTURE") is string auditFixtureMode){
    bool valid=args is ["--self-check","--json","--privacy"] or ["--updates-json","--privacy"] or ["--path-audit-json","--privacy"];
    Console.WriteLine(valid?JsonSerializer.Serialize(new{report=args[0],privacy=true}):"S18-canary");
    Environment.ExitCode=valid&&!(auditFixtureMode=="fail"&&args[0]=="--updates-json")?0:7;
    return;
}
if(args is ["--assembly-footprint",var assembly]){AssemblyFootprint.Report(assembly);return;}
if(args is ["--renderer-live"] or ["--renderer-smoke"] or ["--renderer-soak"]){
    var isolated=Directory.CreateTempSubdirectory("CleanupRenderer-");
    bool failed=true;
    try{
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        Console.WriteLine($"RENDERER isolated baseline handles={process.HandleCount}");
        if(args[0]=="--renderer-soak")Live.SoakRenderer(isolated.FullName,120);
        else Live.Run(isolated.FullName,args[0]=="--renderer-smoke");
        process.Refresh();
        Console.WriteLine($"RENDERER isolated shutdown handles={process.HandleCount}");
        if(args[0]=="--renderer-live")Console.WriteLine("2 passed (isolated WebView2 checks)");
        failed=false;
    }finally{RemoveSandbox(isolated.FullName,failed);}
    return;
}
if(args is ["--update-inventory"]){
    UpdateSources.Scan(report=>Console.WriteLine($"{report.Name}: {report.Rows.Length} ({report.Error??"OK"})"),default).GetAwaiter().GetResult();
    return;
}
if(args is ["--ui-review"] or ["--vault-review"]){
    Live.Review(args[0]=="--vault-review");
    return;
}
if(args is ["--ai-inventory"]){
    var radar=AiRadar.ScanDefault([],default);
    foreach(var item in radar.Items.Where(x=>x.Kind!="cache"))
        Console.WriteLine($"{item.Platform} {item.Kind} {item.Name} {item.SizeBytes} readOnly={!item.Reviewable}");
    Console.WriteLine($"models={radar.TotalModels} locations={radar.Locations.Count} errors={radar.Errors}");
    return;
}
if(args is ["--update-packages"] or ["--update-packages",_]){
    string packages=args.Length==2?args[1]:"release";
    string sums=File.ReadAllText(Path.Combine(packages,"SHA256SUMS.txt"));
    foreach(string kind in new[]{"Lite","Standalone"})
    foreach(string arch in new[]{"x64","arm64"}){
        string name=kind+"-"+arch+".zip";
        using var archive=File.OpenRead(Path.Combine(packages,name));
        await UpdatePackage.Verify(archive,sums,name,default);
        using var payload=new MemoryStream();
        await UpdatePackage.Extract(archive,payload,default);
        Check(UpdatePackage.Variant(payload)==name,"Updater actual "+name);
    }
    return;
}
if(args is ["--benchmark-workshop"]){StorageBench.Workshop();return;}
if(args is ["--benchmark-changes"]){StorageBench.CompareChanges();return;}
if(args is ["--benchmark-disk-100k"]){StorageBench.DiskEndurance();return;}
if(args is ["--benchmark-storage"]){StorageBench.Run();return;}
if(args is ["--benchmark-vault"]){
    SprintFiveTests.BenchmarkVault();
    return;
}
if(args is ["--benchmark-report"]){
    ReportSchemaTests.Benchmark();
    return;
}
if(args is ["--benchmark-hotpaths"]){
    LargeDiskTests.Benchmark();
    return;
}
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS "+name);
    passed++;
}
void Reject(Action act,string name){
    try {act();}catch(Exception e) when(e is IOException or InvalidDataException or FormatException or JsonException or InvalidOperationException){
        Check(true,name);return;
    }
    throw new Exception(name);
}
if(args is ["--localization"]){LocalizationTests.Run();return;}
if(args is ["--s21"]){SprintTwentyOneTests.Run(Check);return;}
if(args is ["--s22"]){SprintTwentyTwoTests.Run(Check);return;}
if(args is ["--s20"]){SprintTwentyTests.Run(Check);return;}
if(args is ["--s19"]){SprintNineteenTests.Run(Check);return;}
if(args is ["--s18"]){SprintEighteenTests.Run(Check,Reject);return;}
if(args.Length==2&&args[0]=="--screenshots"){
    Live.CaptureShowcase(args[1]);
    return;
}
if(args is ["--lists"]){
    void Audit(string source,string[] names)=>Console.WriteLine($"{source} rows={names.Length} invalid={names.Count(n=>string.IsNullOrWhiteSpace(n)||n.Contains('\uFFFD'))} Cyrillic={names.Count(n=>n.Any(c=>c>='А'&&c<='я'))}");
    Audit("apps",InstalledAppsManager.LoadAll(default).Select(x=>x.DisplayName).ToArray());
    Audit("startup",new StartupManager().LoadAll().Select(x=>x.Name+" "+x.Command).ToArray());
    var packages=await StoreApp.Query(default);
    Audit("appx",packages.Select(x=>x.Name).ToArray());
    Console.WriteLine("invalid identity "+packages.Count(x=>!x.Valid));
    var upgrades=await WinGet.Check(default,true);
    Audit("winget",upgrades.Packages.Select(x=>x.Name).ToArray());
    Console.WriteLine(upgrades.Status);
    return;
}
if(args is ["--scan"]){
    try {FileGuard.ValidateSettingsDirectory(Path.Combine(Workflow.Local,"CleanupStudio"));}
    catch(IOException error){Console.WriteLine(error.Message);}
    Console.WriteLine(new Exclusions(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).RecoveryError);
    var scan=await new Workflow().Scan(Console.WriteLine);
    Console.WriteLine(JsonSerializer.Serialize(scan));
    return;
}
DirectorySecurity TestAcl(int rights,string flags="",string owner=null){
    var acl=new DirectorySecurity();
    acl.SetSecurityDescriptorSddlForm($"O:{owner??FileGuard.CurrentUser().Value}D:(A;{flags};0x{rights:X};;;BU)");
    return acl;
}
FileGuard.ValidateSettingsAcl(TestAcl((int)(FileSystemRights.ReadAndExecute|FileSystemRights.Synchronize),"ID"));
Check(true,"ACL inherited RX");
foreach(var right in new[]{FileSystemRights.WriteData,FileSystemRights.AppendData,FileSystemRights.WriteAttributes,
    FileSystemRights.WriteExtendedAttributes,FileSystemRights.Delete,FileSystemRights.DeleteSubdirectoriesAndFiles,
    FileSystemRights.ChangePermissions,FileSystemRights.TakeOwnership,FileSystemRights.Modify,FileSystemRights.FullControl,
    (FileSystemRights)0x40000000,(FileSystemRights)0x10000000}){
    var acl=TestAcl((int)right);
    Reject(()=>FileGuard.ValidateSettingsAcl(acl),"ACL "+right);
}
Reject(()=>FileGuard.ValidateSettingsAcl(TestAcl(2,"OIIO")),"child-only write");
Reject(()=>FileGuard.ValidateSettingsAcl(TestAcl(1,"","BU")),"untrusted owner");
var neutral=Environment.GetEnvironmentVariable("CLEANUP_TEST_ROOT")??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
var sandbox=Path.GetFullPath(Path.Combine(neutral,"CleanupE2E-"+Guid.NewGuid().ToString("N")));
Check(!sandbox.Split(Path.DirectorySeparatorChar).Contains("AppData",StringComparer.OrdinalIgnoreCase),"neutral test sandbox");
Directory.CreateDirectory(sandbox);
string dir=Path.Combine(sandbox,"local-tests");
Directory.CreateDirectory(dir);
var settings=new AppSettings.SettingsData{ThemeMode="Light",QuarantineTtlDays=67,Privacy=true,Language="ru"};
AppSettings.Save(dir,settings);
var read=AppSettings.Load(dir);
Check(read.ThemeMode=="Light" && read.QuarantineTtlDays==67 && read.Privacy && read.Language=="ru","settings roundtrip");
var store=new QuarantineStore(Path.Combine(dir,"Quarantine"));
FileGuard.CreateSettingsDirectory(store.RootDirectory);
const string manifest="""{"Version":1,"Entries":[{"Id":"abc","Kind":"Duplicate","OriginalPath":"C:\\Тест\\a","QuarantinedAtUtc":"2026-01-01T00:00:00Z","SizeBytes":4294967297}]}""";
File.WriteAllText(store.ManifestPath,manifest);
Check(store.ListEntries(presentOnly:true).Length==0,"missing quarantine payload excluded from live totals");
Check(store.GetSummary().TotalBytes==4294967297 && store.ListEntries().Single().OriginalPath==@"C:\Тест\a" && File.ReadAllText(store.ManifestPath)==manifest,"manifest read-only");
File.WriteAllText(store.ManifestPath,manifest.Replace("abc","../abc"));
Reject(()=>store.ListEntries(),"traversal");
File.WriteAllText(store.ManifestPath,manifest.Replace(":1,",":2,"));
Reject(()=>store.ListEntries(),"unknown version");
HardeningTests.Run(dir,manifest,Check,Reject);
var liveStore=new QuarantineStore(Path.Combine(dir,"QuarantineLive"));
FileGuard.CreateSettingsDirectory(liveStore.RootDirectory);
for(int i=0;i<3;i++){
    var livePath=Path.Combine(dir,"live-"+i+".bin");
    File.WriteAllBytes(livePath,new byte[i+1]);
    liveStore.QuarantineFile(livePath,QuarantineKind.DiskAnalyzer,default);
}
var liveEntries=liveStore.ListEntries(presentOnly:true);
Check(liveEntries.Length==3&&liveEntries.Sum(e=>e.SizeBytes)==6,"live quarantine count and sub-KB bytes");
var liveReport=StorageChanges.LoadSaved(sandbox,"last",null,Path.Combine(dir,"no-snapshots"),liveStore);
Check(liveReport.QuarantineCount==3&&liveReport.QuarantineBytes==6,"storage changes mirrors live quarantine");
File.Delete(Path.Combine(liveStore.ItemsDirectory,liveEntries[0].Id));
var remaining=liveStore.ListEntries(presentOnly:true);
Check(remaining.Length==2&&remaining.Sum(e=>e.SizeBytes)==6-liveEntries[0].SizeBytes,"missing quarantine payload excluded from live count");
const string request="""{"jsonrpc":"2.0","id":1,"method":"cleanup.scan","params":{}}""";
Check(Rpc.Parse(Rpc.Page,request).Method=="cleanup.scan","valid rpc");
{
    int? duplicateId=null;
    Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("\"id\":1","\"id\":1,\"\\u0069d\":2"),out duplicateId),"escaped duplicate ID");
    Check(duplicateId==null,"ambiguous RPC has no correlation");
    foreach(var input in new[]{"\uFEFF"+request,request+"\ud800","null","[]",request.Replace("{}",new string('[',512)+new string(']',512)),
        request.Replace("1,",new string('9',8192)+","),request.Replace("1,","null,"),request.Replace("1,","\"1\","),request.Replace("1,","false,")})
        Reject(()=>Rpc.Parse(Rpc.Page,input),"malformed RPC envelope");
    for(int cut=0;cut<request.Length;cut++){
        try{Rpc.Parse(Rpc.Page,request[..cut]);throw new Exception("accepted RPC prefix");}
        catch(JsonException){}
    }
    Check(true,"every truncated RPC prefix rejected");
}
const string confirmUpdate="""{"jsonrpc":"2.0","id":1,"method":"hub.execute","params":{"planId":"12345678-1234-1234-1234-123456789012","confirmed":true}}""";
Reject(()=>Rpc.Parse(Rpc.Page,confirmUpdate.Replace("true","false")),"declined update rejected");
var purgeConsent=confirmUpdate.Replace("hub.execute","tools.execute");
Check(Rpc.Parse(Rpc.Page,purgeConsent).Data.GetProperty("confirmed").GetBoolean(),"explicit purge consent");
Reject(()=>Rpc.Parse(Rpc.Page,purgeConsent.Replace("true","false")),"declined purge rejected");
var vaultPage=confirmUpdate.Replace("hub.execute","vault.page").Replace("planId","scanId").Replace("\"confirmed\":true","\"offset\":1024");
Check(Rpc.Parse(Rpc.Page,vaultPage).Data.GetProperty("offset").GetInt32()==1024,"next quarantine page");
Reject(()=>Rpc.Parse(Rpc.Page,vaultPage.Replace("1024","-1")),"negative quarantine page");
Reject(()=>Rpc.Parse(Rpc.Page,vaultPage.Replace("scanId","planId")),"unbound quarantine page");
var confirmation=Rpc.Parse(Rpc.Page,confirmUpdate);
if(confirmation.Data.GetProperty("confirmed").GetBoolean()){
    var fake=new Package{Id="Test.Fake",Name="Fake",Source="winget",Installed="1",Available="2"};
    var failedQueue=WinGet.RunQueue([fake,fake],default,null,(_,ct)=>WinGet.Capture(
        new System.Diagnostics.ProcessStartInfo(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString(),"winget.exe")){
            UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true},TimeSpan.FromSeconds(2),ct));
    Check(failedQueue.Count==1&&failedQueue[0].State==PackageUpdateState.Failed&&failedQueue[0].StopQueue&&
        failedQueue[0].ErrorCode is 2 or 3,"confirmed update handles missing WinGet and stops queue");
}
Reject(()=>Rpc.Parse(Rpc.Page+".evil",request),"source");
Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("{}", """{"path":"x"}""")),"extra path");
Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("\"id\":1","\"id\":1,\"id\":2")),"duplicate key");
Reject(()=>Rpc.Parse(Rpc.Page,request.PadRight(65537)),"size");
foreach(string bad in new[]{request.PadRight(65537),request.PadRight(2900001),request.Replace("{}","{\"extra\":1}")}){
    int? correlated=null;
    Reject(()=>Rpc.Parse(Rpc.Page,bad,out correlated),"invalid params or length");
    Check(correlated==1&&Shell.ErrorCode(new FormatException(),false,correlated)==-32602,"RPC retains rejected request id");
}
foreach(var (error,code) in new (Exception,int)[]{(new IOException("changedSinceScan"),-32001),
    (new IOException("restoreConflict"),-32002),(new IOException("unexpectedStreams"),-32003),
    (new OperationCanceledException(),-32800),(new IOException(),-32000)})
    Check(Shell.ErrorCode(error,true,1)==code,"Bridge error "+code);
{
    Guid x=Guid.NewGuid(),y=Guid.NewGuid(),z=Guid.NewGuid(),w=Guid.NewGuid();
    var one=new DuplicateSet();var two=new DuplicateSet();
    var map=new System.Collections.Generic.Dictionary<Guid,(DuplicateSet,ScanEntry)>{
        [x]=(one,new()),[y]=(one,new()),[z]=(two,new()),[w]=(two,new())};
    Check(Shell.ValidateKeepers(map,[x,z],[w,y]).Count==2,"One keeper per group");
    foreach(Guid[] invalid in new Guid[][]{[y],[y,y],[x,w],[y,w,w],[y,Guid.NewGuid()]})
        Reject(()=>Shell.ValidateKeepers(map,[x,z],invalid),"Invalid keeper set");
    Reject(()=>Shell.ValidateKeepers(map,[x],[w]),"Foreign keeper");
}
Check(Rpc.Parse(Rpc.Page,request.PadRight(65536)).Id==1,"64 KiB inclusive");
var hubBatch=request.Replace("cleanup.scan","hub.prepare").Replace("{}", """{"action":"update","ids":["12345678-1234-1234-1234-123456789012"]}""");
var rollbackRequest=hubBatch.Replace("update","rollback");
Check(Rpc.Parse(Rpc.Page,rollbackRequest).Method=="hub.prepare","Rollback via opaque id");
Reject(()=>Rpc.Parse(Rpc.Page,rollbackRequest.Replace("12345678-1234-1234-1234-123456789012",Guid.Empty.ToString())),"Rollback empty id");
Check(Rpc.Parse(Rpc.Page,hubBatch.PadRight(1048576)).Id==1,"1 MiB hubBatch");
Reject(()=>Rpc.Parse(Rpc.Page,hubBatch.PadRight(1048577)),"hubBatch over limit");
Reject(()=>Rpc.Parse(Rpc.Page+"index.html",request),"only root document");
Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("{}","{\"a\":[[[[1]]]]}")),"depth");
Reject(()=>new Workflow().Execute(Guid.NewGuid(),(_,_)=>throw new Exception("confirm"),_=>{}).GetAwaiter().GetResult(),"forged plan");
Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("cleanup.scan","cleanup.prepare").Replace("{}", """{"scanId":"00000000-0000-0000-0000-000000000000","ids":["user-temp-files"]}""")),"preview cannot execute");
Check(Rpc.Parse(Rpc.Page,request.Replace("cleanup.scan","duplicates.fromDisk").Replace("{}", """{"id":"12345678-1234-1234-1234-123456789012"}""")).Method=="duplicates.fromDisk","duplicates.fromDisk accepts opaque node GUID");
Reject(()=>Rpc.Parse(Rpc.Page,request.Replace("cleanup.scan","duplicates.fromDisk").Replace("{}", """{"id":"00000000-0000-0000-0000-000000000000"}""")),"duplicates.fromDisk rejects empty GUID");
Check(new Exclusions(dir,dir).State==ExclusionStorageState.Ready,"protected settings directory");
var catalog=CleanupCatalog.Rules;
Check(catalog.Length==72 && catalog.Select(r=>r.Id).Distinct().Count()==72,"72 unique categories");
foreach(var (filter,count) in new[]{(CleanupProfile.Basic,17),(CleanupProfile.GamerMedia,47),
    (CleanupProfile.Developer,42),(CleanupProfile.All,72)})
    Check(catalog.Count(r=>CleanupCatalog.MatchesProfile(r.Profile,filter))==count,$"{filter} {count}");

bool testFailed=false;
try{
{
    var folder=Directory.CreateDirectory(Path.Combine(sandbox,"file-identity")).FullName;
    Check(FileGuard.LegacyIdentity(50,7,1,2)==new FileGuard.FileKey(7,4294967298,0),"unsupported API preserves 64 bit ID");
    try{FileGuard.LegacyIdentity(5,1,2,3);throw new Exception("silent downgrade");}
    catch(System.ComponentModel.Win32Exception ex){Check(ex.NativeErrorCode==5,"identity access denied never downgraded");}
    Check(FileGuard.SettingsMutex.NameFor(folder)==FileGuard.SettingsMutex.NameFor(FileGuard.NativePath(folder.ToUpperInvariant())),"extended settings alias uses same mutex");
    var file=Path.Combine(folder,"модель-模型.bin");
    File.WriteAllBytes(file,[1,2,3]);
    var entry=FastScanner.Walk(folder,new(),default,false,false,default).Single();
    Check(FileGuard.TryGetFileIdentity(file,out var id,out _) && id==entry.Id && id==FileGuard.Capture(file).Id,"enumeration and handle file IDs agree");
    entry.Id=id with {High=id.High^1};
    Reject(()=>FileGuard.OpenVerifiedRead(entry,false).Dispose(),"different upper file ID rejected");
    Check(new FileGuard.FileKey(1,0,1).Valid && !default(FileGuard.FileKey).Valid,"128 bit file identity");
    foreach(var badPath in new[]{@"CON.txt","nul","Com1.foo","Lpt²","aux .txt","end.","tail ",@"a\..\b"})
        Reject(()=>FileGuard.NormalizePath(FileGuard.NativePath(Path.Combine(folder,badPath))),"reject device or alias "+badPath);
    Reject(()=>FileGuard.NormalizePath(@"\\?\UNC\server\folder"),"extended UNC rejected");
}
QuarantineRecoveryTests.Run(sandbox);
OperationIdentityTests.Run(sandbox);
RpcConcurrencyTests.Run();
AiDependencyTests.Run(sandbox,Check);
ForecastTests.Run(sandbox);
WorkspaceTests.Run(sandbox,Check,Reject);
SprintSeventeenTests.Run(Check,Reject);
SprintEighteenTests.Run(Check,Reject);
SprintNineteenTests.Run(Check);
SprintTwentyTests.Run(Check);
SprintTwentyOneTests.Run(Check);
SprintTwentyTwoTests.Run(Check);
FuzzAndBoundaryTests.Run(sandbox,Check);
UpdateCenterProTests.Run(sandbox,Check,Reject);
SprintEightTests.Run(sandbox,Check,Reject);
SprintTenTests.Run(sandbox,Check,Reject);
SprintElevenTests.Run(sandbox,Check,Reject);
SprintTwelveTests.Run(sandbox,Check,Reject);
SprintThirteenTests.Run(sandbox,Check,Reject);
SprintFourteenTests.Run(sandbox,Check,Reject);
SprintFifteenTests.Run(sandbox,Check,Reject);
{
    string tree=Path.Combine(sandbox,"category-storage");
    string mixed=Path.Combine(tree,"mixed"),single=Path.Combine(tree,"single");
    foreach(var folder in new[]{mixed,single}){
        FileGuard.CreateSettingsDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder,"a.txt"),new byte[3]);
        File.WriteAllBytes(Path.Combine(folder,"b.txt"),new byte[5]);
    }
    File.WriteAllBytes(Path.Combine(mixed,"photo.jpg"),new byte[7]);
    var scan=DiskAnalyzer.Analyze(tree,default,null,null,null,0,20,20,2);
    Check(scan.CategoryBreakdown.Count(x=>x.FileCount>0)==2,"mixed categories retained");
    Check(scan.RemoveFileFromTree(Path.Combine(single,"a.txt"),3)&&scan.RemoveDirectoryFromTree(single)
        &&scan.CategoryBreakdown.Sum(x=>x.TotalBytes)==15,"single category subtree after individual removal");
    Check(scan.RemoveDirectoryFromTree(mixed)&&scan.CategoryBreakdown.All(x=>x.TotalBytes==0&&x.FileCount==0),
        "mixed category subtree removes pre-promotion counts");
}
PrivacyTests.Run(sandbox);
void CheckPreferences(){
    var prefsRoot=Directory.CreateDirectory(Path.Combine(sandbox,"preferences")).FullName;
    var preferences=new AppSettings.SettingsData{Language="ru"};
    void PatchPreferences(object patch){
        var request=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="preferences",@params=patch}));
        preferences=Rpc.Merge(preferences,request.Data);
        AppSettings.Save(prefsRoot,preferences);
        preferences=AppSettings.Load(prefsRoot);
    }
    PatchPreferences(new{lang="en"});
    PatchPreferences(new{theme="Dark"});
    Check(preferences.Language=="en"&&preferences.ThemeMode=="Dark","EN survives Dark");
    PatchPreferences(new{slot=0,selection=new[]{"user-temp-files"}});
    Reject(()=>PatchPreferences(new{slot=0,selection=new[]{"bin"}}),"Reject Recycle Bin in saved selection");
    Reject(()=>PatchPreferences(new{slot=1,selection=new[]{@"C:\Private"}}),"Reject paths in saved selection");
    Reject(()=>PatchPreferences(new{slot=4,selection=Array.Empty<string>()}),"Reject unknown selection slot");
    Reject(()=>PatchPreferences(new{slot=0,selection=new[]{"user-temp-files","user-temp-files"}}),"Reject repeated category");
    PatchPreferences(new{profile=2});
    Check(preferences.Selections[0].SequenceEqual(new[]{"user-temp-files"})&&preferences.Selections[2].Length==0,"Selections stay scoped across preference writes");
    PatchPreferences(new{slot=0,selection=Array.Empty<string>()});
    Check(preferences.Selections[0].Length==0,"Forget a saved cleanup selection");
    PatchPreferences(new{privacy=true});
    Check(preferences.Language=="en"&&preferences.ThemeMode=="Dark"&&preferences.Privacy&&preferences.CleanupProfile=="Developer","Independent preferences");
}
void CheckRenderer(){
    if(Environment.GetEnvironmentVariable("CLEANUP_LIVE")!="True")return;
    Live.Run(sandbox);
    Check(true,"Live HWND theme matrix and COM");
    Check(true,"Renderer crash recovery and HWND shutdown");
}
if(args is ["--sprint1"])return;
// Explicit allowlist. The standard integration suite also touches HKCU,
// system inventory, the Windows Recycle Bin and (with -Live) the clipboard.
if(args is ["--fixtures-only"]){
    Console.WriteLine("Fixtures only: skipping host integrations and clipboard");
    CheckPreferences();
    LocalizationTests.Run();
    VersionTests.Run(Check);
    ReportSchemaTests.Run();
    LargeDiskTests.Run(sandbox);
    XRayTests.Run(sandbox,Check);
    SnapshotCliTests.Run(sandbox,Check);
    AutomationTests.Run(sandbox,Check,Reject);
    UpdaterTests.Run(sandbox,Check,Reject);
    UpdateAdvisorTests.Run(sandbox,Check,Reject);
    EdgeCaseFuzzTests.RunIsolated(sandbox,Check,Reject);
    SprintThreeTests.TestStorageChanges(sandbox,Check);
    SprintThreeTests.TestAiRadarTwo(sandbox,Check,Reject);
    RegressionTests.Run(sandbox,Check,Reject);
    SystemUpdatesTests.Run(Check,includeCom:false);
    SelfUpdateTests.Run(sandbox,Check,Reject);
    CheckRenderer();
    Console.WriteLine($"{passed} passed (fixtures only)");
    return;
}
var local=Path.Combine(sandbox,"Local");
var temp=Directory.CreateDirectory(Path.Combine(local,"Temp")).FullName;
FileGuard.CreateSettingsDirectory(Path.Combine(local,"CleanupStudio"));
string Fixture(string name,bool age){
    string path=Path.Combine(temp,name);
    File.WriteAllBytes(path,new byte[7]);
    if(age){
        File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-12));
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-12));
    }
    return path;
}
string target=Fixture("old.tmp",true),fresh=Fixture("fresh.tmp",false),other=Fixture("keep.txt",true);
long now=0;
var workflow=new Workflow(local,Path.Combine(sandbox,"Roaming"),sandbox,()=>now);
int confirmations=0;
JsonElement Call(string method,object data){
    var req=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="cleanup."+method,@params=data}));
    return JsonSerializer.SerializeToElement(workflow.Dispatch(req,(n,b)=>{
        confirmations++;
        return n==1 && b==7;
    },_=>{}).GetAwaiter().GetResult());
}
var cleanupIds=Call("scan",new{}).GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("id").GetString()).ToHashSet();
Check(cleanupIds.Count==catalog.Length+1&&cleanupIds.Contains("bin")&&catalog.All(r=>cleanupIds.Contains(r.Id)),"all cleanup rows and recycle bin");
Guid Prepare(){
    var scanId=Call("scan",new{}).GetProperty("scanId").GetGuid();
    return Call("prepare",new {scanId,ids=new[]{"user-temp-files"}}).GetProperty("planId").GetGuid();
}
var expired=Prepare();
now+=300001;
Reject(()=>Call("execute",new{planId=expired}),"expired plan");
Check(confirmations==0 && File.Exists(target),"expired before confirmation");
var planId=Prepare();
var outcome=Call("execute",new{planId});
Check(outcome.GetProperty("bytes").GetInt64()==7 && outcome.GetProperty("outcome").GetString()=="Completed" &&
    !File.Exists(target) && File.Exists(fresh) && File.Exists(other),"scan -> prepare -> execute (sandbox)");
Reject(()=>Call("execute",new{planId}),"replayed plan");
Check(confirmations==1,"one confirmation");


var devRoot=Path.Combine(sandbox,"projects");
string Add(string relative){
    var file=Path.Combine(devRoot,relative);
    Directory.CreateDirectory(Path.GetDirectoryName(file));
    File.WriteAllBytes(file,new byte[9]);
    return file;
}
foreach(var file in new[]{@"net\a.fsproj",@"js\package.json",@"rs\Cargo.toml",@"py\requirements.txt",@"java\pom.xml",
    @"cpp\CMakeLists.txt",@"cpp\build\CMakeCache.txt",@"cpp\build-other\no.obj",@"java\build\a.class",@"py\venv\a.pyc",
    @"js\node_modules\a.node",@"rs\target\a.rlib",@"py\__pycache__\a.pyc",@"cpp\build\a.obj",
    @"unknown\bin\a.dll",@"unknown\build\a.class",@"unknown\target\a.rlib"})Add(file);
var binary=Add(@"net\bin\a.pdb");
var locked=Add(@"net\bin\busy.pdb");
var source=Add(@"net\bin\a.cs");
Check(Workflow.ShellSta(()=>System.Threading.Thread.CurrentThread.GetApartmentState(),default).GetAwaiter().GetResult()
    ==System.Threading.ApartmentState.STA,"Shell recycle worker uses STA");
{
    var log=new AuditLogStore(Directory.CreateDirectory(Path.Combine(sandbox,"partial-audit")).FullName);
    using var cancelled=new System.Threading.CancellationTokenSource();
    using(var op=log.Begin("games",cancelled.Token)){
        op.Record(123);
        cancelled.Cancel();
    }
    using(var op=log.Begin("copies",default)){op.Record(456);}
    var records=log.Load(true);
    Check(records.Any(x=>x.Kind=="games"&&x.Status=="cancelled"&&x.Bytes==123&&x.Count==1)&&
        records.Any(x=>x.Kind=="copies"&&x.Status=="partial"&&x.Bytes==456),"Audit retains progress on cancellation and failure");
}
var service=new SpaceWorkflow(local,sandbox,()=>now);
foreach(string method in new[]{"disk.current","disk.getCategories","disk.getLargest","disk.getGrowth","disk.snapshots","disk.diff"})
    Reject(()=>service.Dispatch(new Request(1,method,JsonSerializer.SerializeToElement(new{})),()=>null,(_,_)=>false).GetAwaiter().GetResult(),method+" before scan");
int prompts=0;
JsonElement Dev(string method,object data){
    var req=Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method="dev."+method,@params=data}));
    return JsonSerializer.SerializeToElement(service.Dispatch(req,()=>devRoot,(_,_)=>{prompts++;return true;},false).GetAwaiter().GetResult());
}
using(var lockDuringScan=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
    var partialScan=Dev("scan",new{});
    var partialRow=partialScan.GetProperty("page").GetProperty("rows").EnumerateArray()
        .Single(row=>row.GetProperty("kind").GetString()==".NET");
    Check(partialRow.GetProperty("partial").GetBoolean()&&partialRow.GetProperty("eligible").GetInt64()==0&&
        partialRow.GetProperty("bytes").GetInt64()>0,"Incomplete artifact reports total size but no eligible bytes");
    Reject(()=>Dev("prepare",new{scanId=partialScan.GetProperty("scanId"),ids=new[]{partialRow.GetProperty("id")},dryRun=true}),
        "Incomplete artifacts are rejected before creating a plan");
    Check(File.Exists(binary)&&File.Exists(locked)&&prompts==0,"Incomplete artifact leaves both files untouched");
}
var found=Dev("scan",new{});
var artifacts=found.GetProperty("page").GetProperty("rows").EnumerateArray().ToArray();
Check(artifacts.Length==7&&artifacts.Select(a=>a.GetProperty("kind").GetString()).Distinct().Count()==7&&
    artifacts.All(a=>a.GetProperty("name").GetString()!="unknown"),"manifest required, 7 kinds, CMake proof");
var artifact=artifacts.Single(a=>a.GetProperty("kind").GetString()==".NET");
Guid DevPlan(bool dryRun)=>Dev("prepare",new{scanId=found.GetProperty("scanId"),ids=new[]{artifact.GetProperty("id")},dryRun,direct=false}).GetProperty("planId").GetGuid();
Reject(()=>Dev("prepare",new{scanId=found.GetProperty("scanId"),ids=new[]{artifact.GetProperty("id")},dryRun=false,direct=true}),"direct forbidden");
var stale=DevPlan(false);
now+=60001;
Reject(()=>Dev("execute",new{planId=stale}),"expired dev plan");
Check(Dev("execute",new{planId=DevPlan(true)}).GetProperty("bytes").GetInt64()==18&&File.Exists(binary)&&prompts==0,"dev dry run");
var real=DevPlan(false);
using(var handle=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
    var result=Dev("execute",new{planId=real});
    Check(prompts==1,"dev quarantine asks for one confirmation");
    Check(result.GetProperty("bytes").GetInt64()==9&&result.GetProperty("skipped").GetInt32()==1&&
        !File.Exists(binary)&&File.Exists(source)&&File.Exists(locked),"dev E2E, source and locked file preserved");
}
Reject(()=>Dev("execute",new{planId=real}),"dev replay rejected");


var vaultTest=new QuarantineStore(Path.Combine(dir,"Vault"));
var staged=vaultTest.QuarantineFile(Fixture("move.tmp",false),QuarantineKind.DiskAnalyzer,default);
var dest=Directory.CreateDirectory(Path.Combine(dir,"restore")).FullName;
var occupied=Directory.CreateDirectory(Path.Combine(dir,"occupied")).FullName;
File.WriteAllText(Path.Combine(occupied,"move.tmp"),"user");
Reject(()=>vaultTest.RestoreEntryTo(staged.Id,occupied,default),"restore collision");
Check(File.ReadAllText(Path.Combine(occupied,"move.tmp"))=="user","collision preserved");
vaultTest.RestoreEntryTo(staged.Id,dest,default);
Check(File.ReadAllBytes(Path.Combine(dest,"move.tmp")).Length==7&&vaultTest.ListEntries().Length==0,"restore file to folder");
const long margin=64L<<20;
Reject(()=>QuarantineStore.CheckCrossVolumeFreeSpace(10,margin+9,"test"),"cross-volume reserve");
QuarantineStore.CheckCrossVolumeFreeSpace(10,margin+10,"test");
var rules=new Exclusions(local,sandbox);
var js=Add(@"js\node_modules\pkg\index.js");
var py=Add(@"py\.venv\lib\module.py");
DevSpace Projects(){
    var d=new DevSpace();d.Scan(devRoot,rules,default);return d;
}
var whole=Projects().Items.Where(a=>a.Path.EndsWith("node_modules")||a.Path.EndsWith(".venv")).ToArray();
Check(whole.Length==2&&DevSpace.Execute(whole,rules,false,default,false,vaultTest).bytes==27&&!File.Exists(js)&&!File.Exists(py),"whole node_modules and .venv");
foreach(var item in vaultTest.ListEntries())vaultTest.RestoreEntry(item.Id,default);
Check(File.Exists(js)&&File.Exists(py),"directory restore");
var beforeGit=Projects().Items.Single(a=>a.Path.EndsWith("node_modules"));
Add(@"js\node_modules\pkg\deep\.git\config");
Reject(()=>DevSpace.Execute([beforeGit],rules,false,default,false,vaultTest),"nested git blocked");
Add(@"js\node_modules\.git\config");
Reject(()=>DevSpace.Execute([beforeGit],rules,false,default,false,vaultTest),"git inserted after scan");
Check(Projects().Items.Single(a=>a.Path.EndsWith("node_modules")).Partial&&File.Exists(js),"git blocked");
var junction=Path.Combine(devRoot,@"py\.venv\link");
var psi=new System.Diagnostics.ProcessStartInfo("powershell.exe"){CreateNoWindow=true,UseShellExecute=false,ArgumentList={"-NoProfile","-NonInteractive","-Command","New-Item -ItemType Junction -Path $env:LINKTEST -Target $env:DESTTEST -ErrorAction Stop | Out-Null"}};
var photoPath=Path.Combine(dest,"junction.png");
using(var bitmap=new System.Drawing.Bitmap(4,4))bitmap.Save(photoPath,System.Drawing.Imaging.ImageFormat.Png);
var linkedPhoto=FileGuard.Capture(photoPath);
linkedPhoto.Path=Path.Combine(junction,"junction.png");
psi.Environment["LINKTEST"]=junction;psi.Environment["DESTTEST"]=dest;
try{using(var proc=System.Diagnostics.Process.Start(psi)){proc.WaitForExit();Check(proc.ExitCode==0&&Projects().Items.Single(a=>a.Path.EndsWith(".venv")).Partial,"junction blocked");Check(PhotoPreview.Load(linkedPhoto,false)==null,"Preview rejects junction");}}finally{if(Directory.Exists(junction))Directory.Delete(junction,false);}
psi.Environment["DESTTEST"]=Path.GetDirectoryName(junction);
try{
    using var loop=System.Diagnostics.Process.Start(psi);
    loop.WaitForExit();
    var totals=new ScanTotals();
    var entries=FastScanner.Walk(Path.GetDirectoryName(junction),totals,default,false,false,DateTime.MinValue,true,true).Take(100).ToArray();
    Check(loop.ExitCode==0&&totals.Skipped>0&&!entries.Any(e=>e.Path.Contains(junction)),"Junction cycle excluded");
}finally{if(Directory.Exists(junction))Directory.Delete(junction,false);}
using(var handle=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
    Check(ProcessOwner.Owners(locked).Any(x=>x.Pid==Environment.ProcessId),"Restart Manager live owner");
using(var system=System.Diagnostics.Process.GetProcessById(4))Check(!ProcessOwner.CanClose(system),"system blocked");
Reject(()=>ProcessOwner.Close(locked,new ProcessOwner.Owner(4,0,"System","",false)),"critical process close rejected");
foreach(var host in new[]{"localhost","127.0.0.1","app.cleanupstudio.localhost:8000","app.cleanupstudio.localhost.evil"})
    Reject(()=>Rpc.Parse("https://"+host+"/index.html",request),"foreign origin "+host);
Check(!new StoreApp("Microsoft.BingNews","Microsoft.BingNews_1.2.3.4_x64__8wekyb3d8bbwe\n","Microsoft.BingNews_8wekyb3d8bbwe",false).Valid,"AppX strict identity");
var batch=Enumerable.Range(0,10000).Select(_=>Guid.NewGuid()).ToArray();
Check(Rpc.Parse(Rpc.Page,JsonSerializer.Serialize(new{jsonrpc="2.0",id=2,method="tools.prepare",@params=new{action="copies",ids=batch,keepers=batch.Select(_=>Guid.NewGuid()).ToArray()}})).Data.GetProperty("ids").GetArrayLength()==10000,"10000 copies + keepers");
var dupeDir=Directory.CreateDirectory(Path.Combine(dir,"dupes")).FullName;
var original=Path.Combine(dupeDir,"original.dat");
var copy=Path.Combine(dupeDir,"copy.dat");
File.WriteAllBytes(original,new byte[2097152]);File.Copy(original,copy);
var pair=DuplicateFinder.Find(dupeDir,default,null).Groups.Single();
var keeper=pair.Files.Single(f=>f.Name=="original.dat");
void MovePair(string storage)=>DuplicateQuarantineService.Move(pair,keeper,pair.Files.Where(f=>f!=keeper).ToArray(),storage,sandbox,vaultTest,default);
var bad=Path.Combine(dir,"bad");
FileGuard.CreateSettingsDirectory(Path.Combine(bad,"CleanupStudio"));
File.WriteAllText(Path.Combine(bad,"CleanupStudio","exclusions.json"),"{");
Reject(()=>MovePair(bad),"invalid exclusions");
var stamp=File.GetLastWriteTimeUtc(original);
void Change(byte value){
    using(var s=File.OpenWrite(original))s.WriteByte(value);
    File.SetLastWriteTimeUtc(original,stamp);
}
File.Move(original,original+".saved");
File.Copy(copy,original);
File.SetLastWriteTimeUtc(original,stamp);
Reject(()=>MovePair(local),"keeper replaced with identical bytes");
File.Move(original,original+".replacement");
File.Move(original+".saved",original);
Change(1);Reject(()=>MovePair(local),"keeper content changed");Change(0);
MovePair(local);
Check(File.Exists(original)&&!File.Exists(copy),"duplicate moved");
vaultTest.PurgeEntry(vaultTest.ListEntries().Single().Id,default);
File.Copy(original,copy);
pair=DuplicateFinder.Find(dupeDir,default,null).Groups.Single();
keeper=pair.Files.Single(f=>f.Name=="original.dat");
File.WriteAllText(original+":extra","stream");
File.SetLastWriteTimeUtc(original,stamp);
Reject(()=>MovePair(local),"keeper ADS");
Check(File.Exists(copy)&&vaultTest.ListEntries().Length==0,"copy intact");
bool Latin(string value)=>!value.Any(c=>c>='\u0400'&&c<='\u04ff');
bool Neutral(JsonElement e)=>e.ValueKind switch {
    JsonValueKind.String=>Latin(e.GetString()),
    JsonValueKind.Object=>e.EnumerateObject().All(p=>Latin(p.Name)&&Neutral(p.Value)),
    JsonValueKind.Array=>e.EnumerateArray().All(Neutral),
    _=>true
};
Check(Neutral(outcome)&&Neutral(found),"locale independent responses");
    LocalizationTests.Run();
    VersionTests.Run(Check);
    foreach(var mode in new[]{"disk","ai","changes","quarantine","delete","processed","preview"}){
        var payload=new {mode,bytes=100,count=2,seconds=1.5,parts=new[]{100,0,0,0,0,0,0,0},
            path=@"C:\Users\SECRET",model="SECRET.gguf",machine="SECRET",label="SECRET"};
        var safe=JsonSerializer.SerializeToElement(PrivacyPolicy.Card(JsonSerializer.SerializeToElement(payload)));
        Check(safe.EnumerateObject().Count()==5 && !safe.ToString().Contains("SECRET") &&
            safe.GetProperty("mode").GetString()==mode && safe.GetProperty("parts")[0].GetInt64()==100,
            "Aggregate share whitelist "+mode);
    }
    foreach(object badCard in new object[]{new {mode="SECRET"},new {mode="ai",bytes=1,count=1,seconds=1,parts=new object[]{"SECRET",0,0,0,0,0,0,0}}}){
        bool rejected=false;
        try{PrivacyPolicy.Card(JsonSerializer.SerializeToElement(badCard));}
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException){rejected=true;}
        Check(rejected,"Reject text in share operation or category");
    }
    ReportSchemaTests.Run();
LargeDiskTests.Run(sandbox);
XRayTests.Run(sandbox,Check);
SnapshotCliTests.Run(sandbox,Check);
if(args is [string legacy]){
    var expected=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(legacy,"walk.json")));
    var stats=new ScanTotals();
    var names=FastScanner.Walk(expected.GetProperty("tree").GetString(),stats,default,false,false,DateTime.MaxValue)
        .Select(e=>e.Name+"|"+e.Length).Order().ToArray();
    Check(stats.Files==4 && stats.Bytes==41 && stats.Skipped>=1 && stats.Errors==0 &&
        stats.Files==expected.GetProperty("files").GetInt64() && stats.Bytes==expected.GetProperty("bytes").GetInt64() &&
        stats.Errors==expected.GetProperty("errors").GetInt64() && stats.Skipped==expected.GetProperty("skipped").GetInt64() &&
        names.SequenceEqual(expected.GetProperty("names").Deserialize<string[]>().Order()),"14.0 Walk (4 files, 41 bytes, reparse skipped)");
    var tree=expected.GetProperty("tree").GetString();
    Check(File.ReadAllText(Path.Combine(tree,"a.bin:meta"))=="stream","differential ADS intact");
    var analysis=DiskAnalyzer.Analyze(tree,default,null,null,expected.GetProperty("snap").GetString(),0,100,200,24);
    Check(analysis.Root.TotalBytes==expected.GetProperty("diskBytes").GetInt64() &&
        analysis.Root.FileCount==expected.GetProperty("diskFiles").GetInt64() && analysis.Totals.Skipped==stats.Skipped &&
        analysis.CategoryBreakdown.Single().Id==expected.GetProperty("category").GetString(),"14.0 disk differential");
    Check(analysis.HasPreviousSnapshot && analysis.Root.DeltaBytes==0,"14.0 snapshot");
    devRoot=tree;
    Check(Dev("scan",new{}).GetProperty("page").GetProperty("total").GetInt32()==0,"dev skips project junction");
    var old=AppSettings.Load(legacy);
    Check(old.ThemeMode=="Light" && old.QuarantineTtlDays==78 && old.Maximized,"14.0 settings");
    var q=new QuarantineStore(Path.Combine(legacy,"Quarantine"));
    Check(q.GetSummary().TotalBytes==4294967297 && q.ListEntries().Single().OriginalPath==@"C:\Тест\a","14.0 quarantine");
}

var isolated=Directory.CreateDirectory(Path.Combine(sandbox,"hub")).FullName;
Check(InstalledAppsManager.LoadAll(default).All(x=>x.Scope is "HKCU" or "HKLM 64" or "HKLM 32"),"language neutral registry scopes");
Check(InstalledAppsManager.ParseUninstallCommand("cmd.exe /c erase")==null &&
    InstalledAppsManager.ParseUninstallCommand("powershell.exe -Command Remove-Item")==null &&
    InstalledAppsManager.ParseUninstallCommand("pwsh.exe -File bad.ps1")==null &&
    InstalledAppsManager.ParseUninstallCommand("wscript.exe bad.vbs")==null &&
    InstalledAppsManager.ParseUninstallCommand("mshta.exe http://example")==null &&
    InstalledAppsManager.ParseUninstallCommand("\"C:\\Test App\\remove.exe\" /uninstall").FileName==@"C:\Test App\remove.exe","uninstall parsing");
var nvidiaRule=CleanupCatalog.Rules.Single(r=>r.Id=="gpu-nvidia-shaders");
var amdRule=CleanupCatalog.Rules.Single(r=>r.Id=="gpu-amd-shaders");
Check(nvidiaRule.Targets.Any(t=>t.RelativePath.Contains("PerDriverVersion",StringComparison.OrdinalIgnoreCase))&&
    nvidiaRule.Targets.Any(t=>t.RelativePath.Contains("OptixCache",StringComparison.OrdinalIgnoreCase))&&
    amdRule.Targets.Any(t=>t.RelativePath.Contains("DxcCache",StringComparison.OrdinalIgnoreCase))&&
    amdRule.Targets.Any(t=>t.RelativePath.Contains("VkCache",StringComparison.OrdinalIgnoreCase)),
    "NVIDIA/AMD shader cache rules cover 2026 PerDriverVersion/OptixCache/DxcCache/VkCache");
var sparseProbe=new ScanEntry{Length=10_000_000,AllocatedBytes=65_536,Attributes=0x200u};
var normalProbe=new ScanEntry{Length=10_000_000,AllocatedBytes=10_002_432,Attributes=0x20u};
Check(sparseProbe.IsSparseOrCompressed&&sparseProbe.PhysicalBytes==65_536&&!normalProbe.IsSparseOrCompressed&&normalProbe.PhysicalBytes==10_000_000,
    "ScanEntry exposes PhysicalBytes for sparse/compressed files without altering Length");
Check(!InstalledAppsManager.CanLaunchUninstall(new InstalledAppEntry{UninstallString="powershell.exe -File x.ps1"},out var shellReason)&&shellReason=="shell-wrapper"&&
    !InstalledAppsManager.CanLaunchUninstall(new InstalledAppEntry{UninstallString=""},out var emptyReason)&&emptyReason=="empty"&&
    InstalledAppsManager.CanLaunchUninstall(new InstalledAppEntry{UninstallString="\"C:\\App\\uninstall.exe\" /S"},out _)&&
    Readiness.Uri("apps")=="ms-settings:appsfeatures"&&Readiness.Uri("ms-settings:appsfeatures")==null,
    "InstalledAppsManager flags shell-wrapper uninstallers and Readiness allows Settings -> Apps key");
string sysCmd=Path.Combine(Environment.SystemDirectory,"cmd.exe");
Check(StartupManager.ReadPublisher(sysCmd).Contains("Microsoft",StringComparison.OrdinalIgnoreCase),
    "StartupManager reads local executable publisher without network calls");
var deUpgrade=WinGet.Parse("Name Id Version Available Source\n------------------------------------------------------------\nTool Demo.Tool 1.0 2.0 winget\n1 Aktualisierungen verfügbar.",0);
Check(WinGet.Parse("Name Id Version Available Source\n-----------------------------------\n\u001b[33m模型工具\u001b[0m Demo.Tool 1.0 2.0 winget",0).Packages.Single().Id=="Demo.Tool","ANSI wide WinGet row");
Check(WinGet.Parse("Name Id Version Available Source\n-----------------------------------\nTool Demo.Tool 1.0 2.0 winget",int.MinValue).Packages.Count==0,"unexpected WinGet exit rejects rows");
Check(new[]{"--silent","x\n","tool&whoami","\"id\"","foo…","X --scope machine"}.All(x=>!WinGet.IsValidPackageId(x)),"WinGet rejects argument injection and clipped IDs");
var jaShow=WinGet.ParseShowOutput("Demo.Tool","発行元： Demo Corp\nバージョン: 2.0\nライセンス： MIT\n説明: Sample",0);
var noPins=WinGet.ParsePinList("",unchecked((int)0x8A150063)); // APPINSTALLER_CLI_ERROR_PIN_DOES_NOT_EXIST (-1978335133)
var yamlDupPin=WinGet.ParsePinList("",unchecked((int)0x8A150022)); // APPINSTALLER_CLI_ERROR_YAML_DUPLICATE_MAPPING_KEY (-1978335198)
Check(deUpgrade.Packages.Count==1&&!deUpgrade.Status.Contains("Часть списка")&&jaShow.Publisher=="Demo Corp"&&jaShow.License=="MIT"&&
    noPins.Supported&&noPins.Pins.Count==0&&noPins.Status.Contains("Закреплённых пакетов нет")&&
    yamlDupPin.Status.Contains("0x8A150022"),
    "WinGet parser handles multilingual summaries, fullwidth CJK show metadata, PIN_DOES_NOT_EXIST (0x8A150063) and rejects 0x8A150022");
var totalsProbe=new ScanTotals{SparseCompressedCount=2,SparseCompressedLogical=1000,SparseCompressedPhysical=200};
string bdJson=JsonSerializer.Serialize(totalsProbe.Breakdown);
Check(bdJson.Contains("\"sparseCompressed\":2")&&bdJson.Contains("\"sparsePhysical\":200"),
    "ScanTotals.Breakdown reports sparse/compressed logical vs physical metrics");
var safetyRoot=Directory.CreateDirectory(Path.Combine(sandbox,"age-test")).FullName;
var oldName=Guid.NewGuid().ToString("N");
foreach(var (name,age) in new[]{(oldName,120),("RecentThirteen",13),("RecentTwentySix",26),("OldWithFreshFile",120),
    ("Adobe",120),("Claude",120),("AmneziaVPN.ORG",120),("UnrealEngine",120),("OpenAI",120)}) {
    var folder=Directory.CreateDirectory(Path.Combine(safetyRoot,name)).FullName;
    var nested=Directory.CreateDirectory(Path.Combine(folder,"nested")).FullName;
    var file=Path.Combine(nested,"sample");
    File.WriteAllText(file,"sample");
    var date=DateTime.UtcNow.AddDays(-age);
    File.SetCreationTimeUtc(file,date);
    File.SetLastWriteTimeUtc(file,name=="OldWithFreshFile"?DateTime.UtcNow:date);
    foreach(var aged in new[]{nested,folder}){Directory.SetCreationTimeUtc(aged,date);Directory.SetLastWriteTimeUtc(aged,date);}
}
var candidates=LeftoverScanner.ScanWithTotals(_=>false,default,[safetyRoot]).Candidates;
Check(candidates.Single().Name==oldName,"Only fully inactive non-vendor directories qualify");
CheckPreferences();
Check(GameLibrary.Utility("Example","228980")&&GameLibrary.Utility("Example","431960")&&GameLibrary.Utility("Proton Experimental","")&&!GameLibrary.Utility("Example","42"),"game utility filter");
var leftoverRoot=Directory.CreateDirectory(Path.Combine(sandbox,"folders")).FullName;
File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(leftoverRoot,"ExampleTool")).FullName,"sample"),[1,2,3]);
var removed=LeftoverScanner.ScanForRemovedApp(new InstalledAppEntry{DisplayName="ExampleTool"},p=>false,default,[leftoverRoot],[],[]);
Check(removed.Candidates.Single().SizeBytes==3&&removed.Candidates.Single().FileCount==1&&LeftoverScanner.IsGenericOrProtectedKey("bin","bin"),"post uninstall measured + protected");
var pin=WinGet.ParsePinList("Name    Id           Version  Source  Type\n---------------------------------------------\nTool    Vendor.Tool  1.0      winget  Blocking",0);
Check(pin.Pins.Single().Id=="Vendor.Tool"&&WinGet.ParseShowOutput("Vendor.Tool","Publisher: Vendor\nVersion: 1.0",0).Publisher=="Vendor","pin and show");
var historyFile=WinGet.HistoryFilePath(isolated);
FileGuard.CreateSettingsDirectory(Path.GetDirectoryName(historyFile));
File.WriteAllText(historyFile,"""{"Version":1,"Entries":[{"Id":"Vendor.Old","Success":true,"Name":"Old","Utc":"2025-01-10T00:00:00Z"}]}""");
WinGet.AppendHistory([new WinGetHistoryEntry{Id="Vendor.New",Name="New",Utc=DateTime.UtcNow.ToString("O")}],isolated);
Check(WinGet.ReadHistory(isolated).Select(e=>e.Id).Order().SequenceEqual(["Vendor.New","Vendor.Old"]),"winget v1 history append");
var hk=@"Software\CleanupStudio.Tests."+Guid.NewGuid().ToString("N");
try{
    using var rootKey=Registry.CurrentUser.CreateSubKey(hk);
    foreach(var enabled in new[]{true,false,true}){
        rootKey.SetValue("Approved",StartupManager.BuildApprovedBytes(enabled,DateTime.UtcNow),RegistryValueKind.Binary);
        var bytes=(byte[])rootKey.GetValue("Approved");
        Check(bytes.Length==12&&StartupManager.IsApprovedEnabled(bytes)==enabled,"isolated StartupApproved "+enabled);
    }
    TweakTests.Run(isolated,hk,Check,Reject);
    var testStore=new TweakHistoryStore(isolated,hk+"\\");
    var testStoreFixture=new LegacyFixture(isolated,hk+"\\");
    Check(TweakHistoryStore.Catalog.Count==10,"ten tweaks");
    var tenStore=new TweakHistoryStore(isolated,hk+@"\all\");
    var tenStoreFixture=new LegacyFixture(isolated,hk+@"\all\");
    foreach(var tweak in TweakHistoryStore.Catalog){
        using var key=rootKey.CreateSubKey(@"all\"+tweak.Key);
        key.SetValue(tweak.Name,"%TEMP%",RegistryValueKind.ExpandString);
        tenStoreFixture.Seed(tweak.Id);
        Check(tenStore.Status(tweak).Applied,"apply "+tweak.Id);
        key.SetValue(tweak.Name,new byte[]{9,8},RegistryValueKind.Binary);
        Reject(()=>tenStore.RestoreLegacy(tweak.Id),"conflict "+tweak.Id);
        Check(tenStore.Status(tweak).Conflict&&key.GetValue(tweak.Name) is byte[]{Length:2},"preserved "+tweak.Id);
        key.SetValue(tweak.Name,tweak.Target);
        tenStore.RestoreLegacy(tweak.Id);
        Check(key.GetValueKind(tweak.Name)==RegistryValueKind.ExpandString&&
            (string)key.GetValue(tweak.Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames)=="%TEMP%"&&!tenStore.Status(tweak).Saved,"restore "+tweak.Id);
        key.DeleteValue(tweak.Name);
    }
    var ext=TweakHistoryStore.Catalog.First();
    using var sub=rootKey.CreateSubKey(ext.Key);
    sub.SetValue(ext.Name,"%TEMP%",RegistryValueKind.ExpandString);
    testStoreFixture.Seed(ext.Id);
    Check(testStore.Status(ext).Applied&&(int)sub.GetValue(ext.Name)==0,"tweak apply");
    sub.SetValue(ext.Name,42);
    Reject(()=>testStore.RestoreLegacy(ext.Id),"manual edit blocks rollback");
    Check(testStore.Status(ext).Conflict&&(int)sub.GetValue(ext.Name)==42,"manual edit preserved");
    sub.SetValue(ext.Name,0);
    testStore.RestoreLegacy(ext.Id);
    Check(sub.GetValueKind(ext.Name)==RegistryValueKind.ExpandString&&(string)sub.GetValue(ext.Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames)=="%TEMP%"&&!testStore.Status(ext).Saved,"typed rollback");
    testStoreFixture.Seed("lock");
    testStoreFixture.Seed("settings");
    testStore.RestoreLegacy("lock");
    testStore.RestoreLegacy("settings");
    Check(rootKey.OpenSubKey(TweakHistoryStore.Catalog.Single(t=>t.Id=="settings").Key)==null,"shared key rollback");
    testStoreFixture.Seed("classic");
    testStore.RestoreLegacy("classic");
    Check(rootKey.OpenSubKey(TweakHistoryStore.Catalog.Single(t=>t.Id=="classic").Key)==null,"rollback absent key");
}finally{Registry.CurrentUser.DeleteSubKeyTree(hk,false);}
foreach(var report in new[]{"Actual Size of Component Store : 2 GB","Фактический размер хранилища компонентов : 2 ГБ"})
    Check(SystemStorageAnalyzer.ParseDismAnalysis(report).ActualSizeBytes==2147483648,"DISM");
foreach(var report in new[]{"For volume: (C:)\\\nUsed Shadow Copy Storage space: 1 GB (1%)","Для тома: (C:)\\\nИспользовано места: 1 ГБ (1%)"})
    Check(SystemStorageAnalyzer.ParseVssShadowStorage(report).TotalUsedBytes==1073741824,"VSS");
Check(RecycleBin.QueryByDrive().All(d=>Path.GetPathRoot(d.RootPath)==d.RootPath),"recycle drive roots");
Check(CleanupStudio.Program.Preflight(["--elevated-worker","cleanup",Guid.NewGuid().ToString("N"),"en"],()=>true)==5,
    "removed elevated-worker is rejected by elevation guard");
Check(new StoreApp("Microsoft.WindowsStore","","Microsoft.WindowsStore_8wekyb3d8bbwe",false).Risk=="protected","Store protected");
{
    string Folder(params string[] parts)=>Directory.CreateDirectory(Path.Combine(new[]{isolated}.Concat(parts).ToArray())).FullName;
    var mainApps=Folder("steam","steamapps");
    var secondRoot=Folder("second");
    var apps=Folder("second","steamapps");
    var saves=Path.Combine(Folder("second","steamapps","common","Game","saves"),"slot.dat");
    File.WriteAllBytes(saves,[1,2,3]);
    File.WriteAllBytes(Path.Combine(Folder("second","steamapps","workshop","content","42"),"a"),[1]);
    File.WriteAllBytes(Path.Combine(Folder("second","steamapps","shadercache","42"),"b"),[2,3]);
    File.WriteAllText(Path.Combine(mainApps,"libraryfolders.vdf"),"\"libraryfolders\" { \"1\" { \"path\" "+JsonSerializer.Serialize(secondRoot)+" } }");
    File.WriteAllText(Path.Combine(apps,"appmanifest_42.acf"),"""
        "AppState" { "appid" "42" "name" "Игра" "installdir" "Game" "LastPlayed" "123" }
        """);
    File.WriteAllText(Path.Combine(apps,"appmanifest_1.acf"),"");
    File.WriteAllText(Path.Combine(apps,"appmanifest_2.acf"),"invalid");
    var manifests=Folder("epic");
    File.WriteAllText(Path.Combine(manifests,"test.item"),JsonSerializer.Serialize(new{DisplayName="Epic Game",InstallLocation=Folder("epic-game")}));
    File.WriteAllText(Path.Combine(manifests,"bad.item"),"{");
    File.WriteAllText(Path.Combine(manifests,"empty.item"),"");
    var mod=Path.Combine(Folder("second","steamapps","common","Game","mods"),"private.dat");
    File.WriteAllBytes(mod,[7]);
    Folder("second","steamapps","common","Broken");
    File.WriteAllText(Path.Combine(apps,"appmanifest_3.acf"),"""
        "AppState" { "appid" "3" "name" "Unclosed" "installdir" "Broken"
        """);
    File.WriteAllText(Path.Combine(apps,"appmanifest_4.acf"),"""
        "AppState" { "appid" "4" "name" "Quoted \"title\"" "installdir" "Other" }
        """);
    Folder("second","steamapps","common","Other");
    File.WriteAllText(Path.Combine(manifests,"duplicate.item"),"""{"DisplayName":"A","DisplayName":"B","InstallLocation":"""+JsonSerializer.Serialize(Folder("dup-game"))+"}");
    var broken=Folder("brokenSteam","steamapps");
    File.WriteAllText(Path.Combine(broken,"libraryfolders.vdf"),"\"libraryfolders\" { \"path\" "+JsonSerializer.Serialize(secondRoot));
    var invalidLibrary=new GameLibrary();
    invalidLibrary.Steam(Folder("brokenSteam"));
    Check(invalidLibrary.Games.Count==0&&invalidLibrary.skipped==1,"reject truncated VDF");
    var library=new GameLibrary();
    library.Steam(Folder("steam"));library.Epic(manifests);
    Check(library.Games.Any(g=>g.name=="Игра"&&g.bytes==4&&g.workshop==1&&g.shaders==2&&g.played?.ToUnixTimeSeconds()==123),"Steam libraries");
    Check(library.Games.Any(g=>g.name=="Epic Game"&&g.played==null)&&library.Games.Count==3&&library.skipped>=6&&library.Games.Any(g=>g.name=="Quoted \"title\"")&&File.ReadAllBytes(mod)[0]==7,"Epic and malformed manifests");
    Check(File.ReadAllBytes(saves).SequenceEqual(new byte[]{1,2,3}),"saves intact");
    File.Copy(Path.Combine(apps,"appmanifest_42.acf"),Path.Combine(mainApps,"appmanifest_42.acf"));
    Folder("steam","steamapps","common","Game");
    Folder("steam","steamapps","common","Private123");
    Folder("steam","steamapps","workshop","content","999");
    Folder("steam","steamapps","temp","42");
    File.WriteAllBytes(Path.Combine(Folder("steam","steamapps","downloading","42"),"chunk"),[1,2]);
    Folder("Epic Games","Private123");
    File.WriteAllText(Path.Combine(manifests,"valid.item"),JsonSerializer.Serialize(new{DisplayName="Private123",InstallLocation=Folder("Epic Games","Installed")}));
    Folder("XboxGames","Private123");
    foreach(var serviceDir in new[]{"Launcher","DirectXRedist","GamingRepairBot","GameRepairBot",".egstore","EOSOverlay"})
        File.WriteAllText(Path.Combine(Folder("Epic Games",serviceDir),"data"),"x");
    foreach(var serviceDir in new[]{"GameSave","SystemAppData",".GamingRoot"})
        File.WriteAllText(Path.Combine(Folder("XboxGames",serviceDir),"data"),"x");
    foreach(var serviceDir in new[]{"Steamworks Shared","Steam.dll"})
        File.WriteAllText(Path.Combine(Folder("steam","steamapps","common",serviceDir),"data"),"x");
    foreach(var path in new[]{Folder("Epic Games","Private123"),Folder("XboxGames","Private123"),Folder("steam","steamapps","common","Private123"),Folder("steam","steamapps","workshop","content","999")})
        File.WriteAllText(Path.Combine(path,"data"),"x");
    var placeholder=Path.Combine(Folder("steam","steamapps","common","Logo Legacy"),"empty");
    File.WriteAllText(placeholder,"");
    File.SetAttributes(placeholder,FileAttributes.Offline);
    Folder("Epic Games","empty");
    Folder("steam","steamapps","workshop","content","888");
    var detective=new GameLibrary();
    detective.Steam(Folder("steam"));
    detective.Epic(manifests);
    detective.Xbox(Folder("XboxGames"));
    detective.Detect();
    var findings=detective.Findings;
    Check(findings.All(f=>f.category!="Unmatched folders"||f.path.EndsWith("Private123")),"Launcher service folders including GameRepairBot and zero-byte Logo Legacy excluded");
    Check(findings.Count(f=>f.category=="Multiple installs")==2&&findings.Single(f=>f.category=="Orphaned Workshop").path.EndsWith("999"),"Duplicate and global Workshop IDs");
    Check(findings.Count(f=>f.category=="Unmatched folders"&&f.path.EndsWith("Private123"))==3,"Steam Epic Xbox unmatched");
    foreach(var f in findings.Where(f=>!f.eligible))Reject(()=>detective.Download(f.id),"Read-only "+f.category);
    Check(findings.Count(f=>f.category=="Pending downloads")==1&&detective.Download(findings.Single(f=>f.eligible&&f.category=="Pending downloads").id).bytes==2,"Pending download eligible");
    var shader=findings.Single(f=>f.category=="Shader caches");
    Check(detective.Download(shader.id).bytes==2&&shader.path==Path.Combine(apps,"shadercache","42"),"Steam shader preview and validation");
    var eligible=findings.Single(f=>f.eligible&&f.category=="Pending downloads");
    var chunk=Path.Combine(eligible.path,"chunk");
    using(var lockedChunk=File.Open(chunk,FileMode.Open,FileAccess.Read,FileShare.None))
        Reject(()=>detective.MoveDownload(eligible.id,store,_=>false,default),"Busy download blocked");
    Check(File.ReadAllBytes(chunk).SequenceEqual(new byte[]{1,2}),"Busy download intact");
    var missing=SystemStorageAnalyzer.Measure(Path.Combine(apps,"missing.sys"),"pagefile.sys","Paging space",false,default);
    Check(missing.status=="Not found"&&missing.bytes==null&&SystemStorageAnalyzer.Measure(mod,"test","test",false,default).bytes==1,"System file missing vs measured");
    var noList=new DirectoryInfo(Folder("deniedStorage"));
    var blockedAcl=noList.GetAccessControl();
    var originalAcl=blockedAcl.GetSecurityDescriptorBinaryForm();
    using(var current=System.Security.Principal.WindowsIdentity.GetCurrent())
        blockedAcl.AddAccessRule(new FileSystemAccessRule(current.User,FileSystemRights.ListDirectory,AccessControlType.Deny));
    try{
        noList.SetAccessControl(blockedAcl);
        var denied=SystemStorageAnalyzer.Measure(noList.FullName,"Windows.old","Rollback files",true,default);
        Check(denied.status=="Access denied"&&denied.bytes==null,"Storage denied");
    }finally{
        // The runner may have other explicit access rules. Restore the entire original DACL.
        blockedAcl.SetSecurityDescriptorBinaryForm(originalAcl,AccessControlSections.Access);
        noList.SetAccessControl(blockedAcl);
    }
    Check(!noList.EnumerateFileSystemInfos().Any(),"Storage test directory accessible after ACL restore");
    var reserves=SystemStorageAnalyzer.Explain(default);
    Check(reserves.Count>=8&&reserves.All(x=>x.status!="Measured"||x.bytes.HasValue),"Storage explained live");
    Check(Readiness.Setting(1,false)=="Enabled"&&Readiness.Setting(1,true)=="Disabled"&&Readiness.Setting(2,true)=="Enabled"&&Readiness.Setting(null,false)=="Unknown"&&Readiness.Security(1u,new uint[]{2})==("Configured but inactive","Enabled"),"Readiness values");
    Check(new[]{"mode","gpu","power","security","startup"}.Select(Readiness.Uri).SequenceEqual(new[]{"ms-settings:gaming-gamemode","ms-settings:display-advancedgraphics","ms-settings:powersleep","windowsdefender://coreisolation","ms-settings:startupapps"})&&Readiness.Uri("ms-settings:appsfeatures")==null&&Readiness.Uri("mode ")==null,"Settings allowlist");
    var filtered=PrivacyPolicy.FilterJson(JsonSerializer.Serialize(new{findings,games=detective.Games,folders=new[]{"Private123"},storage=reserves,readiness=Readiness.Check()}));
    Check(!filtered.Contains("Private123")&&!filtered.Contains("steamapps"),"Private game and system DTOs");
    string Report(bool privacy,bool json)=>ReportExporter.Render(privacy,json,[new SpaceSample{Date=DateTime.Today,Free=10}],new(){["Private123"]=1},new(){["Private123"]=[new(@"C:\Users\Private123\<script>",@"error D:\Private123\<img>")]});
    var html=Report(false,false);
    Check(html.Contains("<svg")&&html.Contains("&lt;script&gt;")&&!html.Contains("<script>")&&html.Contains("@media print"),"HTML encoding");
    Check(!Report(true,false).Contains("Private123")&&!Report(true,true).Contains("Private123"),"private reports");
    var xml=TaskSchedulerClient.BuildTaskXml(@"C:\A&B\App.exe","Developer","Weekly","09:05",true);
    Check(new[]{"Monday","T09:05:00","LeastPrivilege","<StartWhenAvailable>true","<DisallowStartIfOnBatteries>true","A&amp;B","--profile Developer --portable"}.All(xml.Contains),"schedule XML");
    Reject(()=>TaskSchedulerClient.BuildTaskXml("x","Basic","Daily","25:00"),"invalid hour");
    Reject(()=>TaskSchedulerClient.BuildTaskXml("x","cmd","Daily","00:00"),"invalid profile");
    var portableDir=Folder("portable");
    File.WriteAllText(Path.Combine(portableDir,"portable.marker"),"");
    Check(AppSettings.TryActivatePortable(portableDir,false,Workflow.Local,out var dataDir)&&AppSettings.AppDataDirectory(Workflow.Local)==Path.Combine(portableDir,"Data"),"portable marker");
    AppSettings.ResetPortable();
    var restricted=new DirectoryInfo(dataDir);
    var beforeAcl=restricted.GetAccessControl();
    var deny=restricted.GetAccessControl();
    using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
    deny.AddAccessRule(new FileSystemAccessRule(identity.User,FileSystemRights.CreateFiles,AccessControlType.Deny));
    try{
        restricted.SetAccessControl(deny);
        Check(!AppSettings.TryActivatePortable(portableDir,true,Workflow.Local,out _)&&AppSettings.AppDataDirectory(Workflow.Local)==Path.Combine(Workflow.Local,"CleanupStudio"),"portable denied ACL");
    }finally{restricted.SetAccessControl(beforeAcl);}
    File.WriteAllText(Path.Combine(Folder("blocked"),"Data"),"keep");
    Check(!AppSettings.TryActivatePortable(Folder("blocked"),true,Workflow.Local,out _)&&!AppSettings.IsPortable,"portable fallback");
    var icon=new System.Windows.Forms.NotifyIcon{ContextMenuStrip=new System.Windows.Forms.ContextMenuStrip()};
    var menu=icon.ContextMenuStrip;
    Shell.DisposeTray(ref icon);
    Shell.DisposeTray(ref icon);
    Check(icon==null&&menu.IsDisposed,"tray and menu released");
    var signalKey=Guid.NewGuid().ToString();
    using var owner=Instance.Open(signalKey,out var first);
    using var second=Instance.Open(signalKey,out var duplicate);
    Check(first&&!duplicate&&second.Set()&&owner.WaitOne(500)&&!owner.WaitOne(0),"instance signal");
    var cliInputs=SprintThreeTests.CliInputs(sandbox);
    foreach(var args5 in new[]{new[]{"--dry-run","--json"},new[]{"--diagnostics-json"}}){
        var stdout=Console.Out;
        using var buffer=new StringWriter();
        int status;
        try{Console.SetOut(buffer);status=Cli.Run(args5,inputs:cliInputs);}finally{Console.SetOut(stdout);}
        Check(status==0&&JsonDocument.Parse(buffer.ToString()).RootElement.ValueKind==JsonValueKind.Object&&
            (args5.Length==1?buffer.ToString().Contains("\"ram\":1234"):buffer.ToString().Contains("\"dryRun\":true")),args5[0]);
    }
}
var startupFixture=new StartupItem{Enabled=false,Command="fixture.exe"};
var undoStamp=DateTime.UtcNow;
var historyFixture=new System.Collections.Generic.Dictionary<string,Shell.Previous>{{Shell.Identity(startupFixture),new(true,undoStamp)}};
Check(Shell.StartupRows([startupFixture],historyFixture).Single().Utc==undoStamp,"Startup undo timestamp");
var undoFile=new HistoryFile<Shell.Previous>(Path.Combine(sandbox,"startup-test"),"startup-history.json");
undoFile.Save(historyFixture);
Check(undoFile.Load()[Shell.Identity(startupFixture)].Utc==undoStamp,"Startup history persistence");
startupFixture.Enabled=true;
Check(!Shell.StartupRows([startupFixture],historyFixture).Any(),"Ignore reverted startup");
startupFixture.Enabled=false;startupFixture.Command="changed.exe";
Check(!Shell.StartupRows([startupFixture],historyFixture).Any(),"Reject substituted startup");
using(var emptyBar=new TaskbarProgress(0)){emptyBar.Report("1/2");Check(!emptyBar.Active,"No taskbar without HWND");}
Reject(()=>Shell.Card("AAAA"),"Reject invalid card");
SprintBTests.Run(sandbox,Check,Reject);
UpdaterTests.Run(sandbox,Check,Reject);
    AutomationTests.Run(sandbox,Check,Reject);
    SprintThreeTests.Run(sandbox,Check,Reject);
    RegressionTests.Run(sandbox,Check,Reject);
    EdgeCaseFuzzTests.Run(sandbox,Check,Reject);
    UpdateAdvisorTests.Run(sandbox,Check,Reject);
    SystemUpdatesTests.Run(Check);
    SelfUpdateTests.Run(sandbox,Check,Reject);
CheckRenderer();
Console.WriteLine($"{passed} passed");

}catch{
    testFailed=true;
    throw;
}finally{RemoveSandbox(sandbox,testFailed);}

static void RemoveSandbox(string sandbox,bool testFailed){
    for(int attempt=0;Directory.Exists(sandbox);attempt++){
        try{Directory.Delete(sandbox,true);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            if(attempt<30){
                System.Threading.Thread.Sleep(150);
            }else if(testFailed){
                // Keep the original assertion or timeout as the failure shown to the runner.
                Console.Error.WriteLine($"Test sandbox cleanup failed ({ex.GetType().Name}).");
                break;
            }else{
                throw;
            }
        }
    }
}
