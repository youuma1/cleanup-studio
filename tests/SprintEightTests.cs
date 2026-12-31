using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CleanupStudio;

internal static class SprintEightTests {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string newFileName,string existingFileName,IntPtr reserved);

    sealed class MockHttpHandler(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
            =>Task.FromResult(respond(request));
    }

    static void WriteFile(string path,byte[] data){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,data);
    }

    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string root=Directory.CreateDirectory(Path.Combine(sandbox,"sprint8")).FullName;

        // 1. System Health: Pending Reboot, Defender FILETIME age, SMART parser & asInvoker smoke
        var rebootPending=SystemHealth.ReadPendingReboot((k,v)=>
            k.EndsWith("RebootPending",StringComparison.Ordinal)?true:
            v=="PendingFileRenameOperations"?new[]{"\\??\\C:\\tmp\\a","","\\??\\C:\\tmp\\b"}:null);
        var rebootClean=SystemHealth.ReadPendingReboot((_,_)=>null);
        check(rebootPending.CbsPending&&!rebootPending.WindowsUpdatePending&&rebootPending.PendingFileRenames==2&&rebootPending.AnyPending&&
              !rebootClean.AnyPending,
            "SystemHealth.ReadPendingReboot reads CBS/WU/PendingFileRenameOperations accurately");

        DateTime now=new(2026,12,31,12,0,0,DateTimeKind.Utc);
        byte[] freshFt=BitConverter.GetBytes(now.AddHours(-6).ToFileTimeUtc());
        byte[] staleFt=BitConverter.GetBytes(now.AddDays(-14).ToFileTimeUtc());
        var defFresh=SystemHealth.ReadDefender(now,(k,v)=>v=="AVSignatureVersion"?"1.423.180.0":v=="SignaturesLastUpdated"?freshFt:v=="DisableRealtimeMonitoring"?0:null);
        var defStale=SystemHealth.ReadDefender(now,(k,v)=>v=="AVSignatureVersion"?"1.420.1.0":v=="SignaturesLastUpdated"?staleFt:v=="DisableRealtimeMonitoring"?0:null);
        var defOff=SystemHealth.ReadDefender(now,(k,v)=>v=="AVSignatureVersion"?"1.423.180.0":v=="DisableRealtimeMonitoring"?1:null);
        check(defFresh.Status=="Healthy"&&defFresh.AgeDays==0&&defFresh.RealTimeEnabled==true&&
              defStale.Status=="Outdated"&&defStale.AgeDays==14&&
              defOff.Status=="Disabled",
            "SystemHealth.ReadDefender computes signature age and disabled state from FILETIME");

        var smart=SystemHealth.ParseSmartSummary(
            "NVMe0|SSD|Healthy|7|41\r\nHDD1|HDD|Warning|95|52\r\nBadLineOnly\r\nBadWear|SSD|Healthy|999|999\r\n");
        check(smart.Length==3&&smart[0].WearPercent==7&&smart[0].TempC==41&&
              smart[1].Status=="Warning"&&smart[2].WearPercent==null&&smart[2].TempC==null,
            "SystemHealth.ParseSmartSummary parses valid metrics and ignores out-of-range values");
        var liveHealth=SystemHealth.Inspect(default,false,(_,key)=>key switch{
            "UEFISecureBootEnabled"=>1,"ActivePowerScheme"=>"381b4222-f694-41f0-9685-ff5bb260df2e",_=>null});
        check(liveHealth.SecureBoot=="Enabled"&&liveHealth.PowerPlan=="Balanced"&&SystemHealth.Inspect(default,false,(_,_)=>null).SecureBoot=="Unavailable",
            "Missing platform evidence is not a disabled Secure Boot flag");
        string healthWire=JsonSerializer.Serialize(liveHealth);
        check(liveHealth.Stores.Any(s=>s.Name=="WinSxS"&&s.Guidance.Contains("AnalyzeComponentStore",StringComparison.Ordinal))&&
              healthWire.Contains("\"reboot\"",StringComparison.Ordinal)&&
              healthWire.Contains("\"anyPending\"",StringComparison.Ordinal)&&
              healthWire.Contains("\"defender\"",StringComparison.Ordinal)&&
              healthWire.Contains("\"stores\"",StringComparison.Ordinal),
            "SystemHealth.Inspect exposes read-only WinSxS/Restore guidance and camelCase JSON wire contract");

        // 2. Browser Profile Inspector: separates cleanable cache from protected cookies/passwords/history/bookmarks
        string brLocal=Path.Combine(root,"br-local"),brRoam=Path.Combine(root,"br-roam");
        string chromeDef=Path.Combine(brLocal,@"Google\Chrome\User Data\Default");
        WriteFile(Path.Combine(chromeDef,"Cache","f_0001"),new byte[1200]);
        WriteFile(Path.Combine(chromeDef,"DawnCache","shader.bin"),new byte[800]);
        WriteFile(Path.Combine(chromeDef,@"Service Worker\CacheStorage","sw.dat"),new byte[500]);
        WriteFile(Path.Combine(chromeDef,"Cookies"),new byte[9999]);
        WriteFile(Path.Combine(chromeDef,"Login Data"),new byte[8888]);
        WriteFile(Path.Combine(chromeDef,"History"),new byte[7777]);
        WriteFile(Path.Combine(chromeDef,"Bookmarks"),new byte[6666]);
        string ffProf=Path.Combine(brLocal,@"Mozilla\Firefox\Profiles","xyz.default-release");
        string ffRoam=Path.Combine(brRoam,@"Mozilla\Firefox\Profiles","xyz.default-release");
        WriteFile(Path.Combine(ffProf,"cache2","entries","e1"),new byte[3000]);
        WriteFile(Path.Combine(ffRoam,"cookies.sqlite"),new byte[5555]);
        WriteFile(Path.Combine(ffRoam,"logins.json"),new byte[4444]);
        var profiles=BrowserProfileInspector.Inspect(brLocal,brRoam,default,proc=>proc=="chrome");
        var chP=profiles.Single(p=>p.Browser=="Chrome"&&p.ProfileName=="Default");
        var ffP=profiles.Single(p=>p.Browser=="Firefox");
        check(chP.CleanableCacheBytes==2500&&chP.Running&&
              chP.ProtectedDataPresent.Contains("Cookies")&&chP.ProtectedDataPresent.Contains("Passwords")&&
              chP.ProtectedDataPresent.Contains("History")&&chP.ProtectedDataPresent.Contains("Bookmarks")&&
              ffP.CleanableCacheBytes==3000&&!ffP.Running&&ffP.ProtectedDataPresent.Contains("Cookies"),
            "BrowserProfileInspector measures only cache folders (incl. DawnCache/CacheStorage) and protects user data");

        // 3. Anonymized Support Bundle (ZIP + secret/path scrubber + CLI --support-bundle)
        string secretUser="SecretAlice99",secretHost="CORP-LAPTOP-77";
        string sbHome=Path.Combine(root,"Users",secretUser);
        string sbLocal=Path.Combine(sbHome,"AppData","Local");
        Directory.CreateDirectory(sbLocal);
        var sbEnv=new UpdateSources.ProbeEnv(sbHome,sbLocal,Path.Combine(sbHome,"AppData","Roaming"),
            Path.Combine(root,"PF"),Path.Combine(root,"PD"),Path.Combine(sbHome,"Docs"),Path.Combine(root,"Sys32"),_=>null);
        var diag=SupportDiagnostics.Collect("2.4.0","Lite",true,null,sbEnv,winGetAvailable:true);
        var audit=new[]{
            new AuditEntry{Utc="2026-12-31T00:00:00Z",Kind="cleanup",Count=3,Bytes=4096,Status="ok",Reversible=true,
                Detail=$"Cleaned C:\\Users\\{secretUser}\\Temp with ghp_1234567890abcdef123456 Bearer secret.jwt.token api_key=topsecret on {secretHost}"}
        };
        string[] canaries=[@"C:\Users\Имя\Личное", @"\\SecretHost\share", "https://example.invalid/?sig=canary123", "ghp_abcdef1234567890","fixture@unit.invalid","hf_abcdef1234567890","S-1-5-21-111-222-333-444","sk-abcdef1234567890","Bearer secret.jwt.token"];
        foreach(string value in canaries)
            check(!SupportBundle.ScrubSecrets(value,sbEnv,secretUser,secretHost).Contains(value),"Support export rejects synthetic identity");
        foreach(bool csv in new[]{true,false}){
            string slice=StorageReport.RenderSlice(canaries.Select(v=>new StorageReport.SliceRow(v,"File",2,1,null)),csv,false);
            if(!csv)slice=string.Join("|",JsonSerializer.Deserialize<JsonElement>(slice).GetProperty("rows").EnumerateArray().Select(r=>r.GetProperty("name").GetString()));
            check(!canaries.Any(v=>slice.Contains(v,StringComparison.Ordinal))&&!slice.Contains("SecretHost")&&!slice.Contains("Имя")&&!slice.Contains("canary123"),
                "Disk slice excludes synthetic secrets "+(csv?"CSV":"JSON"));
        }
        string toxic=string.Join(" ",canaries)+" "+secretUser+" "+secretHost;
        void CanaryFree(string body,string channel){
            string decoded=WebUtility.HtmlDecode(body);
            check(!canaries.Append(secretUser).Append(secretHost).Any(v=>decoded.Contains(v,StringComparison.Ordinal))&&
                !decoded.Contains("SecretHost")&&!decoded.Contains("canary123"),"No private canaries in "+channel);
        }
        var exportInputs=new Cli.Inputs(sbHome,sbLocal,Path.Combine(sbHome,"Roaming"),()=>new{},(_,_)=>"",sbEnv,true,"Lite",
            AppsProvider:()=>[new InstalledAppEntry{DisplayName=toxic,Publisher=toxic,DisplayVersion=toxic,Scope="User"}],
            UpdatesProvider:_=>([new Package{Manager="pip",Source="pip",Name=toxic,Id="demo",Installed=toxic,Available="1.2",Environment=toxic}],[]));
        foreach(string format in new[]{"csv","html","json"}){
            string file=Path.Combine(root,"private-apps."+format);
            check(Cli.Run(["--apps-export","--privacy","--format",format,"--output",file,"--silent"],inputs:exportInputs)==0,"Private inventory "+format);
            CanaryFree(File.ReadAllText(file),"inventory "+format);
        }
        string output=Path.Combine(root,"private-updates.json");
        check(Cli.Run(["--updates-json","--privacy","--output",output,"--silent"],inputs:exportInputs)==0,"Private version fields");
        CanaryFree(File.ReadAllText(output),"private updates");
        var log=new AuditLogStore(Directory.CreateDirectory(Path.Combine(root,"audit-canary")).FullName);
        log.Append("update-check",1,88,"failed",false,toxic);
        CanaryFree(log.Export(true,true),"audit");
        CanaryFree(ReportExporter.Render(true,false,[],new(){[toxic]=88},new(){["Quarantine"]=[new(toxic,toxic)]}),"HTML");
        foreach(var value in canaries)
            reject(()=>Shell.CheckEnvironment(new(2,["Vendor.Tool"],[new("Vendor.Tool",value,"winget")],[],[],[[],[],[],[]],[])),
                "Migration rejects secret-shaped pins");
        var files=new[]{"Editor-1.2-x64.exe","Editor-3.1.zip","Editor-1.0-arm64.exe","Editor-beta-1.2.exe","Editor-1.0-2.0.exe"}
            .Select(n=>new SweeperItem{Name=n,Extension=Path.GetExtension(n),Category=n.EndsWith(".zip")?"archive":"installer"}).ToArray();
        DownloadsSweeper.MatchInstalled(files,[new InstalledAppEntry{DisplayName="Editor (64-bit)",DisplayVersion="1.2.0"}]);
        check(files[0].Match=="current"&&files[1].Match=="older"&&files.Skip(2).All(x=>x.Match==null),"Installer hints reject incompatible and ambiguous candidates");
        string uniquePath=Path.Combine(root,"canary-file.tmp");
        File.WriteAllBytes(uniquePath,[1,2,3]);
        var file1=FileGuard.Capture(uniquePath);
        var planJson=JsonSerializer.SerializeToElement(Shell.SummarizeSpace(("cleanup",new[]{file1}),("dev",new[]{file1,new ScanEntry{Length=1024}})));
        RpcContractTests.Verify("Hub","HealthReport",liveHealth with {
            Drives=[new("C:","SSD","Unknown",null,37,null)]
        });
        RpcContractTests.Verify("Hub","BrowserProfile",Shell.BrowserRow(chP,0,true));
        RpcContractTests.Verify("SpacePlan","Row",planJson.GetProperty("rows")[0]);
        check(true,"Serialized RPC rows match the actual nested UI declarations");
        var second=planJson.GetProperty("rows")[1];
        check(planJson.GetProperty("total").GetInt64()==3&&second.GetProperty("overlap").GetInt32()==1&&
            second.GetProperty("unknown").GetInt32()==1&&!planJson.ToString().Contains("canary-file"),"Space plan JSON counts each identity once and omits private names");
        var bundleInputs=new SupportBundle.Inputs("2.4.0","Lite",true,new AppSettings.SettingsData{ThemeMode="Dark",Language="ru"},
            diag,liveHealth,audit,4,2,sbEnv,secretUser,secretHost);
        string zipPath=Path.Combine(root,"support-bundle.zip");
        SupportBundle.WriteZip(zipPath,bundleInputs);
        string[] entryNames;
        var allText=new StringBuilder();
        using(var zf=ZipFile.OpenRead(zipPath)){
            entryNames=zf.Entries.Select(e=>e.FullName).ToArray();
            foreach(var e in zf.Entries){
                using var r=new StreamReader(e.Open(),Encoding.UTF8);
                allText.AppendLine(r.ReadToEnd());
            }
        }
        string dump=allText.ToString();
        CanaryFree(dump,"support bundle");
        var platformFixture=new PlatformHealth.Report("Enabled","Requires administrator","Available",
            [new("DISPLAY","Demo GPU","2026-12-01")],"Available",new(2,1,3));
        PlatformHealth.Report ParsePlatform(PlatformHealth.Report value)=>PlatformHealth.Parse(new WinGetOutput{Output=JsonSerializer.Serialize(value)});
        check(ParsePlatform(platformFixture).events.shutdowns==2&&
            ParsePlatform(platformFixture with {eventsStatus="Unavailable",events=null}).events==null,"Platform event counts distinguish unavailable from zero");
        reject(()=>ParsePlatform(platformFixture with {events=new(-1,0,1)}),"Reject invalid event counts");
        reject(()=>ParsePlatform(platformFixture with {drivers=[new("NET","Demo","bad-date")]}),"Reject invalid driver date");
        check(!dump.Contains("systemEvents30d")&&SupportBundle.BuildEntries(bundleInputs with {Events=platformFixture.events})["system-health.json"].Contains("systemEvents30d"),
            "Support bundle only includes aggregate counts with consent");
        check(entryNames.SequenceEqual(SupportBundle.EntryNames)&&
              !dump.Contains(secretUser,StringComparison.OrdinalIgnoreCase)&&
              !dump.Contains(secretHost,StringComparison.OrdinalIgnoreCase)&&
              !dump.Contains("ghp_",StringComparison.Ordinal)&&
              !dump.Contains("topsecret",StringComparison.Ordinal)&&
              !dump.Contains("secret.jwt.token",StringComparison.Ordinal)&&
              dump.Contains("[REDACTED]",StringComparison.Ordinal),
            "SupportBundle writes exact 5 anonymized entries and strips user paths, hostnames and tokens");
        reject(()=>SupportBundle.WriteZip(zipPath,bundleInputs),"SupportBundle refuses overwriting an existing archive");
        reject(()=>SupportBundle.WriteZip(Path.Combine(root,"bad.txt"),bundleInputs),"SupportBundle rejects non-.zip destination");

        string cliBundleZip=Path.Combine(root,"cli-bundle.zip");
        var cliInputs=new Cli.Inputs(sbHome,sbLocal,Path.Combine(sbHome,"AppData","Roaming"),()=>new{},(_,_)=>"",sbEnv,true,"Lite");
        check(Cli.Run(["--support-bundle",cliBundleZip,"--silent"],inputs:cliInputs)==0&&File.Exists(cliBundleZip)&&
              Cli.Run(["--support-bundle","--scan-json"],inputs:cliInputs)==2,
            "CLI --support-bundle creates anonymized ZIP and rejects conflicting flags");

        // 4. Opt-in Verified GitHub Releases Downloader (SHA256SUMS + redirect allowlist + fail-closed on tamper)
        byte[] payload=Encoding.UTF8.GetBytes("synthetic-release-binary-payload-v2.5");
        string goodSha=Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string badSha=new string('0',64);
        string dlDir=Directory.CreateDirectory(Path.Combine(root,"gh-dl")).FullName;
        string assetUrl="https://github.com/cli/cli/releases/download/v2.65.0/gh_2.65.0_win_amd64.zip";
        string sumsUrl="https://github.com/cli/cli/releases/download/v2.65.0/SHA256SUMS.txt";

        using(var okHttp=UpdateProviderCatalog.CreateGhHttp(new MockHttpHandler(req=>{
            if(req.RequestUri!.AbsoluteUri==sumsUrl)
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(goodSha+"  gh_2.65.0_win_amd64.zip\n")};
            if(req.RequestUri.AbsoluteUri==assetUrl){
                var redir=new HttpResponseMessage(HttpStatusCode.Found);
                redir.Headers.Location=new Uri("https://objects.githubusercontent.com/gh-asset-1");
                return redir;
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)};
        }))){
            var okRes=UpdateProviderCatalog.DownloadGitHubAssetAsync("cli/cli","gh_2.65.0_win_amd64.zip",assetUrl,sumsUrl,dlDir,default,okHttp).GetAwaiter().GetResult();
            check(okRes.Ok&&okRes.Sha256Verified&&okRes.Sha256==goodSha&&File.Exists(okRes.SavedPath)&&
                  Directory.GetFiles(dlDir,"*.tmp").Length==0,
                "DownloadGitHubAssetAsync follows validated GitHub CDN redirect and verifies SHA256SUMS");
        }

        string badDir=Directory.CreateDirectory(Path.Combine(root,"gh-dl-bad")).FullName;
        using(var tamperHttp=UpdateProviderCatalog.CreateGhHttp(new MockHttpHandler(req=>{
            if(req.RequestUri!.AbsoluteUri==sumsUrl)
                return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(badSha+" *gh_2.65.0_win_amd64.zip\n")};
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)};
        }))){
            var badRes=UpdateProviderCatalog.DownloadGitHubAssetAsync("cli/cli","gh_2.65.0_win_amd64.zip",assetUrl,sumsUrl,badDir,default,tamperHttp).GetAwaiter().GetResult();
            check(!badRes.Ok&&badRes.ErrorCode=="checksumMismatch"&&Directory.GetFiles(badDir).Length==0,
                "DownloadGitHubAssetAsync fails closed and deletes temp file on SHA-256 mismatch");
        }

        using(var ssrfHttp=UpdateProviderCatalog.CreateGhHttp(new MockHttpHandler(req=>{
            var redir=new HttpResponseMessage(HttpStatusCode.Found);
            redir.Headers.Location=new Uri("http://127.0.0.1/metadata");
            return redir;
        }))){
            var ssrfRes=UpdateProviderCatalog.DownloadGitHubAssetAsync("cli/cli","gh_2.65.0_win_amd64.zip",assetUrl,null,badDir,default,ssrfHttp).GetAwaiter().GetResult();
            check(!ssrfRes.Ok&&ssrfRes.ErrorCode=="unsafeRedirect"&&
                  !UpdateProviderCatalog.IsSafeDownloadRedirect(new Uri("http://github.com/a"))&&
                  !UpdateProviderCatalog.IsSafeDownloadRedirect(new Uri("https://evil.example/a"))&&
                  UpdateProviderCatalog.IsSafeDownloadRedirect(new Uri("https://release-assets.githubusercontent.com/a")),
                "DownloadGitHubAssetAsync blocks HTTP, loopback and third-party redirect hosts");
        }

        foreach(string manager in new[]{"Go","Poetry","vcpkg"}){
            string id=manager=="vcpkg"?"zlib:x64-windows":"demo";
            var tool=new UpdateSources.Tool(manager,Path.Combine(root,manager+".exe"),[],ExtraPath:root);
            var row=new Package{Manager=manager,Id=id};
            int writes=0;
            WinGetOutput Mock(System.Diagnostics.ProcessStartInfo psi,TimeSpan timeout,CancellationToken cancel){
                if(psi.UseShellExecute||psi.FileName!=tool.Exe||psi.Arguments.Length>0)throw new InvalidOperationException();
                string[] args=psi.ArgumentList.ToArray();
                if(args[0] is "install" or "self" or "upgrade"){
                    string[] expected=manager switch{
                        "Go"=>["install","github.com/org/demo@latest"],
                        "Poetry"=>["self","update"],_=>["upgrade",id,"--no-dry-run"]};
                    if(!args.SequenceEqual(expected)||timeout.TotalMinutes!=15)throw new InvalidDataException();
                    writes++;
                    return new WinGetOutput();
                }
                string v=writes==0?"1.0":"1.1";
                return new WinGetOutput{Output=manager switch{
                    "Go"=>$"\tpath\tgithub.com/org/demo\n\tmod\tgithub.com/org/demo\tv{v}\th1:foo\n",
                    "Poetry"=>$"Poetry (version {v})",_=>$"{id}  {v}  fixture"}};
            }
            var preview=UpdateSources.ManagedTool(tool,row,default,runner:Mock);
            reject(()=>UpdateSources.ManagedTool(tool,row,default,"stale",Mock),"Reject stale confirmation "+manager);
            check(writes==0,"Preview has no mutations "+manager);
            var result=UpdateSources.ManagedTool(tool,row,default,preview.Command+"\n"+preview.Version,Mock);
            check(writes==1&&result.Version.EndsWith("1.1"),"Single confirmed command and rescan "+manager);
            row.Pinned=true;
            reject(()=>UpdateSources.ManagedTool(tool,row,default,runner:Mock),"Reject pinned "+manager);
        }

        // 5. Extended rollback recipes (uv/pipx/Bun/Deno), Go/Poetry/vcpkg validation & new RPC contracts
        check(UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="uv",Id="ruff",FromVersion="0.8.0",ToVersion="0.9.0",Success=true})=="uv tool install ruff==0.8.0"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="pipx",Id="black",FromVersion="24.8.0",ToVersion="24.10.0",Success=true})=="pipx install black==24.8.0"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="Bun",Id="biome",FromVersion="1.9.0",ToVersion="1.9.4",Success=true})=="bun add --global biome@1.9.0"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="Deno",Id="deno",FromVersion="2.1.0",ToVersion="2.1.4",Success=true})=="deno upgrade --version 2.1.0",
            "RollbackRecipe supports uv, pipx, Bun and Deno");
        check(UpdateSources.IsValidGoModule("github.com/cli/cli/v2/cmd/gh")&&
              !UpdateSources.IsValidGoModule("--evil")&&!UpdateSources.IsValidGoModule("https://evil.com/x")&&
              UpdateSources.ManagedActionPreview("Go","github.com/cli/cli/v2/cmd/gh")=="go install github.com/cli/cli/v2/cmd/gh@latest"&&
              UpdateSources.ManagedActionPreview("Poetry","poetry")=="poetry self update"&&
              UpdateSources.ManagedActionPreview("vcpkg","zlib")=="vcpkg upgrade --no-dry-run",
            "ManagedActionPreview validates Go modules, Poetry and vcpkg safely");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":810,"method":"trust.bundle","params":{"preview":true}}""").Method=="trust.bundle"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":811,"method":"hub.pipCheck","params":{}}""").Method=="hub.pipCheck"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":812,"method":"hub.github.download","params":{"repo":"cli/cli"}}""").Method=="hub.github.download"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":813,"method":"hub.reveal","params":{"id":"12345678-1234-1234-1234-123456789012"}}""").Method=="hub.reveal",
            "RPC accepts trust.bundle, hub.pipCheck, hub.github.download and hub.reveal");

        // 6. AI Radar 5.0 (SD WebUI Forge + GPT4All + Jan + KoboldCpp + InvokeAI)
        string aiHome=Directory.CreateDirectory(Path.Combine(root,"ai5")).FullName;
        string aiLocal=Path.Combine(aiHome,"Local");
        WriteFile(Path.Combine(aiHome,"stable-diffusion-webui-forge","models","Stable-diffusion","flux.safetensors"),new byte[4096]);
        WriteFile(Path.Combine(aiHome,"stable-diffusion-webui-forge","models","Lora","detail.safetensors"),new byte[4096]);
        WriteFile(Path.Combine(aiLocal,"nomic.ai","GPT4All","mistral.gguf"),new byte[4096]);
        WriteFile(Path.Combine(aiHome,"jan","models","llama3.gguf"),new byte[4096]);
        WriteFile(Path.Combine(aiHome,"koboldcpp","models","kcpp.gguf"),new byte[4096]);
        WriteFile(Path.Combine(aiHome,"invokeai","models","sdxl.safetensors"),new byte[4096]);
        var aiScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=aiHome,LocalAppData=aiLocal,AppData=Path.Combine(aiHome,"Roam"),
            IncludeDefaultCaches=false,MinModelBytes=1024
        },default);
        check(aiScan.Items.Any(i=>i.Platform=="Stable Diffusion WebUI"&&i.ComponentFolder=="stable-diffusion")&&
              aiScan.Items.Any(i=>i.Platform=="Stable Diffusion WebUI"&&i.ComponentFolder=="lora")&&
              aiScan.Items.Any(i=>i.Platform=="GPT4All")&&
              aiScan.Items.Any(i=>i.Platform=="Jan")&&
              aiScan.Items.Any(i=>i.Platform=="KoboldCpp")&&
              aiScan.Items.Any(i=>i.Platform=="InvokeAI"),
            "AI Radar 5.0 discovers Stable Diffusion WebUI component folders, GPT4All, Jan, KoboldCpp and InvokeAI");

        // 7. Disk X-Ray real NTFS hardlink physical deduplication + cloud placeholder attribute test
        string hlDir=Directory.CreateDirectory(Path.Combine(root,"hardlinks")).FullName;
        string hlOrig=Path.Combine(hlDir,"orig.bin");
        WriteFile(hlOrig,new byte[8192]);
        bool linked1=CreateHardLink(Path.Combine(hlDir,"link1.bin"),hlOrig,IntPtr.Zero);
        bool linked2=CreateHardLink(Path.Combine(hlDir,"link2.bin"),hlOrig,IntPtr.Zero);
        string cloudFile=Path.Combine(hlDir,"cloud-placeholder.dat");
        WriteFile(cloudFile,new byte[16384]);
        File.SetAttributes(cloudFile,File.GetAttributes(cloudFile)|FileAttributes.Offline);
        try{
            var diskScan=DiskAnalyzer.Analyze(hlDir,default,null,null,null,0,20,20,2);
            check(linked1&&linked2&&diskScan.Totals.HardlinkDuplicates==2&&diskScan.Totals.HardlinkSavedBytes==16384&&
                  diskScan.Totals.CloudOnly>=1&&diskScan.CloudFiles.Any(c=>c.Path.EndsWith("cloud-placeholder.dat",StringComparison.OrdinalIgnoreCase)),
                "Disk X-Ray deduplicates NTFS hardlinks without double-counting physical bytes and isolates Offline placeholders");
            check((diskScan.Root.StorageFlags&3)==3&&diskScan.HardlinkIds.Count==1,
                "Disk X-Ray exposes hardlink and offline markers for the branch");
            check(diskScan.Root.TotalPhysical==8192+diskScan.Totals.CloudPhysical&&
                diskScan.Root.TotalCloud==diskScan.Totals.CloudLogical-diskScan.Totals.CloudPhysical,
                "Disk X-Ray branch physical and cloud metadata preserve deduplication");
            string sparseDir=Directory.CreateDirectory(Path.Combine(hlDir,"sparse")).FullName;
            if(SparseTestHelper.TryCreateSparseGguf(Path.Combine(sparseDir,"sparse.gguf"),4*1024*1024)){
                var sparse=DiskAnalyzer.Analyze(sparseDir,default,null,null,null,0,20,20,2);
                check((sparse.Root.StorageFlags&4)!=0&&sparse.Root.TotalPhysical<sparse.Root.TotalBytes,
                    "Disk X-Ray sparse marker reports allocated instead of logical size");
            }
            string siblings=Path.Combine(hlDir,"siblings");
            string left=Path.Combine(siblings,"left","original.bin");
            string right=Path.Combine(Directory.CreateDirectory(Path.Combine(siblings,"right")).FullName,"alias.bin");
            WriteFile(left,new byte[8192]);
            check(CreateHardLink(right,left,IntPtr.Zero),"Disk X-Ray cross-branch hardlink fixture created");
            var split=DiskAnalyzer.AnalyzeInternal(siblings,default,null,null,null,0,20,20,1,0,0,0,null,null,false,true);
            check(split.Root.TotalPhysical==8192&&split.Root.Children.All(n=>(n.StorageFlags&1)!=0),
                "Disk X-Ray parallel merge marks both hardlink branches and counts one allocation");
        }finally{
            try{File.SetAttributes(cloudFile,FileAttributes.Normal);}catch{}
        }

        // 8. Seeded fuzzing (seed 20261232) on Sprint 8 parsers
        var rng=new Random(20261232);
        const string alpha="abcXYZ0123456789 \t\r\n|:/\\.*-_=+?@#\u202E\x1bКИРИЛЛИЦА";
        string Rand(int max){
            int n=rng.Next(0,max+1);
            var ch=new char[n];
            for(int i=0;i<n;i++)ch[i]=alpha[rng.Next(alpha.Length)];
            return new string(ch);
        }
        for(int i=0;i<250;i++){
            string s=Rand(120);
            _ = SystemHealth.ParseSmartSummary(s);
            _ = SupportBundle.ScrubSecrets(s,sbEnv,secretUser,secretHost);
            _ = UpdateProviderCatalog.ParseExpectedSha256(s,"file.zip");
            _ = UpdateSources.IsValidGoModule(s);
            _ = SystemStorageAnalyzer.ParseDismAnalysis(s);
        }
        check(true,"Fuzz: Sprint 8 parsers (SMART, SupportBundle scrubber, SHA256SUMS, Go modules, DISM) survive 250 seeded inputs");
    }
}
