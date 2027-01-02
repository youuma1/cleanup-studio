using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Security.Principal;
using System.Xml.Linq;
using System.Runtime.InteropServices;
using System.Drawing;
namespace CleanupStudio;
internal static class Instance {
    internal static EventWaitHandle Open(string key,out bool first)=>new(false,EventResetMode.AutoReset,
        @"Local\CleanupStudio.Next."+FileGuard.CurrentUser().Value+"."+key,out first);
}
internal static class Cli {
    static readonly JsonSerializerOptions ProfileJsonOpts=new(){PropertyNameCaseInsensitive=true};
    static string PrivateVersion(string value)=>value is {Length:>0 and <=64}&&
        System.Text.RegularExpressions.Regex.IsMatch(value,@"\A[vV]?[0-9]+(?:[.!][0-9]+)*(?:[-.]?(?:alpha|beta|rc|dev|post)[0-9]*)?\z")?value:null;
    internal static bool Profile(string s)=>s is "Basic" or "GamerMedia" or "Developer" or "All";
    internal static string DetectDistribution(){
        try{
            string exe=Environment.ProcessPath;
            if(string.IsNullOrEmpty(exe)||!File.Exists(exe))return "Unpacked";
            using var file=FileGuard.OpenRegularRead(exe,true);
            string variant=UpdatePackage.Variant(file.Stream);
            if(variant.StartsWith("Lite-",StringComparison.Ordinal))return "Lite";
            if(variant.StartsWith("Standalone-",StringComparison.Ordinal))return "Standalone";
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or NotSupportedException){
            System.Diagnostics.Debug.WriteLine(ex.GetType().Name);
        }
        return "Unpacked";
    }
    internal static bool ReadOutput(string[] args,ref int i,ref string path){
        if(path!=null||++i>=args.Length||string.IsNullOrWhiteSpace(args[i])||
           args[i].StartsWith("--",StringComparison.Ordinal))return false;
        path=args[i];
        return true;
    }
    static void WriteOutput(string content,string outputPath,string expectedExt,bool silent){
        if(!string.IsNullOrEmpty(outputPath)){
            FileGuard.WriteNewText(Path.GetFullPath(outputPath),expectedExt,content);
            return;
        }
        if(!silent)Console.WriteLine(content);
    }
    internal sealed record Inputs(string Home,string Local,string Roaming,Func<object> Diagnostics,Func<bool,bool,string> Report,
        UpdateSources.ProbeEnv ProbeEnv=null,bool? WinGetAvailable=null,string Distribution=null,
        Func<InstalledAppEntry[]> AppsProvider=null,Func<StartupItem[]> StartupProvider=null,
        Func<bool,(Package[] Packages,UpdateSources.Report[] Sources)> UpdatesProvider=null,
        Func<string> WslListProvider=null);
    static int SelfCheck(string[] args,string local){
        if(args.Any(a=>a is not ("--self-check" or "--json" or "--privacy" or "--silent"))||
            args.Distinct(StringComparer.Ordinal).Count()!=args.Length)return 2;
        var root=AppSettings.IsPortable?local:Path.Combine(local,"CleanupStudio.Next");
        var settings=AppSettings.SettingsJsonFile(root);
        var rows=SelfDiagnostics.Inspect(AppSettings.AppDataDirectory(local),DateTime.UtcNow,default,
            File.Exists(settings)?settings:null,root);
        // Both formats are aggregate-only, including when Privacy Mode is off.
        if(!args.Contains("--silent")){
            if(args.Contains("--json"))Console.WriteLine(JsonSerializer.Serialize(rows));
            else foreach(var row in rows)Console.WriteLine(FormattableString.Invariant($"{row.Key}\t{row.State}\t{row.Count}\t{row.Bytes}"));
        }
        return rows.Any(r=>r.State is "corrupt" or "hash-mismatch"||r.State=="missing"&&r.Count>0)?3:rows.Any(r=>r.State=="unavailable")?4:0;
    }

    static int AuditExport(string[] args,string local){
        string format=null,output=null;
        if(args.Count(x=>x=="--audit-export")!=1)return 2;
        for(int i=0;i<args.Length;i++){
            switch(args[i]){
                case "--audit-export":case "--privacy":case "--silent":break;
                case "--format":
                    if(format!=null||++i>=args.Length||args[i] is not ("csv" or "json" or "html"))return 2;
                    format=args[i];break;
                case "--output":if(!ReadOutput(args,ref i,ref output))return 2;break;
                default:return 2;
            }
        }
        if(format==null)return 2;
        try{
            var entries=new AuditLogStore(local).Load(true);
            WriteOutput(AuditLogStore.TimelineExport(entries,"","",0,format,DateTime.UtcNow),output,"."+format,args.Contains("--silent"));
            return 0;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException){
            return 3;
        }
    }

    internal static int Run(string[] args,string snapshotRoot=null,QuarantineStore quarantineOverride=null,Inputs inputs=null){
        if(args is ["--version"]){Console.WriteLine(Program.BuildVersion);return 0;}
        if(args.FirstOrDefault()=="--sig-check"){
            if(args.Length is <2 or >3||args.Length==3&&args[2]!="--json"||!FileGuard.IsAbsoluteDrivePath(args[1]))return 2;
            var signature=ShellTargetSignatures.Inspect(args[1],default);
            Console.WriteLine(args.Length==3
                ?JsonSerializer.Serialize(new JObj{["status"]=signature.Status,["publisher"]=signature.Publisher})
                :signature.Status+(signature.Publisher==null?"":" · "+signature.Publisher));
            return signature.Status=="Signed"?0:3;
        }
        if(args.Contains("--audit-export"))return AuditExport(args,inputs?.Local??Workflow.Local);
        if(args.Contains("--self-check"))return SelfCheck(args,inputs?.Local??Workflow.Local);
        if(args is ["--help"]){
            Console.WriteLine("cleanup-studio [--version | --help | --snapshot [scan|diff|ai-report ...] | --scan-json [--profile Basic|GamerMedia|Developer|All] [--privacy] [--output <file.json>] [--silent] | --apps-json [--privacy] [--output <file.json>] [--silent] | --apps-export --format json|csv|html [--privacy] [--output <file>] [--silent] | --updates-json [--include-unknown] [--privacy] [--output <file.json>] [--silent] | --diagnose-sources [--json] [--output <file>] [--silent] | --path-audit-json [--privacy] [--output <file.json>] [--silent] | --venv-scan-json <dir> [--privacy] [--output <file.json>] [--silent] | --settings-validate <file.json> [--json] [--silent] | --support-bundle <file.zip> [--silent] | --audit-export --format csv|json|html [--privacy] [--output <file>] [--silent] | --self-check [--json] [--privacy] [--silent] | --support-diff <a.zip> <b.zip> [--json] [--silent] | --validate-profile <file.json> [--json] [--silent] | --startup-json [--privacy] [--output <file.json>] [--silent] | --dev-json [--privacy] [--output <file.json>] [--silent] | --rules-json [--privacy] [--output <file.json>] [--silent] | --quarantine-retry [--silent] | --quarantine-check [--privacy] [--output <file.json>] [--silent] | --report --format json|html [--privacy] [--output <file>] [--silent] | --dry-run [--profile Basic|GamerMedia|Developer|All] [--json] [--silent] | --clean-caches [--profile Basic|GamerMedia|Developer|All] [--silent] | --diagnostics-json | --support-diagnostics [--json] [--output <file>] [--silent]]");
            return 0;
        }
        bool dry=args.Contains("--dry-run"),silent=args.Contains("--silent");
        bool scanJson=args.Contains("--scan-json"),reportMode=args.Contains("--report"),vaultCheck=args.Contains("--quarantine-check");
        bool supportDiag=args.Contains("--support-diagnostics"),supportBundle=args.Contains("--support-bundle"),appsJson=args.Contains("--apps-json"),startupJson=args.Contains("--startup-json");
        bool devJson=args.Contains("--dev-json"),rulesJson=args.Contains("--rules-json");
        bool appsExport=args.Contains("--apps-export"),validateProfile=args.Contains("--validate-profile");
        bool updatesJson=args.Contains("--updates-json"),diagnoseSources=args.Contains("--diagnose-sources"),pathAuditJson=args.Contains("--path-audit-json"),venvScanJson=args.Contains("--venv-scan-json"),settingsValidate=args.Contains("--settings-validate"),supportDiff=args.Contains("--support-diff");
        string profile="Basic";
        string format=null,outputPath=null;
        bool forcePrivacy=false;
        try{
            if(args is ["--quarantine-retry"] or ["--quarantine-retry","--silent"]){
                bool pending=true;
                var store=quarantineOverride??QuarantineStore.Default();
                DuplicateQuarantineService.Locked(()=>store.ListEntries(out pending,recover:true));
                if(!silent)Console.WriteLine(JsonSerializer.Serialize(new JObj{["pendingRecovery"]=pending}));
                return pending?4:0;
            }
            if(args is ["--snapshot"]){
                var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                DiagnosticsService.SaveSpaceSnapshot(snapshotRoot??Workflow.Local,drive.Name,drive.AvailableFreeSpace,drive.TotalSize,DateTime.Now);
                return 0;
            }
            var local=inputs?.Local??Workflow.Local;
            var root=AppSettings.IsPortable?local:Path.Combine(local,"CleanupStudio.Next");
            var settings=AppSettings.Load(File.Exists(AppSettings.SettingsJsonFile(root))?root:local);
            bool privacy=settings.Privacy;
            if(args.Length>=2&&args[0]=="--snapshot"){
                return SnapshotCli.Run(args,snapshotRoot,privacy,aiFolders:settings.AiFolders);
            }
            void Print(object value,string outFile=null,bool redact=false){
                string json=JsonSerializer.Serialize(value);
                if(redact)json=PrivacyPolicy.FilterJson(json);
                WriteOutput(json,outFile,".json",silent);
            }
            if(args is ["--diagnostics-json"]){Print(inputs==null?new Telemetry().Sample():inputs.Diagnostics(),redact:privacy);return 0;}
            int modes=(scanJson?1:0)+(appsJson?1:0)+(appsExport?1:0)+(updatesJson?1:0)+(diagnoseSources?1:0)+(supportBundle?1:0)+(validateProfile?1:0)+(startupJson?1:0)+(devJson?1:0)+(rulesJson?1:0)+(reportMode?1:0)+(vaultCheck?1:0)+(supportDiag?1:0)+(dry||args.Contains("--clean-caches")?1:0);
            if(modes>1)return 2;
            if(supportBundle){
                string bundlePath=null;
                for(int i=0;i<args.Length;i++){
                    if(args[i]=="--silent")continue;
                    if(args[i]=="--support-bundle"){if(!ReadOutput(args,ref i,ref bundlePath))return 2;continue;}
                    return 2;
                }
                if(string.IsNullOrWhiteSpace(bundlePath))return 2;
                var diag=SupportDiagnostics.Collect(
                    Program.BuildVersion,inputs?.Distribution??DetectDistribution(),AppSettings.IsPortable,
                    env:inputs?.ProbeEnv,winGetAvailable:inputs?.WinGetAvailable);
                var health=SystemHealth.Inspect(default,includeDiskMeasure:false,reader:inputs==null?null:(_,_)=>null);
                var recentAudit=new AuditLogStore(local).Load(privacy:false);
                int rulesCount=new HistoryFile<Shell.Filter>(AppSettings.AppDataDirectory(local),"cleanup-filters.json").Load().Count;
                SupportBundle.WriteZip(Path.GetFullPath(bundlePath),new SupportBundle.Inputs(
                    Program.BuildVersion,inputs?.Distribution??DetectDistribution(),AppSettings.IsPortable,
                    settings,diag,health,recentAudit,rulesCount,0,inputs?.ProbeEnv));
                if(!silent)Console.WriteLine(JsonSerializer.Serialize(new JObj{["created"]=true,["entries"]=SupportBundle.EntryNames}));
                return 0;
            }
            if(updatesJson){
                bool includeUnk=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--updates-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--include-unknown"){includeUnk=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                Package[] pkgs;
                UpdateSources.Report[] reps;
                if(inputs?.UpdatesProvider!=null){
                    (pkgs,reps)=inputs.UpdatesProvider(includeUnk);
                }else{
                    var list=new List<UpdateSources.Report>();
                    var wgTask=WinGet.PathToExe!=null?WinGet.Check(default,includeUnk):Task.FromResult(new PackageScan());
                    var srcTask=UpdateSources.Scan(r=>{lock(list)list.Add(r);},default);
                    Task.WhenAll(wgTask,srcTask).GetAwaiter().GetResult();
                    var wg=wgTask.Result;
                    if(WinGet.PathToExe!=null)
                        list.Insert(0,new UpdateSources.Report("WinGet",wg.Packages.ToArray(),wg.Failed?"Failed":wg.Partial?"Partial":null,null,wg.ElapsedMs,wg.ExitCode,wg.TimedOut,false,wg.SafeError));
                    reps=list.ToArray();
                    pkgs=reps.SelectMany(r=>r.Rows).ToArray();
                }
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="updates",
                    ["readOnly"]=true,
                    ["privacy"]=privacy,
                    ["includeUnknown"]=includeUnk,
                    ["count"]=pkgs.Length,
                    ["sources"]=reps.Select(r=>new JObj {
                        ["name"]=r.Name,["tier"]=UpdateProviderCatalog.TierFor(r.Name),
                        ["state"]=r.Error??"ok",["count"]=r.Rows.Length,["elapsedMs"]=r.ElapsedMs,["exitCode"]=r.ExitCode,
                        ["timedOut"]=r.TimedOut,["truncated"]=r.Truncated,["environments"]=privacy?[]:r.Environments??Array.Empty<string>(),
                        ["error"]=privacy?null:r.SafeError
                    }).ToArray(),
                    ["packages"]=pkgs.Select((x,i)=>new JObj {
                        ["manager"]=x.Manager,["source"]=x.Source,["tier"]=UpdateProviderCatalog.TierFor(x.Manager),
                        ["id"]=privacy?$"pkg-{i+1}":x.Id,["name"]=privacy?$"Package #{i+1}":x.Name,
                        ["installed"]=privacy?PrivateVersion(x.Installed):x.Installed,["available"]=privacy?PrivateVersion(x.Available):x.Available,["env"]=privacy?null:x.Environment,["riskTag"]=x.RiskTag,
                        ["change"]=UpdateAdvisor.ClassifyVersion(x.Installed,x.Available,x.Manager)
                    }).ToArray()
                },outputPath,redact:privacy);
                return 0;
            }
            if(supportDiff){
                string fileA=null,fileB=null;bool asJson=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i]=="--support-diff"){if(i+2>=args.Length)return 2;fileA=args[++i];fileB=args[++i];continue;}
                    if(args[i]=="--silent")continue;
                    if(args[i]=="--json"){asJson=true;continue;}
                    return 2;
                }
                if(string.IsNullOrWhiteSpace(fileA)||string.IsNullOrWhiteSpace(fileB))return 2;
                try{
                    var diff=SupportBundleDiff.Compare(fileA,fileB);
                    if(!silent){
                        if(asJson)Print(diff,null,redact:false);
                        else Console.WriteLine($"summaryChanged={diff.SummaryChanged} changes={diff.Changes.Length}");
                    }
                    return 0;
                }catch(Exception ex) when(ex is IOException or InvalidDataException or JsonException){
                    if(!silent)Console.WriteLine("INVALID");
                    return 2;
                }
            }
            if(venvScanJson){
                string scanDir=null;
                for(int i=0;i<args.Length;i++){
                    if(args[i]=="--venv-scan-json"){if(i+1>=args.Length)return 2;scanDir=args[++i];continue;}
                    if(args[i]=="--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                if(string.IsNullOrWhiteSpace(scanDir)||!Directory.Exists(scanDir))return 2;
                var scanRes=PathAndVenvInspector.ScanPythonEnvs([scanDir],default,privacy:forcePrivacy);
                Print(scanRes,outputPath,redact:forcePrivacy);
                return 0;
            }
            if(settingsValidate){
                string cfgFile=null;bool asJson=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i]=="--settings-validate"){if(i+1>=args.Length)return 2;cfgFile=args[++i];continue;}
                    if(args[i]=="--silent")continue;
                    if(args[i]=="--json"){asJson=true;continue;}
                    return 2;
                }
                if(string.IsNullOrWhiteSpace(cfgFile)||!File.Exists(cfgFile))return 2;
                try{
                    string raw;
                    using(var opened=FileGuard.OpenRegularRead(cfgFile)){
                        if(opened.Stream.Length is <=0 or >SettingsBackup.MaxBackupBytes)throw new InvalidDataException("Too large");
                        using var sr=new StreamReader(opened.Stream);
                        raw=sr.ReadToEnd();
                    }
                    var validated=SettingsBackup.ParseAndValidate(raw);
                    if(!silent){
                        if(asJson)Print(new Dictionary<string,object>{["valid"]=true,["schemaVersion"]=validated.SchemaVersion,["privacyExport"]=validated.PrivacyExport},null,redact:false);
                        else Console.WriteLine("OK schemaVersion="+validated.SchemaVersion);
                    }
                    return 0;
                }catch(Exception ex) when(ex is IOException or InvalidDataException or JsonException){
                    if(!silent){
                        if(asJson)Print(new Dictionary<string,object>{["valid"]=false,["error"]=SupportDiagnostics.DisplayLine(ex.Message)},null,redact:false);
                        else Console.WriteLine("INVALID");
                    }
                    return 2;
                }
            }
            if(pathAuditJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--path-audit-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                var pathAudit=PathAndVenvInspector.AnalyzePath(privacy:forcePrivacy);
                Print(pathAudit,outputPath,redact:forcePrivacy);
                return 0;
            }
            if(diagnoseSources){
                bool asJson=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--diagnose-sources" or "--silent")continue;
                    if(args[i]=="--json"){asJson=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                var env=inputs?.ProbeEnv??UpdateSources.ProbeEnv.Current();
                bool hasWinGet=inputs?.WinGetAvailable??(WinGet.PathToExe!=null);
                var probes=UpdateSources.Probe(env);
                var wslDistros=inputs?.WslListProvider!=null?UpdateProviderCatalog.ParseWslListVerbose(inputs.WslListProvider()):Array.Empty<UpdateProviderCatalog.WslDistroInfo>();
                var rows=new List<object>{
                    new JObj {["name"]="WinGet",["tier"]="app",["found"]=hasWinGet,["reason"]=hasWinGet?(string)null:"NotInstalled",
                        ["maskedPath"]=inputs==null&&hasWinGet&&WinGet.PathToExe!=null?SupportDiagnostics.MaskPaths(WinGet.PathToExe,env):null,
                        ["environments"]=Array.Empty<string>()}
                };
                foreach(var pr in probes){
                    string[] envs=pr.Tool?.PythonEnvs?.Select((_,i)=>"Python #"+(i+1)).ToArray()??pr.Tool?.Nodes?.Select(n=>"Node · "+n.Manager).Distinct().ToArray()??[];
                    rows.Add(new JObj {
                        ["name"]=pr.Name,["tier"]=UpdateProviderCatalog.TierFor(pr.Name),["found"]=pr.Tool!=null,
                        ["reason"]=pr.Tool!=null?pr.Reason:(pr.Reason??"NotInstalled"),
                        ["location"]=pr.Location,
                        ["maskedPath"]=pr.Tool!=null?SupportBundle.ScrubSecrets(pr.Tool.Exe,env):null,
                        ["environments"]=envs
                    });
                }
                if(asJson){
                    Print(new JObj {
                        ["schemaVersion"]=1,
                        ["mode"]="diagnose-sources",
                        ["readOnly"]=true,
                        ["foundCount"]=1*(hasWinGet?1:0)+probes.Count(p=>p.Tool!=null),
                        ["totalSources"]=1+probes.Length,
                        ["indexStale"]=WinGet.IsIndexStale(local),
                        ["wslDistros"]=wslDistros.Select((w,i)=>new JObj{["name"]="WSL #"+(i+1),["state"]=w.State,["version"]=w.Version,["isDefault"]=w.IsDefault}).ToArray(),
                        ["sources"]=rows.ToArray()
                    },outputPath,redact:false);
                }else{
                    var sb=new System.Text.StringBuilder(1024);
                    sb.AppendLine(CultureInfo.InvariantCulture,$"Sources ({(hasWinGet?1:0)+probes.Count(p=>p.Tool!=null)}/{1+probes.Length} found):");
                    sb.AppendLine(CultureInfo.InvariantCulture,$"- WinGet [app]: {(hasWinGet?"found":"not_found")}");
                    foreach(var pr in probes){
                        string loc=pr.Tool!=null?SupportDiagnostics.MaskPaths(pr.Tool.Exe,env):"";
                        string envs=pr.Tool?.PythonEnvs is {Length:>0}?" envs="+pr.Tool.PythonEnvs.Length:"";
                        sb.AppendLine(CultureInfo.InvariantCulture,$"- {pr.Name} [{UpdateProviderCatalog.TierFor(pr.Name)}]: {(pr.Tool!=null?"found":"not_found ["+(pr.Reason??"NotInstalled")+"]")}{(loc.Length>0?" ("+loc+")":"")}{envs}");
                    }
                    WriteOutput(SupportBundle.ScrubSecrets(sb.ToString().TrimEnd(),env),outputPath,".txt",silent);
                }
                return 0;
            }
            if(appsExport){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--apps-export" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--format"){
                        if(format!=null||++i>=args.Length||args[i] is not ("json" or "csv" or "html"))return 2;
                        format=args[i];
                        continue;
                    }
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                if(format==null)return 2;
                privacy|=forcePrivacy;
                var apps=(inputs?.AppsProvider??(()=>InstalledAppsManager.LoadAll(default)))();
                var sanitized=privacy?apps.Select((a,i)=>new InstalledAppEntry{
                    DisplayName=$"App #{i+1}",Publisher="",DisplayVersion=PrivateVersion(a.DisplayVersion)??"",
                    Scope=a.Scope,InstallDate=a.InstallDate,EstimatedSizeBytes=a.EstimatedSizeBytes
                }).ToArray():apps;
                string content=InstalledAppsManager.FormatInventory(sanitized,format);
                WriteOutput(content,outputPath,"."+format,silent);
                return 0;
            }
            if(validateProfile){
                string profilePath=null;
                bool asJson=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i]=="--silent")continue;
                    if(args[i]=="--json"){asJson=true;continue;}
                    if(args[i]=="--validate-profile"){if(!ReadOutput(args,ref i,ref profilePath))return 2;continue;}
                    return 2;
                }
                if(string.IsNullOrWhiteSpace(profilePath))return 2;
                try{
                    using var file=FileGuard.OpenRegularRead(Path.GetFullPath(profilePath));
                    if(file.Stream.Length is <=0 or >2*1024*1024)throw new InvalidDataException("size");
                    var data=Shell.ReadProfile(file.Stream,ProfileJsonOpts);
                    if(!silent){
                        if(asJson)Console.WriteLine(JsonSerializer.Serialize(new JObj{["valid"]=true,["schemaVersion"]=data.SchemaVersion,["packages"]=data.Packages.Length,["pins"]=data.Pins.Length,["skips"]=data.Skips.Length,["rules"]=data.Rules.Length}));
                        else Console.WriteLine($"OK · schema v{data.SchemaVersion} · {data.Packages.Length} packages · {data.Rules.Length} rules");
                    }
                    return 0;
                }catch(Exception ex) when(ex is FormatException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                    if(!silent){
                        if(asJson)Console.WriteLine(JsonSerializer.Serialize(new JObj{["valid"]=false,["error"]=ex.GetType().Name}));
                        else Console.WriteLine("INVALID · "+ex.GetType().Name);
                    }
                    return 3;
                }
            }
            if(devJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--dev-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var devRes=inputs!=null
                    ?DeveloperStorageInspector.Inspect(new DeveloperStorageOptions{IncludeRegistryWsl=false,RunDockerDf=false,UserProfile=inputs.Home,LocalAppData=inputs.Local,AppData=inputs.Roaming},default).GetAwaiter().GetResult()
                    :DeveloperStorageInspector.InspectDefault(default).GetAwaiter().GetResult();
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="dev",
                    ["privacy"]=privacy,
                    ["totalVhdxBytes"]=devRes.TotalVhdxBytes,
                    ["totalCacheBytes"]=devRes.TotalCacheBytes,
                    ["dockerRows"]=privacy?Array.Empty<object>():devRes.DockerRows.Select(d=>new JObj{["type"]=d.Type,["total"]=d.Total,["active"]=d.Active,["size"]=d.Size,["reclaimable"]=d.Reclaimable,["reclaimableBytes"]=d.ReclaimableBytes}).ToArray(),
                    ["entries"]=devRes.Items.Select((x,i)=>new JObj{
                        ["category"]=x.Category,
                        ["platform"]=x.Platform,
                        ["name"]=privacy?$"Dev #{i+1}":x.Name,
                        ["bytes"]=x.SizeBytes,
                        ["allocatedBytes"]=x.AllocatedBytes,
                        ["files"]=x.FileCount,
                        ["readOnly"]=x.ReadOnly
                    }).ToArray()
                },outputPath,redact:privacy);
                return 0;
            }
            if(rulesJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--rules-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var store=new HistoryFile<Shell.Filter>(AppSettings.AppDataDirectory(local),"custom-rules.json");
                var loaded=store.Load();
                var nowUtc=DateTime.UtcNow;
                var previews=loaded.Select((kv,i)=>{
                    var rule=kv.Value;
                    int count=0;long total=0;bool limited=false;string status=rule.Enabled?"ok":"disabled";
                    if(rule.Enabled){
                        try{
                            var pv=Shell.PreviewFilter(rule,nowUtc,default);
                            count=pv.Count;total=pv.Bytes;limited=pv.Limited;
                        }catch{status="unavailable";}
                    }
                    return new JObj{
                        ["name"]=privacy?$"Rule #{i+1}":rule.Name,
                        ["mask"]=rule.Mask,
                        ["days"]=rule.Days,
                        ["depth"]=rule.Depth,
                        ["enabled"]=rule.Enabled,
                        ["status"]=status,
                        ["matches"]=count,
                        ["bytes"]=total,
                        ["limited"]=limited
                    };
                }).ToArray();
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="rules",
                    ["dryRun"]=true,
                    ["privacy"]=privacy,
                    ["count"]=previews.Length,
                    ["totalBytes"]=previews.Sum(x=>(long)x["bytes"]),
                    ["rules"]=previews
                },outputPath,redact:privacy);
                return 0;
            }
            if(appsJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--apps-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var apps=(inputs?.AppsProvider??(()=>InstalledAppsManager.LoadAll(default)))();
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="apps",
                    ["privacy"]=privacy,
                    ["count"]=apps.Length,
                    ["totalEstimatedBytes"]=apps.Sum(a=>Math.Max(0,a.EstimatedSizeBytes)),
                    ["entries"]=apps.Select((a,i)=>new JObj {
                        ["name"]=privacy?$"App #{i+1}":a.DisplayName,
                        ["publisher"]=privacy?"":a.Publisher,
                        ["version"]=a.DisplayVersion,
                        ["scope"]=a.Scope,
                        ["installDate"]=a.InstallDateFormatted,
                        ["estimatedBytes"]=a.EstimatedSizeBytes
                    }).ToArray()
                },outputPath,redact:privacy);
                return 0;
            }
            if(startupJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--startup-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var startup=(inputs?.StartupProvider??(()=>new StartupManager().LoadAll()))();
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="startup",
                    ["privacy"]=privacy,
                    ["count"]=startup.Length,
                    ["entries"]=startup.Select((s,i)=>new JObj {
                        ["name"]=privacy?$"Startup #{i+1}":s.Name,
                        ["source"]=s.Source.ToString(),
                        ["publisher"]=privacy?"":s.Publisher,
                        ["signature"]=s.SignatureStatus,
                        ["enabled"]=s.Enabled,
                        ["fileExists"]=s.FileExists,
                        ["canToggle"]=s.CanToggle,
                        ["isCritical"]=s.IsCritical,
                        ["isMicrosoft"]=s.IsMicrosoft
                    }).ToArray()
                },outputPath,redact:privacy);
                return 0;
            }
            if(supportDiag){
                bool asJson=false;
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--support-diagnostics" or "--silent")continue;
                    if(args[i]=="--json"){asJson=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                var diag=SupportDiagnostics.Collect(
                    Program.BuildVersion,
                    inputs?.Distribution??DetectDistribution(),
                    AppSettings.IsPortable,
                    env:inputs?.ProbeEnv,
                    winGetAvailable:inputs?.WinGetAvailable);
                string body=asJson?SupportDiagnostics.FormatJson(diag,inputs?.ProbeEnv):SupportDiagnostics.FormatText(diag,inputs?.ProbeEnv);
                WriteOutput(body,outputPath,asJson?".json":".txt",silent);
                return 0;
            }
            if(vaultCheck){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--quarantine-check" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var store=quarantineOverride??QuarantineStore.Default();
                var raw=store.ListEntries(out bool pendingRecovery);
                var groups=raw.GroupBy(QuarantineStore.GroupKey).Select(g=>g.ToArray()).ToArray();
                var statuses=groups.Length==0?Array.Empty<string>():store.InspectSelection(groups,CancellationToken.None);
                int verified=0,summary=0,occupied=0,unverified=0;
                long totalFiles=0,totalBytes=0;
                var items=new object[groups.Length];
                for(int i=0;i<groups.Length;i++){
                    var sum=QuarantineStore.Summarize(groups[i]);
                    totalFiles+=sum.Files;
                    totalBytes+=sum.TotalBytes;
                    string st=statuses[i];
                    if(st=="verified")verified++;
                    else if(st=="summary")summary++;
                    else if(st=="occupied")occupied++;
                    else unverified++;
                    var first=groups[i][0];
                    items[i]=new JObj {
                        ["id"]=privacy?$"item-{i+1}":first.Id,
                        ["name"]=privacy?"••••":first.OriginalPath,
                        ["kind"]=first.Kind,
                        ["grouped"]=!string.IsNullOrEmpty(first.GroupId),
                        ["count"]=sum.Count,
                        ["files"]=sum.Files,
                        ["bytes"]=sum.TotalBytes,
                        ["oldestUtc"]=sum.OldestUtc,
                        ["status"]=st
                    };
                }
                Print(new JObj {
                    ["schemaVersion"]=1,
                    ["mode"]="quarantine-check",
                    ["pendingRecovery"]=pendingRecovery,
                    ["privacy"]=privacy,
                    ["groups"]=groups.Length,
                    ["items"]=raw.Length,
                    ["files"]=totalFiles,
                    ["totalBytes"]=totalBytes,
                    ["counts"]=new JObj {["verified"]=verified,["summary"]=summary,["occupied"]=occupied,["unverified"]=unverified},
                    ["entries"]=items
                },outputPath,redact:privacy);
                return unverified>0||pendingRecovery?4:0;
            }
            if(reportMode){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--report" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--format"){if(++i>=args.Length)return 2;format=args[i];continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                if(format is not ("json" or "html"))return 2;
                privacy|=forcePrivacy;
                bool isJson=format=="json";
                string body=inputs!=null?inputs.Report(privacy,isJson):
                    ReportExporter.Export(privacy,isJson,StorageForecast.ComputeForSystemDrive(local,privacy),null);
                WriteOutput(body,outputPath,isJson?".json":".html",silent);
                return 0;
            }
            var userHome=inputs?.Home??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roaming=inputs?.Roaming??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            CleanupPlan[] ScanCaches(Exclusions rules)=>new CleanupCore(local,roaming,userProfile:userHome)
                .Scan(rules.Matches,default,cachesOnly:true,retainedCategories:CleanupCatalog.Rules.Select(r=>r.Name).ToHashSet(),
                    profileFilter:AppSettings.ParseCleanupProfile(profile)).ToArray();
            if(scanJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--scan-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--profile"){if(++i>=args.Length||!Profile(profile=args[i]))return 2;continue;}
                    if(args[i]=="--output"){if(!ReadOutput(args,ref i,ref outputPath))return 2;continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var rules=new Exclusions(local,userHome);
                if(rules.State!=ExclusionStorageState.Ready)return 3;
                var all=ScanCaches(rules);
                var incomplete=all.Where(p=>p.Errors>0||p.Limited||p.Busy||p.SkippedRoots.Length>0)
                    .Select(p=>new JObj{["id"]=p.Id,["name"]=p.Name,["errors"]=p.Errors,["limited"]=p.Limited,["busy"]=p.Busy,["skippedRoots"]=p.SkippedRoots.Length}).ToArray();
                var categories=all.Select(p=>new JObj{
                    ["id"]=p.Id,
                    ["name"]=p.Name,
                    ["bytes"]=p.Bytes,
                    ["files"]=p.Items.Length,
                    ["eligible"]=Workflow.Eligible(p),
                    ["status"]=p.Busy?"busy":(p.Errors>0||p.Limited||p.SkippedRoots.Length>0)?"partial":"ok"
                }).ToArray();
                Print(new JObj{
                    ["schemaVersion"]=2,
                    ["mode"]="scan",
                    ["privacy"]=privacy,
                    ["profile"]=profile,
                    ["partial"]=incomplete.Length,
                    ["partialCategories"]=incomplete,
                    ["totalBytes"]=all.Sum(p=>p.Bytes),
                    ["totalFiles"]=all.Sum(p=>p.Items.Length),
                    ["categories"]=categories
                },outputPath);
                return 0;
            }
            if(!dry&&!args.Contains("--clean-caches"))return 2;
            for(int i=0;i<args.Length;i++){
                if(args[i] is "--dry-run" or "--silent" or "--clean-caches" or "--json")continue;
                if(args[i]!="--profile"||++i>=args.Length||!Profile(profile=args[i]))return 2;
            }
            if(dry&&args.Contains("--clean-caches")||!dry&&inputs!=null)return 2;
            var exclusions=new Exclusions(local,userHome);
            if(exclusions.State!=ExclusionStorageState.Ready)return 3;
            var scanned=ScanCaches(exclusions);
            var plans=scanned.Where(Workflow.Eligible).ToArray();
            var partialList=scanned.Where(p=>p.Errors>0||p.Limited||p.Busy||p.SkippedRoots.Length>0).Select(p=>new JObj{["Name"]=p.Name,["Errors"]=p.Errors,["Limited"]=p.Limited,["Busy"]=p.Busy,["skippedRoots"]=p.SkippedRoots.Length}).ToArray();
            int partial=partialList.Length;
            if(dry||plans.Length==0){Print(new JObj {["dryRun"]=dry,["profile"]=profile,["partial"]=partial,["partialCategories"]=partialList,["bytes"]=plans.Sum(p=>p.Bytes),["files"]=plans.Sum(p=>p.Items.Length)});return 0;}
            using var audit=new AuditLogStore(local).Begin("cleanup",default,true,"clean-caches");
            var r=new CleanupCore(local,roaming,userProfile:userHome).Clean(plans,default,liveRules:exclusions,quarantine:audit.Track(QuarantineStore.Default()));
            audit.Finish(r.Categories.Sum(c=>c.Deleted),r.Categories.Sum(c=>c.Bytes),
                r.Cancelled?"cancelled":partial>0||r.Outcome!=CleanupOutcome.Completed?"partial":"ok");
            Print(new JObj {["dryRun"]=false,["quarantined"]=true,["profile"]=profile,["partial"]=partial,["bytes"]=r.Categories.Sum(c=>c.Bytes),["outcome"]=r.Outcome.ToString()});
            return r.Outcome==CleanupOutcome.Completed?0:1;
        }catch(Exception e){if(!silent)Console.Error.WriteLine(e.GetType().Name);return 1;}
    }
}
internal static class TaskSchedulerClient {
    internal static string BuildTaskXml(string exe,string profile,string frequency,string time,bool portable=false,bool watch=false){
        if(!Cli.Profile(profile)||frequency is not ("Daily" or "Weekly")||
           !TimeOnly.TryParseExact(time,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))throw new FormatException();
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string key,params object[] values)=>new(ns+key,values);
        var day=DateTime.Today;
        if(frequency=="Weekly")day=day.AddDays((8-(int)day.DayOfWeek)%7);
        var trigger=frequency=="Daily"?E("ScheduleByDay",E("DaysInterval",1)):E("ScheduleByWeek",E("WeeksInterval",1),E("DaysOfWeek",E("Monday")));
        return E("Task",new XAttribute("version","1.2"),
            E("Triggers",E("CalendarTrigger",E("StartBoundary",day.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+"T"+time+":00"),trigger)),
            E("Principals",E("Principal",E("UserId",FileGuard.CurrentUser().Value),E("LogonType","InteractiveToken"),E("RunLevel","LeastPrivilege"))),
            E("Settings",E("DisallowStartIfOnBatteries",true),E("StartWhenAvailable",true)),
            E("Actions",E("Exec",E("Command",exe),E("Arguments",(watch?"--snapshot":"--clean-caches --silent --profile "+profile)+(portable?" --portable":""))))).ToString();
    }
    internal static string LastSample(){
        try{
            var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            var sample=DiagnosticsService.ReadSpaceSnapshots(Workflow.Local,drive.Name,drive.TotalSize,DateTime.Today).Samples.FirstOrDefault();
            if(sample==null)return null;
            var path=Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"space",DiagnosticsService.SpaceFileName(sample.Date,drive.Name));
            using var file=FileGuard.OpenRegularRead(path);
            return File.GetLastWriteTimeUtc(file.Stream.SafeFileHandle).ToString("O");
        }catch{return null;}
    }
    static dynamic CreateSchedulerService()=>Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)??throw new InvalidOperationException();
    internal static string Watch(string action=null){
        try{
            dynamic service=CreateSchedulerService();
            service.Connect();
            dynamic folder=service.GetFolder(@"\");
            string name="CleanupStudio.SpaceWatch."+FileGuard.CurrentUser().Value;
            if(action=="watch.enable")
                folder.RegisterTask(name,BuildTaskXml(Environment.ProcessPath,"Basic","Daily","09:00",AppSettings.IsPortable,true),2,null,null,3,null);
            dynamic task;
            try{task=folder.GetTask(name);}
            catch(Exception e) when(e.HResult==unchecked((int)0x80070002)){return "Off";}
            dynamic actions=task.Definition.Actions;
            if(actions.Count!=1 || !String.Equals((string)actions[1].Path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) ||
                actions[1].Arguments!="--snapshot"+(AppSettings.IsPortable?" --portable":""))throw new InvalidOperationException();
            if(action=="watch.remove"){folder.DeleteTask(name,0);return "Off";}
            return task.Enabled?"Enabled":"Disabled";
        }catch when(action==null){return "Unavailable";}
    }
    internal static void Apply(string profile,string frequency,string time){
        dynamic service=CreateSchedulerService();
        service.Connect();
        dynamic folder=service.GetFolder(@"\");
        string name="CleanupStudio.Next."+FileGuard.CurrentUser().Value;
        if(frequency=="Off"){
            try{folder.DeleteTask(name,0);}
            catch(Exception e) when(e.HResult==unchecked((int)0x80070002)){}
        }
        else folder.RegisterTask(name,BuildTaskXml(Environment.ProcessPath,profile,frequency,time,AppSettings.IsPortable),6,null,null,3,null);
    }
}
internal sealed partial class Shell {
    string WebFolder(){
        var path=Path.Combine(Storage,"WebView");
        FileGuard.CreateSettingsDirectory(path);
        FileGuard.ValidateSettingsDirectory(path);
        return path;
    }
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    internal void Activate(){
        if(closing)return;
        ShowWindow(Handle,minimized?9:5);
        SetForegroundWindow(Handle);
    }
    NotifyIcon tray;
    readonly System.Windows.Forms.Timer diskTimer=new(){Interval=3600000};
    static Icon trayOwnedIcon;
    internal static void DisposeTray(ref NotifyIcon icon){
        var old=icon;
        icon=null;
        old?.ContextMenuStrip?.Dispose();
        old?.Dispose();
        var oldIcon=System.Threading.Interlocked.Exchange(ref trayOwnedIcon,null);
        oldIcon?.Dispose();
    }
    void ConfigureTray(){
        DisposeTray(ref tray);
        if(!prefs.MinimizeToTray)return;
        var menu=new ContextMenuStrip();
        menu.Items.Add(L.T("Open"),null,(_,_)=>Activate());
        menu.Items.Add(L.T("Quick clean"),null,(_,_)=>{Activate();Notify("shortcut","scan");});
        menu.Items.Add(L.T("Quarantine"),null,(_,_)=>{Activate();Notify("shortcut","vault");});
        menu.Items.Add(L.T("Exit"),null,(_,_)=>SendMessage(Handle,16,0,0));
        Icon appIcon=null;
        try{
            string exe=Environment.ProcessPath;
            if(!string.IsNullOrEmpty(exe)&&File.Exists(exe))appIcon=Icon.ExtractAssociatedIcon(exe);
        }catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
        trayOwnedIcon=appIcon;
        tray=new(){Text=Program.Brand,Icon=appIcon??SystemIcons.Application,ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Activate();
    }
    void CheckDisk(){
        try{
            var d=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            DiagnosticsService.SaveSpaceSnapshot(snapshotLocal,d.Name,d.AvailableFreeSpace,d.TotalSize,DateTime.Now);
            var now=DateTime.UtcNow;
            if(tray==null||100d*d.AvailableFreeSpace/d.TotalSize>=prefs.LowDiskThresholdPercent||
                DateTimeOffset.TryParse(prefs.LastLowDiskNoticeDate,out var last)&&now-last<TimeSpan.FromDays(1))return;
            var next=AppSettings.Normalize(prefs);
            next.LastLowDiskNoticeDate=now.ToString("O");
            AppSettings.Save(root,next);
            prefs=next;
            tray.ShowBalloonTip(5000,Program.Brand,L.T("Low system disk space"),ToolTipIcon.Warning);
        }catch(Exception ex){System.Diagnostics.Trace.TraceWarning(ex.GetType().Name);}
    }
}
