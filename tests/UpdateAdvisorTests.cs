using System;
using System.IO;
using System.Linq;
using CleanupStudio;

internal static class UpdateAdvisorTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var batch=new Shell.SourceBatch("npm","TimedOut",null,[new {name="PrivatePackage",detail="PrivateError"}]);
        var filtered=PrivacyPolicy.FilterJson(System.Text.Json.JsonSerializer.Serialize(batch));
        check(filtered.Contains("npm")&&filtered.Contains("TimedOut")&&!filtered.Contains("Private"),
            "Private center keeps manager and retry state but hides package and detail");

        // 1. Semver / version classification
        check(UpdateAdvisor.ClassifyVersion("1.2.3","1.2.4")=="patch"&&
              UpdateAdvisor.ClassifyVersion("v1.2.3","v1.3.0")=="minor"&&
              UpdateAdvisor.ClassifyVersion("1.9.9","2.0.0")=="major"&&
              UpdateAdvisor.ClassifyVersion("1.2.0-rc1","1.2.0")=="unknown"&&
              UpdateAdvisor.ClassifyVersion("Unknown","2.0.0")=="unknown"&&
              UpdateAdvisor.ClassifyVersion("< 3.0.0","3.1.0")=="unknown"&&
              UpdateAdvisor.ClassifyVersion("24.10.0","","pipx")=="manual",
            "UpdateAdvisor classifies patch, minor, major, unknown and manual versions");

        foreach(string value in new[]{"1.2.3","1.2.2","1.3.0-beta","1.3.0.4.5","9abc01","1.3.x","0.9"})
            check(UpdateAdvisor.ClassifyVersion("1.2.3",value)=="unknown","Exclude ambiguous or non-forward update "+value);
        check(UpdateAdvisor.ClassifyVersion("1.2.3.8","1.2.3.10")=="patch","Compare fourth Windows version part numerically");

        // 2. Cross-source deduplication & owner priority
        var pkgs=new[]{
            new Package{Manager="WinGet",Source="winget",Id="BurntSushi.ripgrep.MSVC",Name="ripgrep",Installed="14.0.0",Available="14.1.0"},
            new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Name="ripgrep",Installed="14.0.0",Available="14.1.0"},
            new Package{Manager="Scoop",Source="Scoop",Id="git",Name="git",Installed="2.47.0",Available="2.48.0"},
            new Package{Manager="WinGet",Source="winget",Id="Git.Git",Name="Git",Installed="2.47.0",Available="2.48.0"},
            new Package{Manager="Chocolatey",Source="Chocolatey",Id="git.install",Name="git.install",Installed="2.47.0",Available="2.48.0"},
            new Package{Manager="VS Code",Source="VS Code",Id="ms-python.python",Name="ms-python.python",Installed="2026.1.0",Available=""},
            new Package{Manager="Cursor",Source="Cursor",Id="ms-python.python",Name="ms-python.python",Installed="2026.1.0",Available=""}
        };
        var dups=UpdateAdvisor.AnnotateDuplicates(pkgs);
        check(dups.TryGetValue(pkgs[0].Key,out var rgOwner)&&rgOwner=="Cargo"&&!dups.ContainsKey(pkgs[1].Key),
            "Deduplication prefers Cargo over WinGet for ripgrep");
        check(!dups.ContainsKey(pkgs[2].Key)&&dups[pkgs[3].Key]=="Scoop"&&dups[pkgs[4].Key]=="Scoop",
            "Deduplication prefers Scoop over WinGet and Chocolatey for git");
        check(!dups.ContainsKey(pkgs[5].Key)&&!dups.ContainsKey(pkgs[6].Key),
            "Editor extensions in VS Code and Cursor are never merged as duplicates");

        Package Offer(string manager,string id,string installed="2.47.0",string available="2.48.0")=>
            new(){Manager=manager,Source=manager,Id=id,Installed=installed,Available=available};
        bool Separate(params Package[] offers)=>UpdateAdvisor.AnnotateDuplicates(offers).Count==0;
        check(Separate(pkgs[2],Offer("WinGet","Git.Git","2.44.0")),"independent versions stay separate");
        check(Separate(pkgs[2],Offer("WinGet","Git.Git.Preview")),"preview is not a stable duplicate");
        check(Separate(pkgs[2],pkgs[3],Offer("WinGet","Other.Git")),"ambiguous publisher does not suppress updates");
        check(Separate(Offer("npm","@a/theme"),Offer("pnpm","@b/theme")),"preserve distinct scopes");
        check(Separate(Offer("pip","black"),Offer("uv","black")),"isolated Python tools are independent");
        check(Separate(pkgs[3],Offer("Cargo","git",available:"")),"on-demand action cannot hide a real update");
        check(Separate(Offer("Scoop","foo-bar"),Offer("Chocolatey","foobar")),"preserve punctuation in package IDs");
        check(Separate(Offer("Scoop","git","Unknown"),Offer("WinGet","Git.Git","Unknown")),"unknown versions cannot prove identity");

        // 3. Running-app preflight & admin hint
        var runningHits=UpdateAdvisor.FindRunningApps(
            [pkgs[0],new Package{Manager="WinGet",Source="winget",Id="Discord.Discord",Name="Discord",Installed="1.0",Available="1.1"}],
            ()=>["Discord","explorer"]);
        check(runningHits.Single()=="WinGet|winget|Discord.Discord",
            "Running-app preflight detects active desktop app without false positives");
        check(UpdateAdvisor.MayNeedAdmin(pkgs[4])&&
              UpdateAdvisor.MayNeedAdmin(new Package{Manager="WinGet",Source="winget",Id="A.B",Scope="System"})&&
              !UpdateAdvisor.MayNeedAdmin(pkgs[2]),
            "MayNeedAdmin flags Chocolatey and system-scoped WinGet only");

        // 4. Error diagnosis & path masking
        var adminErr=UpdateAdvisor.ClassifyError(pkgs[4],PackageUpdateState.Failed,5,@"Access is denied on C:\Users\AliceSecret\AppData\Local\Temp\x.exe");
        check(adminErr.ReasonCode=="adminRequired"&&adminErr.NeedsAdmin&&!adminErr.Retryable&&!adminErr.SafeDetail.Contains("AliceSecret"),
            "ClassifyError detects adminRequired and masks personal paths");
        var busyErr=UpdateAdvisor.ClassifyError(pkgs[0],PackageUpdateState.Failed,unchecked((int)0x8A150041),"Application is currently running");
        check(busyErr.ReasonCode=="appRunning"&&busyErr.Retryable,"ClassifyError detects running application");
        var netErr=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,"npm ERR! code EAI_AGAIN registry.npmjs.org");
        check(netErr.ReasonCode=="network"&&netErr.Retryable,"ClassifyError detects network/DNS failure");
        var hashErr=UpdateAdvisor.ClassifyError(pkgs[0],PackageUpdateState.Failed,unchecked((int)0x8A150010),"Installer hash does not match");
        check(hashErr.ReasonCode=="hashMismatch","ClassifyError detects hash mismatch");
        var rateErr=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,"HTTP 429 Too Many Requests");
        check(rateErr.ReasonCode=="rateLimited","ClassifyError detects rate limiting");
        var depErr=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,"npm ERR! code ERESOLVE unable to resolve dependency tree");
        check(depErr.ReasonCode=="dependencyConflict"&&!depErr.Retryable,"ClassifyError detects dependency conflict");
        var unchangedErr=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,0,"versionUnchanged");
        check(unchangedErr.ReasonCode=="versionUnchanged","ClassifyError detects post-update unchanged version");

        // 5. Local ignore / skip-version store
        string storeRoot=Directory.CreateDirectory(Path.Combine(sandbox,"update-ignores")).FullName;
        var store=new UpdateIgnoreStore(storeRoot);
        check(store.Load().Length==0,"Empty ignore store returns zero rules");
        var cargoPkg=pkgs[1];
        store.Set(cargoPkg,"14.1.0");
        var rules=store.Load();
        check(rules.Length==1&&UpdateIgnoreStore.Matches(rules[0],cargoPkg)&&
              !UpdateIgnoreStore.Matches(rules[0],new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Installed="14.0.0",Available="14.2.0"}),
            "Skip-version rule matches only the skipped version and resurfaces newer releases");
        store.Set(cargoPkg,null);
        rules=store.Load();
        check(rules.Length==1&&UpdateIgnoreStore.Matches(rules[0],new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Installed="14.0.0",Available="99.0.0"}),
            "Pin-all rule matches any future version");
        store.Remove(cargoPkg.Key);
        check(store.Load().Length==0,"Removing ignore rule clears persistence cleanly");
        File.WriteAllText(Path.Combine(AppSettings.AppDataDirectory(storeRoot),"update-ignores.json"),"{corrupt");
        check(store.Load().Length==0,"Corrupt update-ignores.json falls back cleanly to empty list");

        reject(()=>store.Set(cargoPkg),"A failed read cannot silently overwrite local pins");
        check(File.ReadAllText(Path.Combine(AppSettings.AppDataDirectory(storeRoot),"update-ignores.json"))=="{corrupt",
            "A malformed pin store is preserved");

        // 6. Portable multi-source bundle export & import validation
        var privatePkg=new Package{Manager="npm",Id="example",Name=@"C:\Users\PrivateCanary",Installed="PrivateCanary"};
        string compact=UpdateAdvisor.ExportBundleJson([privatePkg,privatePkg]);
        check(!compact.Contains("PrivateCanary")&&UpdateAdvisor.ParseBundleJson(compact).Length==1,
            "Bundle omits free-form names and versions and deduplicates entries");
        reject(()=>UpdateAdvisor.ExportBundleJson(Enumerable.Range(0,501).Select(i=>new Package{Manager="npm",Id="example"+i})),
            "Bundle refuses oversized selection instead of truncating");
        string bundle=UpdateAdvisor.ExportBundleJson(pkgs);
        var imported=UpdateAdvisor.ParseBundleJson(bundle);
        check(imported.Length==pkgs.Length&&
              imported.Any(e=>e.Manager=="Cargo"&&e.Command=="cargo install ripgrep")&&
              imported.Any(e=>e.Manager=="Cursor"&&e.Command=="cursor --install-extension ms-python.python"),
            "Bundle export/import round-trips multi-source packages with safe install commands");
        reject(()=>UpdateAdvisor.ParseBundleJson("""{"schemaVersion":1,"packages":[{"manager":"npm","id":"--evil"}]}"""),
            "Bundle import rejects option-like package id");
        reject(()=>UpdateAdvisor.ParseBundleJson("""{"schemaVersion":1,"packages":[{"manager":"Unknown","id":"foo"}]}"""),
            "Bundle import rejects unknown package manager");
        reject(()=>UpdateAdvisor.ParseBundleJson("""{"schemaVersion":2,"packages":[]}"""),
            "Bundle import rejects unsupported schema version");

        // 7. HubPlan & RPC validation for skip, local pin/unpin, bundle export/import
        check(Shell.HubPlan.ValidRows(Shell.HubAction.Skip,[pkgs[1]])&&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Skip,[pkgs[5]])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Pin,[pkgs[1]])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Unpin,[new UpdateIgnoreRule{Key=pkgs[1].Key}])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Export,["bundle"])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Import,["bundle"]),
            "HubPlan validates skip, local pin/unpin and bundle export/import");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":97,"method":"hub.prepare","params":{"action":"skip","ids":["11111111-1111-1111-1111-111111111111"]}}""").Method=="hub.prepare"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":98,"method":"hub.prepare","params":{"action":"import","ids":["11111111-1111-1111-1111-111111111111"]}}""").Method=="hub.prepare"&&
              Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":99,"method":"hub.prepare","params":{"action":"preview","ids":["11111111-1111-1111-1111-111111111111"]}}""").Method=="hub.prepare",
            "RPC accepts hub.prepare skip, import and preview actions");

        var appFixture=new InstalledAppEntry{DisplayName="DemoApp",Publisher="Acme",DisplayVersion="1.0",Scope="HKLM 64"};
        check(Shell.HubPlan.ValidRows(Shell.HubAction.Preview,[appFixture])&&
              Shell.HubPlan.ValidRows(Shell.HubAction.Export,[appFixture]),
            "HubPlan validates read-only leftover preview and installed apps export");
        var showParsed=WinGet.ParseShowOutput("Acme.App","Publisher: Acme\nVersion: 2.1.0\nRelease Notes Url: https://example.org/notes\nRelease Notes:\n  - Fixed crash\n  - Faster startup\nLicense: MIT\n",0);
        check(showParsed.Success&&showParsed.ReleaseNotesUrl=="https://example.org/notes"&&
              showParsed.ReleaseNotes.Contains("Fixed crash")&&showParsed.ReleaseNotes.Contains("Faster startup")&&showParsed.License=="MIT",
            "WinGet.ParseShowOutput extracts multi-line Release Notes and ReleaseNotesUrl cleanly");

        // 8. Regression checks: Cargo v-prefix dedup, path-before-classification masking, Scoop status prose, localized WinGet rows/pins, queue resilience
        var cargoV=new Package{Manager="Cargo",Source="Cargo",Id="ripgrep",Name="ripgrep",Installed="v14.0.0",Available="v14.1.0"};
        var wingetPlain=new Package{Manager="WinGet",Source="winget",Id="BurntSushi.ripgrep.MSVC",Name="ripgrep",Installed="14.0.0",Available="14.1.0"};
        check(UpdateAdvisor.AnnotateDuplicates([wingetPlain,cargoV]).TryGetValue(wingetPlain.Key,out var vOwner)&&vOwner=="Cargo",
            "Deduplication strips leading v-prefix on Cargo versions");
        var falseAdmin=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,@"Build failed in C:\Users\Administrator\source\proj\file.rs");
        var falseRate=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,"Install error code 0x80070429");
        check(falseAdmin.ReasonCode!="adminRequired"&&!falseAdmin.SafeDetail.Contains("Administrator")&&falseRate.ReasonCode!="rateLimited",
            "ClassifyError masks paths before matching adminRequired and avoids non-HTTP 429 false positives");
        foreach(string user in new[]{"Admin","Administrator","Denied","Error"}){
            var diagnosis=UpdateAdvisor.ClassifyError(pkgs[1],PackageUpdateState.Failed,1,$@"Failed at C:\Users\{user}\cache\pkg.bin");
            check(diagnosis.ReasonCode!="adminRequired"&&!diagnosis.SafeDetail.Contains(user,StringComparison.Ordinal),"Mask before classification "+user);
        }
        var color=UpdateSources.Parse("VS Code",new WinGetOutput{Output="\ufeff\u001b[33mpublisher.test@1.2.3-beta\u001b[0m",Error="warning"});
        check(color.Error==null&&color.Rows.Single().Installed=="1.2.3-beta","Strip BOM and terminal colors before parsing editor inventory");
        var pip=UpdateSources.Parse("pip",new WinGetOutput{Output="\u001b[32m[]\u001b[0m",Error="warning"});
        check(pip.Error==null&&pip.Rows.Length==0,"ANSI wrappers do not break JSON or merge stderr");
        var scoopOk=UpdateSources.Parse("Scoop",new WinGetOutput{ExitCode=0,Output="Scoop is up to date.\r\nEverything is ok!\r\n"});
        check(scoopOk.Error==null&&scoopOk.Rows.Length==0,
            "Scoop status prose lines do not trigger parse errors");
        check(WinGet.ParsePinList("Es wurden keine Pins gefunden.",1).Pins.Count==0&&
              WinGet.ParsePinList("Aucun \u00e9pinglage trouv\u00e9.",1).Pins.Count==0&&
              WinGet.ParsePinList("\u30d4\u30f3\u304c\u898b\u3064\u304b\u308a\u307e\u305b\u3093\u3067\u3057\u305f\u3002",1).Pins.Count==0&&
              WinGet.ParsePinList("\u672a\u627e\u5230\u56fa\u5b9a\u3002",1).Pins.Count==0,
            "WinGet.ParsePinList recognizes empty pin lists across locales");
        string ruScopeTable=
            "Имя    ИД              Версия  Доступно  Источник  Область\r\n"+
            "-----------------------------------------------------------------\r\n"+
            "Git    Git.Git         2.47.0  2.48.0    winget    пользователь\r\n";
        var parsedRu=WinGet.Parse(ruScopeTable,0,false);
        check(parsedRu.Packages.Count==1&&parsedRu.Packages[0].Id=="Git.Git"&&parsedRu.Packages[0].Source=="winget"&&parsedRu.Packages[0].Scope=="User",
            "WinGet.Parse preserves 6-column localized trailing scope");
        var qRes=WinGet.RunQueue(
            [new Package{Manager="WinGet",Source="winget",Id="Demo.A",Name="a"},new Package{Manager="WinGet",Source="winget",Id="Demo.B",Name="b"}],
            default,null,
            (args,_)=>args.Contains("Demo.A")?new WinGetOutput{ExitCode=3010}:new WinGetOutput{ExitCode=0});
        check(qRes.Count==1&&qRes[0].State==PackageUpdateState.RebootRequired&&qRes[0].StopQueue,
            "WinGet.RunQueue handles 3010 reboot-required exit code and halts queue");
        var qStale=WinGet.RunQueue(
            [new Package{Manager="WinGet",Source="winget",Id="Demo.Stale",Name="stale"},new Package{Manager="WinGet",Source="winget",Id="Demo.Ok",Name="ok"}],
            default,null,
            (args,_)=>args.Contains("Demo.Stale")?throw new InvalidOperationException("staleItem"):new WinGetOutput{ExitCode=0});
        check(qStale.Count==2&&qStale[0].State==PackageUpdateState.Failed&&!qStale[0].StopQueue&&qStale[1].State==PackageUpdateState.Updated,
            "WinGet.RunQueue continues remaining packages after a single staleItem error");
    }
}
