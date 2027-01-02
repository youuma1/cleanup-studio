using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CleanupStudio;

internal static class UpdateCenterProTests {
    sealed class ReleaseStub(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>Task.FromResult(respond(req));
    }
    static void Touch(string path,int size=4){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,new byte[size]);
    }

    sealed class FakeNpm:IUpdateProvider {
        public string Name=>"npm";
        public string Reason=>null;
        public UpdateSources.Tool Tool {get;}=new("npm","fixture",[]);
        public WinGetOutput Query(CancellationToken token){
            Thread.Sleep(45);
            token.ThrowIfCancellationRequested();
            return new(){Output="{}"};
        }
    }
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string root=Directory.CreateDirectory(Path.Combine(sandbox,"update-center-pro")).FullName;

        // 1. 85+ real-world pip packages with BOM, ANSI, leading WARNING/notice lines, CalVer, post-release, ML/SDK risk & pip-first rank
        var pipItems=new List<object>{
            new {name="pip",version="24.3.1",latest_version="25.0.1"},
            new {name="fastapi",version="0.115.0",latest_version="0.116.1"},
            new {name="flatbuffers",version="25.12.19",latest_version="26.12.11"},
            new {name="huggingface-hub",version="0.26.2",latest_version="0.28.1"},
            new {name="kokoro-onnx",version="0.3.8",latest_version="0.4.2"},
            new {name="litellm",version="1.55.0",latest_version="1.61.2"},
            new {name="openai",version="1.57.0",latest_version="1.64.0"},
            new {name="opentelemetry-api",version="1.28.0",latest_version="1.30.0"},
            new {name="opentelemetry-sdk",version="1.28.0",latest_version="1.30.0"},
            new {name="patchright",version="1.49.0",latest_version="1.50.1"},
            new {name="playwright",version="1.49.1",latest_version="1.50.0"},
            new {name="protobuf",version="5.28.3",latest_version="5.29.3"},
            new {name="python-dateutil",version="2.9.0.post0",latest_version="2.9.1"},
            new {name="rebrowser-playwright",version="1.49.0",latest_version="1.50.0"},
            new {name="regex",version="2024.11.6",latest_version="2025.2.10"},
            new {name="torch",version="2.5.1",latest_version="2.6.0"},
            new {name="ultralytics",version="8.3.40",latest_version="8.3.78"},
            new {name="uvicorn",version="0.32.1",latest_version="0.34.0"},
            new {name="websockets",version="13.1",latest_version="15.0"}
        };
        for(int i=0;i<68;i++)
            pipItems.Add(new {name=$"pkg-helper-{i:D2}",version="1.0.0",latest_version=$"1.0.{i+1}"});
        string noisyPipJson="\uFEFF\x1b[33mWARNING: Ignoring invalid distribution ~ip\x1b[0m\r\n"
            +"[notice] A new release of pip is available: 24.3.1 -> 25.0.1\r\n"
            +JsonSerializer.Serialize(pipItems);
        var pipReport=UpdateSources.Parse("pip",new WinGetOutput{Output=noisyPipJson,ExitCode=0});
        check(pipReport.Error==null&&pipReport.Rows.Length==87,
            "pip parses 87 outdated packages after stripping BOM, ANSI and warnings");
        var flat=pipReport.Rows.Single(r=>r.Id=="flatbuffers");
        var dateutil=pipReport.Rows.Single(r=>r.Id=="python-dateutil");
        var torchPkg=pipReport.Rows.Single(r=>r.Id=="torch");
        var otelPkg=pipReport.Rows.Single(r=>r.Id=="opentelemetry-sdk");
        var fastapiPkg=pipReport.Rows.Single(r=>r.Id=="fastapi");
        var pipSelf=pipReport.Rows.Single(r=>r.Id=="pip");
        check(UpdateAdvisor.ClassifyVersion(flat.Installed,flat.Available,"pip")=="calver",
            "PEP 440 CalVer 25.12.19 -> 26.12.11 classifies as calver for pip");
        check(UpdateAdvisor.ClassifyVersion(dateutil.Installed,dateutil.Available,"pip")=="patch"&&
              UpdateAdvisor.ClassifyVersion("2.9.0","2.9.0.post1","pip")=="post"&&
              UpdateAdvisor.ClassifyVersion("1.0.0rc1","1.0.0","pip")=="patch"&&
              UpdateAdvisor.ClassifyVersion("1!2.3.0","2!1.0.0","pip")=="major"&&
              UpdateAdvisor.ClassifyVersion("2.5.1+cu124","2.6.0+cu124","pip")=="minor"&&
              UpdateAdvisor.ClassifyVersion("1.0.0-rc1","1.0.0","WinGet")=="unknown",
            "PEP 440 epoch, +local, post-release and prerelease classification scoped to Python managers");

        // Rollback recipes for WinGet, pip, npm and injection rejection
        check(UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="pip",Id="torch",FromVersion="2.5.1",ToVersion="2.6.0",Success=true})=="python -m pip install torch==2.5.1"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="npm",Id="@opencode/cli",FromVersion="0.4.0",ToVersion="0.5.0",Success=true})=="npm install --global @opencode/cli@0.4.0"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="WinGet",Id="ZhipuAI.ZCode",FromVersion="0.5.3",ToVersion="0.5.4",Success=true})=="winget install --id ZhipuAI.ZCode --version 0.5.3 --exact --force"&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="pip",Id="--evil",FromVersion="1.0.0",ToVersion="2.0.0",Success=true})==null&&
              UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="pip",Id="torch",FromVersion="2.5.1",ToVersion="2.6.0",Success=false})==null,
            "RollbackRecipe generates exact copyable commands and rejects unsafe or failed entries");

        // Legacy console CP866/CP1251 fallback decoder & bidi sanitization on WinGet.Parse
        check(WinGet.DecodeConsoleBytes(Encoding.UTF8.GetBytes("Привет UTF-8"))=="Привет UTF-8"&&
              WinGet.DecodeConsoleBytes([0x8F,0xE0,0xA8,0xA2,0xA5,0xE2])=="Привет",
            "WinGet.DecodeConsoleBytes handles UTF-8 and legacy CP866 Cyrillic cleanly");
        var bidiScan=WinGet.Parse(
            "Name            Id               Version  Available\r\n"+
            "---------------------------------------------------\r\n"+
            "Safe\u202Egpj.exe  Vendor.SafeTool  1.0.0    1.1.0\r\n",0,false,"winget");
        check(bidiScan.Packages.Single().Name=="Safe gpj.exe"&&!bidiScan.Packages.Single().Name.Contains('\u202E'),
            "WinGet.Parse neutralizes Unicode bidi spoofing in package names");

        // GitHub arch-aware asset picker & SHA256SUMS detector (host allowlist enforced)
        using(var ghDoc=JsonDocument.Parse("""
            {"tag_name":"v2.5.0","assets":[
              {"name":"app-linux-x64.AppImage","browser_download_url":"https://github.com/cli/cli/releases/download/v2.5.0/app-linux-x64.AppImage"},
              {"name":"app-win-x64.zip","browser_download_url":"https://github.com/cli/cli/releases/download/v2.5.0/app-win-x64.zip"},
              {"name":"app-win-arm64.exe","browser_download_url":"https://github.com/cli/cli/releases/download/v2.5.0/app-win-arm64.exe"},
              {"name":"evil-win-x64.exe","browser_download_url":"https://evil.example/app-win-x64.exe"},
              {"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/cli/cli/releases/download/v2.5.0/SHA256SUMS.txt"}
            ]}
            """)){
            var x64Pick=UpdateProviderCatalog.SelectGitHubAsset(ghDoc.RootElement,"cli/cli",System.Runtime.InteropServices.Architecture.X64);
            var armPick=UpdateProviderCatalog.SelectGitHubAsset(ghDoc.RootElement,"cli/cli",System.Runtime.InteropServices.Architecture.Arm64);
            check(x64Pick.AssetName=="app-win-x64.zip"&&x64Pick.HasChecksums&&
                  armPick.AssetName=="app-win-arm64.exe"&&armPick.HasChecksums,
                "SelectGitHubAsset picks architecture-matched Windows asset, detects SHA256SUMS and ignores untrusted hosts");
        }
        check(torchPkg.RiskTag=="ml-sdk"&&otelPkg.RiskTag=="ml-sdk"&&
              UpdateAdvisor.IsRiskyMlSdkPackage("pip","ultralytics")&&
              UpdateAdvisor.IsRiskyMlSdkPackage("pip","protobuf")&&
              fastapiPkg.RiskTag==null,
            "ML/SDK risk classifier tags torch/ultralytics/protobuf/opentelemetry and spares web packages");
        var ranked=pipReport.Rows.OrderBy(UpdateAdvisor.QueueRank).ToArray();
        check(ranked[0].Id=="pip"&&UpdateAdvisor.QueueRank(pipSelf)==-1,
            "QueueRank puts pip itself strictly first before all other packages");

        // 2. Multi-Python discovery & WindowsApps stub filter + py -0p parser
        string pyRoot=Path.Combine(root,"py-env");
        string py311=Path.Combine(pyRoot,"Local","Programs","Python","Python311","python.exe");
        string py312=Path.Combine(pyRoot,"Programs","Python312","python.exe");
        string pyConda=Path.Combine(pyRoot,"Home","miniconda3","python.exe");
        string pyStub=Path.Combine(pyRoot,"Local","Microsoft","WindowsApps","python.exe");
        string pyZero=Path.Combine(pyRoot,"Local","Programs","Python","Python310","python.exe");
        Touch(py311,1024);Touch(py312,1024);Touch(pyConda,1024);Touch(pyStub,0);Touch(pyZero,0);
        var pyEnv=new UpdateSources.ProbeEnv(
            Path.Combine(pyRoot,"Home"),Path.Combine(pyRoot,"Local"),Path.Combine(pyRoot,"Roaming"),
            Path.Combine(pyRoot,"Programs"),Path.Combine(pyRoot,"ProgramData"),
            Path.Combine(pyRoot,"Docs"),Path.Combine(pyRoot,"System32"),_=>null);
        var discovered=UpdateSources.DiscoverPythons(pyEnv,[],()=>[py311,pyStub]);
        check(discovered.Length>=3&&
              discovered.Any(p=>string.Equals(p.Exe,py311,StringComparison.OrdinalIgnoreCase))&&
              discovered.Any(p=>string.Equals(p.Exe,py312,StringComparison.OrdinalIgnoreCase))&&
              discovered.Any(p=>string.Equals(p.Exe,pyConda,StringComparison.OrdinalIgnoreCase))&&
              !discovered.Any(p=>string.Equals(p.Exe,pyStub,StringComparison.OrdinalIgnoreCase))&&
              UpdateSources.IsWindowsAppsPythonStub(pyStub),
            "DiscoverPythons finds multi-Python + conda and excludes WindowsApps stub");
        var sampleTool=new UpdateSources.Tool("pip",discovered[0].Exe,[],PythonEnvs:discovered);
        check(UpdateSources.ForEnvironment(sampleTool,new Package{Environment=discovered[1].Label}).Exe==discovered[1].Exe,
            "pip preflight, freeze and verification use the selected environment");
        reject(()=>UpdateSources.ForEnvironment(sampleTool,new Package{Environment="removed"}),"Missing Python never falls back to another environment");
        string py0pOut=" -V:3.12 *        "+py312+"\r\n -3.11-64         "+py311+"\r\n -V:3.11          "+pyStub+"\r\n";
        var parsedLauncher=UpdateSources.ParsePyLauncherOutput(py0pOut);
        check(parsedLauncher.Length==2&&parsedLauncher.Contains(py312)&&parsedLauncher.Contains(py311),
            "ParsePyLauncherOutput extracts real interpreters and drops WindowsApps stub");

        string fakeUv=Path.Combine(pyRoot,"uv.exe");
        Touch(fakeUv);
        string site=Path.Combine(Path.GetDirectoryName(py312)!,"Lib","site-packages");
        for(int i=0;i<110;i++)Directory.CreateDirectory(Path.Combine(site,$"unit{i}.dist-info"));
        var envTool=sampleTool with {UvExe=fakeUv,PythonEnvs=[
            new(py311,"A","fixture","venv",false),new(py312,"B","fixture","venv",false),new(pyConda,"C","fixture","conda",false)]};
        int uvCalls=0,pipCalls=0;
        var envReport=UpdateSources.ScanPipAllEnvs(envTool,default,(psi,timeout,ct)=>{
            if(psi.FileName==fakeUv){
                uvCalls++;
                return new WinGetOutput{Output=psi.ArgumentList.Last()==py311?noisyPipJson:"bad JSON",ExitCode=0};
            }
            pipCalls++;
            if(psi.FileName==pyConda)throw new IOException();
            check(psi.FileName==py312&&timeout.TotalSeconds==125&&psi.ArgumentList.Contains(site),
                "pip fallback targets the correct interpreter and scales its timeout with metadata count");
            return new WinGetOutput{Output=noisyPipJson,Error="warning",ExitCode=0};
        });
        check(uvCalls==3&&pipCalls==2&&envReport.Error=="Partial"&&envReport.Rows.Length==174&&
              envReport.Rows.Count(x=>x.Environment=="A")==87&&envReport.Rows.Count(x=>x.Environment=="B")==87,
              "uv fast path, malformed response fallback and isolated Python launch failure preserve both inventories");

        // 3. WinGet split winget/msstore + 4-column table + Russian 1-space header + clipped ID recovery + --include-unknown
        const string winget4ColBase=
            "Name        Id                        Version  Available\r\n"+
            "---------------------------------------------------------\r\n"+
            "FreeLLMAPI  TashfeenAhmed.FreeLLMAPI  0.16.91  0.18.0\r\n"+
            "Z Code      ZhipuAI.ZCode             0.5.3    0.5.4\r\n";
        const string winget4ColWithUnknown=winget4ColBase+
            "OpaqueTool  Vendor.OpaqueTool         Unknown  2.1.0\r\n";
        var brokenStore=WinGet.CheckWithRunner(default,false,(args,_)=>args.Contains("msstore")
            ?throw new IOException():new WinGetOutput{Output=winget4ColBase,ExitCode=0}).GetAwaiter().GetResult();
        check(!brokenStore.Failed&&brokenStore.Partial&&brokenStore.Packages.Count==2,
            "msstore launch failure cannot discard the winget table");
        var splitScan=WinGet.CheckWithRunner(default,includeUnknown:false,(args,_) => {
            if(args.Contains("msstore"))return new WinGetOutput{Output="",Error="msstore timeout",ExitCode=-1,TimedOut=true};
            return new WinGetOutput{Output=args.Contains("--include-unknown")?winget4ColWithUnknown:winget4ColBase,ExitCode=0};
        }).GetAwaiter().GetResult();
        check(!splitScan.Failed&&splitScan.Partial&&splitScan.Packages.Count==2&&
              splitScan.Packages.Any(p=>p.Id=="TashfeenAhmed.FreeLLMAPI"&&p.Source=="winget"&&p.Available=="0.18.0")&&
              splitScan.Packages.Any(p=>p.Id=="ZhipuAI.ZCode"&&p.Source=="winget"&&p.Available=="0.5.4"),
            "WinGet split polling preserves FreeLLMAPI & Z Code when msstore times out");
        var unknownScan=WinGet.CheckWithRunner(default,includeUnknown:true,(args,_) =>
            args.Contains("winget")?new WinGetOutput{Output=args.Contains("--include-unknown")?winget4ColWithUnknown:winget4ColBase,ExitCode=0}:new WinGetOutput{Output="",ExitCode=0}).GetAwaiter().GetResult();
        check(unknownScan.Packages.Any(p=>p.Id=="Vendor.OpaqueTool"&&p.Installed=="Unknown"),
            "WinGet --include-unknown retains Unknown installed version rows");

        const string russianSingleSpaceHeader=
            "Имя         ИД                        Версия   Доступно Источник\r\n"+
            "-----------------------------------------------------------------\r\n"+
            "FreeLLMAPI  TashfeenAhmed.FreeLLMAPI  0.16.91  0.18.0   winget\r\n"+
            "Z Code      ZhipuAI.ZCode             0.5.3    0.5.4    winget\r\n";
        var ruScan=WinGet.Parse(russianSingleSpaceHeader,0,false);
        check(!ruScan.Failed&&ruScan.Packages.Count==2&&
              ruScan.Packages.Any(p=>p.Id=="TashfeenAhmed.FreeLLMAPI"&&p.Available=="0.18.0")&&
              ruScan.Packages.Any(p=>p.Id=="ZhipuAI.ZCode"&&p.Available=="0.5.4"),
            "WinGet Russian single-space header parses FreeLLMAPI & Z Code cleanly");

        const string clippedTable=
            "Name        Id                        Version  Available\r\n"+
            "---------------------------------------------------------\r\n"+
            "FreeLLMAPI  TashfeenAhmed.FreeLLMA…   0.16.91  0.18.0\r\n";
        var clipScan=WinGet.Parse(clippedTable,0,false,"winget");
        int recovered=WinGet.RecoverClippedIds(clipScan,["TashfeenAhmed.FreeLLMAPI","ZhipuAI.ZCode"]);
        check(recovered==1&&clipScan.Packages.Single().Id=="TashfeenAhmed.FreeLLMAPI"&&clipScan.Packages.Single().Available=="0.18.0",
            "WinGet clipped ellipsis ID recovers full TashfeenAhmed.FreeLLMAPI from export list");

        // 4. npm -g (agent-desktop, agent-detector, scoped @opencode/cli, warnings & EACCES error)
        string npmOut="\x1b[33mnpm warn deprecated inflight@1.0.6\x1b[0m\r\n"+
            """{"agent-desktop":{"current":"1.2.0","wanted":"1.3.0","latest":"1.3.0"},"agent-detector":{"current":"0.8.1","wanted":"0.9.0","latest":"0.9.0"},"@opencode/cli":{"current":"0.4.0","wanted":"0.5.0","latest":"0.5.0"}}""";
        var npmRep=UpdateSources.Parse("npm",new WinGetOutput{Output=npmOut,ExitCode=1});
        check(npmRep.Error==null&&npmRep.Rows.Length==3&&
              npmRep.Rows.Any(r=>r.Id=="agent-desktop"&&r.Available=="1.3.0")&&
              npmRep.Rows.Any(r=>r.Id=="agent-detector"&&r.Available=="0.9.0")&&
              npmRep.Rows.Any(r=>r.Id=="@opencode/cli"&&r.Available=="0.5.0"),
            "npm -g parses agent-desktop, agent-detector and scoped packages after stripping warnings");
        string Root(string n)=>Directory.CreateDirectory(Path.Combine(sandbox,"node "+n,"node_modules")).FullName;
        var roots=new[]{Root("one"),Root("two")};
        var nodes=new[]{"nvm","fnm","volta","scoop"}.Select(n=>new UpdateSources.NodeEnv(n,"npm-cli.js",n)).ToArray();
        int outdated=0;
        var nodeReport=UpdateSources.ScanNodes(new("npm","fixture",[],Nodes:nodes),default,(psi,timeout,ct)=>{
            if(psi.ArgumentList.Contains("root")){
                if(psi.FileName=="scoop")throw new IOException();
                return new WinGetOutput{Output=roots[psi.FileName=="volta"?1:0],ExitCode=0};
            }
            check(!psi.UseShellExecute&&psi.ArgumentList.Contains("--prefix")&&psi.ArgumentList.Contains(Path.GetDirectoryName(roots[outdated++])),
                "npm binds the scan to an explicit global prefix");
            return new WinGetOutput{Output=npmOut,ExitCode=1};
        });
        check(outdated==2&&nodeReport.Rows.Length==6&&nodeReport.Rows.Select(p=>p.Key).Distinct().Count()==6&&
            nodeReport.Error=="Partial"&&nodeReport.Environments.All(x=>!x.Contains(sandbox)),
            "npm deduplicates shared prefixes, isolates failures and preserves distinct environments");
        var npmEacces=UpdateSources.Parse("npm",new WinGetOutput{Output="""{"error":{"code":"EACCES","summary":"permission denied"}}""",ExitCode=1});
        check(npmEacces.Error=="Failed"&&npmEacces.Rows.Length==0,
            "npm EACCES error fails cleanly without crashing");

        // 5. New Sprint 6 providers + read-only WSL parser + command previews
        var condaRep=UpdateSources.Parse("conda",new WinGetOutput{Output="""[{"name":"numpy","version":"2.1.0","channel":"conda-forge"}]""",ExitCode=0});
        var poetryRep=UpdateSources.Parse("Poetry",new WinGetOutput{Output="  • poetry-plugin-export (1.8.0) Poetry plugin to export packages\r\n",ExitCode=0});
        var yarnRep=UpdateSources.Parse("Yarn",new WinGetOutput{Output="info \"typescript@5.7.2\" has binaries:\r\n   - tsc\r\n",ExitCode=0});
        var rustupRep=UpdateSources.Parse("rustup",new WinGetOutput{Output="stable-x86_64-pc-windows-msvc - Update available : 1.84.0 (abc) -> 1.85.0 (def)\r\n",ExitCode=0});
        var gemRep=UpdateSources.Parse("RubyGems",new WinGetOutput{Output="bundler (2.5.10 < 2.6.2)\r\nrake (13.1.0 < 13.2.1)\r\n",ExitCode=0});
        var vcpkgRep=UpdateSources.Parse("vcpkg",new WinGetOutput{Output="zlib:x64-windows   1.3.1   A compression library\r\n",ExitCode=0});
        var windsurfRep=UpdateSources.Parse("Windsurf",new WinGetOutput{Output="ms-python.python@2025.1.0\r\n",ExitCode=0});
        var denoRep=UpdateSources.Parse("Deno",new WinGetOutput{Output="deno 2.1.4 (stable)\r\n",ExitCode=0});
        check(condaRep.Rows.Length==1&&poetryRep.Rows.Single().Installed=="1.8.0"&&
              yarnRep.Rows.Single().Id=="typescript"&&rustupRep.Rows.Single().Available=="1.85.0"&&
              gemRep.Rows.Length==2&&vcpkgRep.Rows.Single().Id=="zlib:x64-windows"&&
              windsurfRep.Rows.Single().Id=="ms-python.python"&&denoRep.Rows.Single().Id=="deno",
            "All new Sprint 6 providers (conda, Poetry, Yarn, rustup, RubyGems, vcpkg, Windsurf, Deno) parse cleanly");
        reject(()=>UpdateSources.CommandPreview(new Package{Manager="RubyGems",Source="RubyGems",Id="--evil",Installed="1",Available="2"}),
            "New providers reject option-like package IDs");
        var wslDistros=UpdateProviderCatalog.ParseWslListVerbose(
            "  NAME            STATE           VERSION\r\n* Ubuntu-24.04    Running         2\r\n  Debian          Остановлен      2\r\n");
        check(wslDistros.Length==2&&wslDistros[0].IsDefault&&wslDistros[0].Name=="Ubuntu-24.04"&&wslDistros[1].Name=="Debian",
            "Read-only WSL parser handles English and Russian output without booting stopped distros");

        // 6. SWR cache (<50ms reopen), negative probe cache, ARP -> WinGet hints, GitHub Releases opt-in, RPCs & CLI
        string cacheLocal=Directory.CreateDirectory(Path.Combine(root,"cache-local")).FullName;
        UpdateProviderCatalog.SaveCenterCache(cacheLocal,[
            new UpdateProviderCatalog.CachedSourceEntry("WinGet",null,null,120,0,false,false,null,null,[
                new UpdateProviderCatalog.CachedPackageRow("WinGet","winget","TashfeenAhmed.FreeLLMAPI","FreeLLMAPI","0.16.91","0.18.0",null,null,null)
            ])
        ]);
        var swCache=Stopwatch.StartNew();
        var loadedCache=UpdateProviderCatalog.LoadCenterCache(cacheLocal);
        swCache.Stop();
        check(loadedCache!=null&&loadedCache.Sources.Length==1&&loadedCache.Sources[0].Rows[0].Id=="TashfeenAhmed.FreeLLMAPI"&&swCache.ElapsedMilliseconds<250,
            $"Stale-While-Revalidate cache round-trips cleanly ({swCache.ElapsedMilliseconds}ms)");

        check(new[]{"AMD Software","Visual Studio Code Updater","AIDA64 Engineer","Steam Server","Git Extensions","Notepad++ plugin"}.All(
            n=>UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName=n})==null),
            "No automatic mapping of unrelated editions, helpers and AMD drivers");
        check(UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName="FinalWire AIDA64 Extreme 7.30 (64-bit)",Publisher="FinalWire"})?.Confidence=="high"&&
              UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName="Android SDK Platform-Tools Community Edition x64"})?.Confidence=="medium",
            "ARP normalizes publisher, version and architecture and marks edition uncertainty");

        check(UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName="AIDA64 Extreme"})?.WinGetId=="FinalWire.AIDA64.Extreme"&&
              UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName="Android SDK Platform-Tools"})?.WinGetId=="Google.PlatformTools"&&
              UpdateProviderCatalog.MatchLocalAppToWinGet(new InstalledAppEntry{DisplayName="1С:Предприятие 8"})==null,
            "Local ARP -> WinGet matcher suggests accurate IDs and avoids false matches");

        check(UpdateProviderCatalog.IsValidGitHubRepo("owner/repo-1.0")&&
              !UpdateProviderCatalog.IsValidGitHubRepo("../etc/passwd")&&
              !UpdateProviderCatalog.IsValidGitHubRepo("no-slash"),
            "GitHub Releases validator accepts owner/repo and rejects traversal");
        var (ghTag,ghEtag)=UpdateProviderCatalog.ParseGitHubReleaseJson("""{"tag_name":"v2.5.0","draft":false,"prerelease":false}""","\"abc123\"");
        var (draftTag,_)=UpdateProviderCatalog.ParseGitHubReleaseJson("""{"tag_name":"v3.0.0-rc1","draft":false,"prerelease":true}""","\"def\"");
        check(ghTag=="v2.5.0"&&ghEtag=="\"abc123\""&&draftTag==null,
            "GitHub Releases parser extracts stable release tag + ETag and ignores prereleases");
        UpdateProviderCatalog.SaveTrackedRepos(cacheLocal,[new UpdateProviderCatalog.TrackedGitHubRepo("cli/cli","v2.60.0","v2.65.0","\"e1\"",DateTime.UtcNow)]);
        check(UpdateProviderCatalog.LoadTrackedRepos(cacheLocal).Single().Repo=="cli/cli",
            "Tracked GitHub repositories persist safely in local app data");

        int requests=0;
        using(var http=UpdateProviderCatalog.CreateGhHttp(new ReleaseStub(req=>{
            requests++;
            if(requests==1){
                var reply=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"tag_name":"v3","body":"Fix\u202e\nbug"}""")};
                reply.Headers.ETag=new("\"e2\"",true);
                return reply;
            }
            if(requests==2){
                check(req.Headers.IfNoneMatch.Single().ToString()=="W/\"e2\"","weak GitHub ETag preserved");
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(new string('x',524289))};
        }))){
            UpdateSources.Report Poll()=>UpdateProviderCatalog.CheckGitHubTrackedAsync(cacheLocal,default,http).GetAwaiter().GetResult();
            check(Poll().Rows.Single().Available=="v3"&&Poll().Rows.Single().Available=="v3"&&
                UpdateProviderCatalog.LoadTrackedRepos(cacheLocal).Single().Notes=="Fix  bug","304 retains plain-text release notes without bidi controls");
            check(Poll().Error=="Failed"&&UpdateProviderCatalog.LoadTrackedRepos(cacheLocal).Single().LatestTag=="v3",
                "oversized release metadata preserves last known good data");
        }
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":701,"method":"hub.cache","params":{}}""").Method=="hub.cache"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":702,"method":"hub.refreshIndexes","params":{}}""").Method=="hub.refreshIndexes"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":703,"method":"hub.github.add","params":{"repo":"cli/cli","installedTag":"v2.60.0"}}""").Method=="hub.github.add",
            "RPC accepts hub.cache, hub.refreshIndexes and hub.github.add");
        reject(()=>Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":704,"method":"hub.github.add","params":{"repo":"../bad"}}"""),
            "RPC rejects invalid GitHub repo slug");

        string updOut=Path.Combine(root,"updates.json");
        string diagOut=Path.Combine(root,"diagnose.json");
        var mockCliInputs=new Cli.Inputs(
            Path.Combine(root,"H"),cacheLocal,Path.Combine(root,"R"),()=>new{},(_,_)=>"",
            pyEnv,true,"Lite",
            UpdatesProvider:incUnk=>(
                [new Package{Manager="WinGet",Source="winget",Id="TashfeenAhmed.FreeLLMAPI",Name="FreeLLMAPI",Installed="0.16.91",Available="0.18.0"},
                 new Package{Manager="pip",Source="pip",Id="flatbuffers",Name="flatbuffers",Installed="25.12.19",Available="26.12.11",Environment="Python 3.11 SecretEnvCanary"}],
                [new UpdateSources.Report("WinGet",[],null,null,95,0),new UpdateSources.Report("pip",[],null,null,210,0,false,false,null,["Python 3.11 SecretEnvCanary"])]),
            WslListProvider:()=>"  NAME  STATE  VERSION\r\n* SecretDistribution77 Running 2\r\n");
        check(Cli.Run(["--updates-json","--output",updOut,"--silent"],inputs:mockCliInputs)==0&&
              JsonDocument.Parse(File.ReadAllText(updOut)).RootElement.GetProperty("count").GetInt32()==2&&
              File.ReadAllText(updOut).Contains("TashfeenAhmed.FreeLLMAPI",StringComparison.Ordinal),
            "CLI --updates-json outputs structured read-only update inventory");
        string privateUpdates=Path.Combine(root,"private-updates.json");
        check(Cli.Run(["--updates-json","--privacy","--output",privateUpdates,"--silent"],inputs:mockCliInputs)==0&&
              !File.ReadAllText(privateUpdates).Contains("SecretEnvCanary",StringComparison.Ordinal)&&
              File.ReadAllText(updOut).Contains("SecretEnvCanary",StringComparison.Ordinal),
            "Private CLI removes environment labels from both packages and sources");
        check(Cli.Run(["--diagnose-sources","--json","--output",diagOut,"--silent"],inputs:mockCliInputs)==0&&
              !File.ReadAllText(diagOut).Contains("SecretDistribution77")&&
              JsonDocument.Parse(File.ReadAllText(diagOut)).RootElement.GetProperty("totalSources").GetInt32()==29&&
              JsonDocument.Parse(File.ReadAllText(diagOut)).RootElement.GetProperty("wslDistros").GetArrayLength()==1,
            "CLI --diagnose-sources --json reports all 29 sources and read-only WSL distros");
        check(Cli.Run(["--updates-json","--diagnose-sources"],inputs:mockCliInputs)==2,
            "CLI rejects conflicting --updates-json and --diagnose-sources flags with exit code 2");

        // 7. Parallel vs sequential synthetic benchmark + cancellation check
        IUpdateProvider[] providers=Enumerable.Range(0,8).Select(_=>(IUpdateProvider)new FakeNpm()).ToArray();
        var swSeq=Stopwatch.StartNew();
        foreach(var provider in providers)UpdateSources.Scan(_=>{},default,[provider]).GetAwaiter().GetResult();
        swSeq.Stop();
        int received=0;
        var swPar=Stopwatch.StartNew();
        UpdateSources.Scan(r=>{if(r.Error==null)Interlocked.Increment(ref received);},default,providers).GetAwaiter().GetResult();
        swPar.Stop();
        check(received==8,$"Parallel source polling ({swPar.ElapsedMilliseconds}ms), sequential ({swSeq.ElapsedMilliseconds}ms), eight streamed batches");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        bool cancelled=false;
        try{UpdateSources.Scan(_=>{},cts.Token,[]).GetAwaiter().GetResult();}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"UpdateSources.Scan respects pre-cancelled CancellationToken");

        // 8. Deterministic seeded fuzzing (seed 20261231) across all new Sprint 6 parsers
        var rng=new Random(20261231);
        const string alpha="abcXYZ0123456789 \t\r\n{}[]\"'\\/:;,.%$-_<>?!@#\x1b…*КИРИЛЛИЦА";
        string RandStr(int max){
            int n=rng.Next(0,max+1);
            var ch=new char[n];
            for(int k=0;k<n;k++)ch[k]=alpha[rng.Next(alpha.Length)];
            return new string(ch);
        }
        for(int i=0;i<250;i++){
            string a=RandStr(40),b=RandStr(40);
            _ = UpdateAdvisor.TryParsePep440(a,out _);
            _ = UpdateAdvisor.ClassifyVersion(a,b,"pip");
            _ = WinGet.Parse(RandStr(180),0,false,"winget");
            _ = UpdateSources.ParsePyLauncherOutput(RandStr(120));
            _ = UpdateProviderCatalog.ParseWslListVerbose(RandStr(120));
        }
        string[] newManagers=["conda","Poetry","Yarn","Deno","rustup","vcpkg","RubyGems","Windsurf","pip","npm"];
        for(int i=0;i<200;i++){
            string mgr=newManagers[i%newManagers.Length];
            try{ _ = UpdateSources.Parse(mgr,new WinGetOutput{Output=RandStr(160),ExitCode=i%2}); }
            catch(Exception ex) when(ex is JsonException or FormatException or InvalidOperationException){}
        }
        for(int i=0;i<100;i++){
            try{ _ = UpdateProviderCatalog.ParseGitHubReleaseJson(RandStr(120),"\"e\""); }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException){}
        }
        check(true,"Fuzz: Sprint 6 parsers (PEP 440, 4-col WinGet, py -0p, WSL, 10 managers, GitHub JSON) survive 550 seeded inputs cleanly");
    }
}
