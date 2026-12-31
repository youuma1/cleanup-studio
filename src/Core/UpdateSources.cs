using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

// Only the host chooses executables and argument templates. Never execute a renderer-supplied command.
internal static partial class UpdateSources {
    internal sealed record PythonEnv(string Exe,string Label,string Location,string Variant,bool UseUserFlag);
    internal sealed record Tool(string Name,string Exe,string[] Prefix,string Variant=null,string ExtraPath=null,PythonEnv[] PythonEnvs=null,string UvExe=null,NodeEnv[] Nodes=null);
    internal sealed record ProbeResult(string Name,Tool Tool,string Reason=null,string Location=null):IUpdateProvider {
        public WinGetOutput Query(CancellationToken token)=>Invoke(Tool,token);
    }
    internal sealed record Report(string Name,Package[] Rows,string Error=null,string Reason=null,long ElapsedMs=0,int ExitCode=0,bool TimedOut=false,bool Truncated=false,string SafeError=null,string[] Environments=null);
    static bool Valid(string name,string id)=>id!=null&&id.Length<=180&&!id.Contains("..",StringComparison.Ordinal)
        &&Regex.IsMatch(id,name switch{
            "npm" or "pnpm" or "Bun" or "Yarn"=>@"\A(?:@[a-zA-Z0-9][a-zA-Z0-9._-]*/)?[a-zA-Z0-9][a-zA-Z0-9._-]*\z",
            "Composer" or "GitHub Releases"=>@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*/[a-zA-Z0-9][a-zA-Z0-9._-]*\z",
            "GitHub CLI"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*/gh-[a-zA-Z0-9._-]+\z",
            "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*\.[a-zA-Z0-9._-]+\z",
            "vcpkg"=>@"\A[a-zA-Z0-9][a-zA-Z0-9._:-]*\z",
            _=>@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*\z"});
    static bool VersionToken(string v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9a-zA-Z][0-9a-zA-Z.+_-]{0,95}\z");
    internal static string[] Arguments(string name,Package row=null,bool onDemand=false){
        bool scan=row==null;
        string id=row?.Id,version=row?.Available;
        if(!scan&&(name is "npm" or "pnpm" or "pip" or "Chocolatey" or "Composer"&&string.IsNullOrEmpty(version)||!Valid(name,id)||row.Pinned||row.Manager!=name||!string.IsNullOrEmpty(version)&&!VersionToken(version)))throw new InvalidOperationException();
        return name switch{
            "npm"=>scan?["outdated","--global","--json","--fetch-retries=0"]:["install","--global",id+"@"+version,"--no-audit","--no-fund"],
            "pnpm"=>scan?["outdated","--global","--format","json"]:["add","--global",id+"@"+version],
            "Yarn"=>scan?["global","list","--depth=0"]:["global","upgrade",id],
            "Bun"=>scan?["pm","ls","--global"]:["update","--global",id],
            "Deno"=>scan?["--version"]:["upgrade"],
            "Composer"=>scan?["global","outdated","--format=json","--direct","--no-interaction","--no-ansi"]:["global","require",id+":"+version,"--no-interaction","--no-ansi"],
            "pip"=>scan?["list","--outdated","--format=json"]:["install","--upgrade",id+"=="+version],
            "conda"=>scan?["list","--json"]:["update","-y",id],
            "Poetry"=>scan?["self","show","plugins"]:["self","update"],
            "pipx"=>scan?["list","--json"]:["upgrade",id],
            "uv"=>scan?["tool","list","--outdated","--color","never"]:["tool","upgrade",id],
            "Chocolatey"=>scan?["outdated","--limit-output","--no-color"]:["upgrade",id,"--version="+version,"--yes","--no-progress"],
            "Skills"=>scan?["check","-g","--json"]:["update",id,"-g","-y","--json"],
            ".NET"=>scan?["tool","list","--global"]:["tool","update","--global",id],
            "GitHub CLI"=>scan?["extension","list"]:["extension","upgrade",id],
            "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf"=>scan?["--list-extensions","--show-versions"]:["--install-extension",id,"--force"],
            "Scoop"=>scan?["status"]:["update",id],
            "Cargo"=>scan?(onDemand?["install","--list"]:["install-update","--list"]):(string.IsNullOrEmpty(version)?["install",id]:["install-update",id]),
            "rustup"=>scan?["check"]:["update",id],
            "Go"=>scan?["version"]:["version"],
            "vcpkg"=>scan?["list"]:["upgrade",id,"--no-dry-run"],
            "RubyGems"=>scan?["outdated"]:["update",id],
            "PowerShell"=>scan?["$ErrorActionPreference='Stop'; $p=[Environment]::GetFolderPath('MyDocuments')+'\\WindowsPowerShell\\Modules\\'; ConvertTo-Json -Compress -InputObject @(Get-InstalledModule | Where-Object { $_.InstalledLocation.StartsWith($p,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { [pscustomobject]@{name=$_.Name;version=$_.Version.ToString()} })"]:
                ["$ErrorActionPreference='Stop'; $u=@{Name=$env:CLEANUP_MODULE;Confirm=$false}; if((Get-Command Update-Module).Parameters.ContainsKey('Scope')){$u.Scope='CurrentUser'}; Update-Module @u"],
            "PowerShell 7"=>scan?["$ErrorActionPreference='Stop'; $p=[Environment]::GetFolderPath('MyDocuments')+'\\PowerShell\\Modules\\'; ConvertTo-Json -Compress -InputObject @(Get-InstalledModule | Where-Object { $_.InstalledLocation.StartsWith($p,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { [pscustomobject]@{name=$_.Name;version=$_.Version.ToString()} })"]:
                ["$ErrorActionPreference='Stop'; Update-Module -Name $env:CLEANUP_MODULE -Scope CurrentUser -Confirm:$false"],
            _=>throw new InvalidOperationException()
        };
    }

    internal static TimeSpan PipScanTimeout(string[] sites,CancellationToken token){
        int packages=0;
        foreach(string site in sites){
            try{
                var options=new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true};
                foreach(string _ in Directory.EnumerateDirectories(site,"*.dist-info",options)){
                    token.ThrowIfCancellationRequested();
                    if(++packages>=340)return TimeSpan.FromMinutes(4);
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){ /* use the known count */ }
        }
        return TimeSpan.FromSeconds(Math.Max(120,70+packages/2));
    }

    static WinGetOutput Invoke(Tool tool,CancellationToken token,Package row=null,string[] query=null,Action<string> onLine=null,
                               Func<ProcessStartInfo,TimeSpan,CancellationToken,WinGetOutput> scanRunner=null){
        TimeSpan scanTimeout=TimeSpan.FromSeconds(tool.Name=="npm"&&query is ["root","--global"]?5:45);
        var info=new ProcessStartInfo(tool.Exe){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
        bool cargoOnDemand=tool.Name=="Cargo"&&tool.Variant=="on-demand";
        foreach(var arg in tool.Prefix.Concat(query??Arguments(tool.Name,row,cargoOnDemand)))info.ArgumentList.Add(arg);
        if(tool.Name is "PowerShell" or "PowerShell 7"&&row!=null)info.Environment["CLEANUP_MODULE"]=row.Id;
        // Scan both interpreter Lib\site-packages and user site-packages so global + --user pip packages are never missed.
        if(tool.Name=="pip"){
            var pyEnv=ResolvePythonForRow(tool,row);
            if(pyEnv!=null&&!string.Equals(info.FileName,pyEnv.Exe,StringComparison.OrdinalIgnoreCase))
                info.FileName=pyEnv.Exe;
            if(row!=null&&pyEnv is {UseUserFlag:true})
                info.ArgumentList.Add("--user");
            if(row==null&&query?[0]!="check"){
                var paths=GetPythonSitePackagePaths(pyEnv?.Exe??tool.Exe,pyEnv?.Variant??tool.Variant);
                if(query==null)scanTimeout=PipScanTimeout(paths,token);
                foreach(string sp in paths){info.ArgumentList.Add("--path");info.ArgumentList.Add(sp);}
            }
        }
        if(tool.Name=="Cargo"){
            var prepend=DistinctPaths(Path.GetDirectoryName(tool.Exe),tool.ExtraPath);
            if(prepend.Length>0){
                string existing=info.Environment.TryGetValue("PATH",out var p)?p:Environment.GetEnvironmentVariable("PATH")??"";
                info.Environment["PATH"]=string.Join(Path.PathSeparator,prepend)+(string.IsNullOrEmpty(existing)?"":Path.PathSeparator+existing);
            }
        }
        info.Environment["NO_COLOR"]="1";
        info.Environment["DISABLE_TELEMETRY"]="1";
        info.Environment["DO_NOT_TRACK"]="1";
        info.Environment["GH_NO_UPDATE_NOTIFIER"]="1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";
        info.Environment["DOTNET_NOLOGO"]="1";
        info.Environment["PYTHONUTF8"]="1";
        info.Environment.Remove("NODE_OPTIONS");
        info.Environment.Remove("NODE_PATH");
        if(tool.Name is "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf")info.Environment["ELECTRON_RUN_AS_NODE"]="1";
        if(scanRunner!=null&&row==null)return scanRunner(info,scanTimeout,token);
        return WinGet.Capture(info,row==null?scanTimeout:TimeSpan.FromMinutes(15),token,row!=null,onLine:onLine);
    }

    internal static Tool ForEnvironment(Tool tool,Package row,CancellationToken token=default){
        if(tool.Name=="npm"&&tool.Nodes!=null)
            return ResolveNodes(tool,token,null).FirstOrDefault(n=>n.Label==row.Environment).Bound??throw new InvalidOperationException("staleItem");
        if(tool.Name!="pip")return tool;
        var target=ResolvePythonForRow(tool,row);
        return target==null?tool:tool with {Exe=target.Exe,Variant=target.Variant,PythonEnvs=[target]};
    }
    static PythonEnv ResolvePythonForRow(Tool tool,Package row){
        if(tool.PythonEnvs is not {Length:>0}){
            if(!string.IsNullOrEmpty(row?.Environment))throw new InvalidOperationException("staleItem");
            return null;
        }
        if(!string.IsNullOrEmpty(row?.Environment)){
            var hit=tool.PythonEnvs.FirstOrDefault(e=>string.Equals(e.Label,row.Environment,StringComparison.OrdinalIgnoreCase));
            return hit??throw new InvalidOperationException("staleItem");
        }
        if(row!=null&&tool.PythonEnvs.Length>1)throw new InvalidOperationException("staleItem");
        return tool.PythonEnvs[0];
    }

    static string[] GetPythonSitePackagePaths(string pyExe,string variant){
        var paths=new List<string>();
        string pyDir=Path.GetDirectoryName(pyExe);
        if(string.IsNullOrEmpty(pyDir))return [];
        string rootDir=string.Equals(Path.GetFileName(pyDir),"Scripts",StringComparison.OrdinalIgnoreCase)
            ?Path.GetDirectoryName(pyDir):pyDir;
        string libSite=Combine(rootDir,@"Lib\site-packages");
        if(HasDir(libSite))paths.Add(libSite);
        if(variant is not ("venv" or "uv" or "pipx" or "conda")){
            string verDir=Path.GetFileName(rootDir);
            string userSite=Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Python",verDir,"site-packages");
            if(HasDir(userSite))paths.Add(userSite);
        }
        return DistinctPaths(paths.ToArray());
    }

    internal static Report ScanPipAllEnvs(Tool tool,CancellationToken token,
        Func<ProcessStartInfo,TimeSpan,CancellationToken,WinGetOutput> runner=null){
        var sw=Stopwatch.StartNew();
        var envs=tool.PythonEnvs is {Length:>0}?tool.PythonEnvs:[new PythonEnv(tool.Exe,PythonLabelFor(tool.Exe,"standard",tool.Variant),"standard",tool.Variant,false)];
        var allRows=new List<Package>();
        bool anyPartial=false,anyTimedOut=false,anyTruncated=false,anyFailed=false;
        int lastExit=0;
        string lastErr=null;
        var envLabels=envs.Select(e=>e.Label).ToArray();
        bool multi=envs.Length>1;

        foreach(var py in envs){
            token.ThrowIfCancellationRequested();
            WinGetOutput raw=null;
            // uv may omit the separate user site. Ask pip for both locations in that case.
            if(!string.IsNullOrEmpty(tool.UvExe)&&HasFile(tool.UvExe)&&GetPythonSitePackagePaths(py.Exe,py.Variant).Length<2){
                var uvPsi=new ProcessStartInfo(tool.UvExe){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
                uvPsi.ArgumentList.Add("pip");uvPsi.ArgumentList.Add("list");uvPsi.ArgumentList.Add("--outdated");
                uvPsi.ArgumentList.Add("--format=json");uvPsi.ArgumentList.Add("--python");uvPsi.ArgumentList.Add(py.Exe);
                uvPsi.Environment["NO_COLOR"]="1";uvPsi.Environment["DO_NOT_TRACK"]="1";
                WinGetOutput uvRes;
                try{
                    var timeout=TimeSpan.FromSeconds(45);
                    uvRes=runner!=null?runner(uvPsi,timeout,token):WinGet.Capture(uvPsi,timeout,token);
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                    uvRes=new WinGetOutput{ExitCode=-1};
                }
                if(!uvRes.TimedOut&&!uvRes.Truncated&&uvRes.ExitCode==0&&!string.IsNullOrWhiteSpace(uvRes.Output))
                    try{
                        using var data=JsonDocument.Parse(StripJsonNoise(uvRes.Output,true),InventoryJson);
                        if(data.RootElement.ValueKind==JsonValueKind.Array)raw=uvRes;
                    }catch(JsonException){ /* fall back to the interpreter */ }
            }
            if(raw==null){
                var envTool=tool with {Exe=py.Exe,Variant=py.Variant,PythonEnvs=[py]};
                try{raw=Invoke(envTool,token,scanRunner:runner);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                    anyFailed=true;lastExit=-1;lastErr=e.GetType().Name;continue;
                }
            }
            lastExit=raw.ExitCode;
            if(raw.TimedOut)anyTimedOut=true;
            if(raw.Truncated)anyTruncated=true;
            if(!string.IsNullOrWhiteSpace(raw.Error))lastErr=SupportDiagnostics.MaskPaths(WinGet.Escape.Replace(raw.Error.Trim(),""));
            Report rep;
            try{rep=Parse("pip",raw);}
            catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException){
                anyFailed=true;continue;
            }
            if(rep.Error=="Failed"||rep.Error=="TimedOut")anyFailed=true;
            else if(rep.Error=="Partial")anyPartial=true;
            foreach(var pkg in rep.Rows){
                if(multi||!string.IsNullOrEmpty(py.Label))pkg.Environment=py.Label;
                allRows.Add(pkg);
            }
        }
        sw.Stop();
        string errState=allRows.Count==0&&anyTimedOut?"TimedOut":allRows.Count==0&&anyFailed?"Failed":(anyPartial||anyFailed)?"Partial":null;
        return new Report("pip",allRows.ToArray(),errState,null,sw.ElapsedMilliseconds,lastExit,anyTimedOut,anyTruncated,
            lastErr is {Length:>220}?lastErr[..220]+"…":lastErr,envLabels);
    }

    internal static string SavePreUpdateSnapshot(string manager,Tool tool,string localAppData,CancellationToken token){
        try{
            string dir=Path.Combine(AppSettings.AppDataDirectory(localAppData),"snapshots");
            Directory.CreateDirectory(dir);
            string stamp=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N");
            if(manager=="pip"&&tool!=null){
                var res=Invoke(tool,token,query:["freeze"]);
                if(res.ExitCode==0&&!res.TimedOut&&!string.IsNullOrWhiteSpace(res.Output)){
                    string file=Path.Combine(dir,$"pip-freeze-{stamp}.txt");
                    if(res.Truncated)return null;
                    var versions=res.Output.Split('\n').Select(x=>x.Trim()).Where(x=>
                        Regex.IsMatch(x,@"\A[A-Za-z0-9][A-Za-z0-9._-]*==[A-Za-z0-9][A-Za-z0-9.!+_-]*\z")).ToArray();
                    if(versions.Length==0)return null;
                    FileGuard.WriteNewText(file,".txt",string.Join("\r\n",versions));
                    return file;
                }
            }else if(manager=="npm"&&tool!=null){
                var res=Invoke(tool,token,query:["list","--global","--depth=0","--json"]);
                if(res.ExitCode==0&&!res.TimedOut&&!string.IsNullOrWhiteSpace(res.Output)){
                    string file=Path.Combine(dir,$"npm-global-{stamp}.json");
                    if(res.Truncated)return null;
                    using var doc=JsonDocument.Parse(StripJsonNoise(res.Output,false),InventoryJson);
                    var versions=new Dictionary<string,string>();
                    foreach(var dep in doc.RootElement.GetProperty("dependencies").EnumerateObject()){
                        if(Valid("npm",dep.Name)&&dep.Value.TryGetProperty("version",out var version)&&VersionToken(version.GetString()))
                            versions[dep.Name]=version.GetString();
                    }
                    if(versions.Count==0)return null;
                    FileGuard.WriteNewText(file,".json",JsonSerializer.Serialize(versions));
                    return file;
                }
            }
        }catch(Exception ex){Debug.WriteLine("SavePreUpdateSnapshot: "+ex.GetType().Name);}
        return null;
    }

    internal static string RunPipCheck(Tool tool,Package row,CancellationToken token){
        if(tool?.Name!="pip")return null;
        try{
            var res=Invoke(ForEnvironment(tool,row,token),token,query:["check"]);
            if(res.TimedOut||res.ExitCode==0)return null;
            string clean=SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine((res.Output+"\n"+res.Error).Trim()));
            return clean.Length>260?clean[..260]+"…":clean;
        }catch(Exception ex){Debug.WriteLine("RunPipCheck: "+ex.GetType().Name);return null;}
    }

    static Report ScanGoTools(Tool tool){
        var sw=Stopwatch.StartNew();
        var list=new List<Package>();
        if(!string.IsNullOrEmpty(tool.ExtraPath)&&HasDir(tool.ExtraPath)){
            try{
                foreach(string exe in Directory.EnumerateFiles(tool.ExtraPath,"*.exe").Take(120)){
                    string id=Path.GetFileNameWithoutExtension(exe);
                    if(Valid("Go",id))list.Add(new Package{Manager="Go",Source="Go",Id=id,Name=id,Installed="installed",Available=""});
                }
            }catch(Exception ex){Debug.WriteLine("ScanGoTools: "+ex.GetType().Name);}
        }
        sw.Stop();
        return new Report("Go",list.ToArray(),null,null,sw.ElapsedMilliseconds,0);
    }

    // Separate concurrency budgets: local fast probes (6) vs network-bound probes (4), with 1 transient-network retry.
    internal const int MaxParallelScans=6;
    internal const int MaxNetworkParallelScans=4;
    internal static async Task Scan(Action<Report> publish,CancellationToken token,IUpdateProvider[] probes=null){
        token.ThrowIfCancellationRequested();
        var active=(probes??Probe()).Where(x=>x.Tool!=null).ToArray();
        var local=active.Where(p=>!p.IsNetworkBound).ToArray();
        var network=active.Where(p=>p.IsNetworkBound).ToArray();
        async Task RunOne(IUpdateProvider probe,CancellationToken ct){
            var tool=probe.Tool;
            bool cargoOnDemand=tool.Name=="Cargo"&&tool.Variant=="on-demand";
            Report report;
            var sw=Stopwatch.StartNew();
            try{
                if(tool.Name=="pip"){
                    report=ScanPipAllEnvs(tool,ct) with {Reason=probe.Reason};
                }else if(tool.Name=="npm"&&tool.Nodes!=null){
                    report=ScanNodes(tool,ct);
                }else if(tool.Name=="Go"){
                    report=ScanGoTools(tool) with {Reason=probe.Reason};
                }else{
                    var raw=probe.Query(ct);
                    if(UpdateProviderCatalog.IsNetworkBound(tool.Name)&&raw.ExitCode!=0&&
                       UpdateProviderCatalog.IsTransientNetworkError(raw.Error,raw.TimedOut)&&!ct.IsCancellationRequested){
                        await Task.Delay(600,ct).ConfigureAwait(false);
                        raw=probe.Query(ct);
                    }
                    sw.Stop();
                    string safeErr=string.IsNullOrWhiteSpace(raw.Error)?null:SupportDiagnostics.MaskPaths(WinGet.Escape.Replace(raw.Error.Trim(),""));
                    if(safeErr is {Length:>220})safeErr=safeErr[..220]+"…";
                    report=Parse(tool.Name,raw,cargoOnDemand) with {
                        Reason=probe.Reason,ElapsedMs=sw.ElapsedMilliseconds,ExitCode=raw.ExitCode,
                        TimedOut=raw.TimedOut,Truncated=raw.Truncated,SafeError=safeErr
                    };
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException){
                sw.Stop();
                report=new(tool.Name,[],"Failed",probe.Reason,sw.ElapsedMilliseconds,-1,false,false,e.GetType().Name);
            }
            publish(report);
        }
        await Task.WhenAll(
            Parallel.ForEachAsync(local,new ParallelOptions{MaxDegreeOfParallelism=MaxParallelScans,CancellationToken=token},(p,ct)=>new ValueTask(RunOne(p,ct))),
            Parallel.ForEachAsync(network,new ParallelOptions{MaxDegreeOfParallelism=MaxNetworkParallelScans,CancellationToken=token},(p,ct)=>new ValueTask(RunOne(p,ct)))
        ).ConfigureAwait(false);
    }

    internal static Package Reverse(WinGetHistoryEntry entry){
        if(!entry.Success||entry.Manager is not ("npm" or "pip")||entry.Manager!=entry.Source||
            !Valid(entry.Manager,entry.Id)||!VersionToken(entry.FromVersion)||!VersionToken(entry.ToVersion)||
            !char.IsAsciiDigit(entry.FromVersion[0])||!char.IsAsciiDigit(entry.ToVersion[0])||
            entry.FromVersion==entry.ToVersion)return null;
        return new Package{Manager=entry.Manager,Source=entry.Manager,Id=entry.Id,Name=entry.Id,
            Installed=entry.ToVersion,Available=entry.FromVersion};
    }

    internal static string RollbackRecipe(WinGetHistoryEntry entry){
        if(entry==null||!entry.Success||string.IsNullOrWhiteSpace(entry.Id)||
           string.IsNullOrWhiteSpace(entry.FromVersion)||
           string.Equals(entry.FromVersion,entry.ToVersion,StringComparison.OrdinalIgnoreCase))return null;
        string mgr=string.IsNullOrWhiteSpace(entry.Manager)?"WinGet":entry.Manager;
        if(!IsKnownSource(mgr)||!IsValidPackageId(mgr,entry.Id)||!VersionToken(entry.FromVersion)||
           !char.IsAsciiDigit(entry.FromVersion[0]))return null;
        return mgr switch{
            "pip"=>"python -m pip install "+QuoteArg(entry.Id+"=="+entry.FromVersion),
            "uv"=>"uv tool install "+QuoteArg(entry.Id+"=="+entry.FromVersion),
            "pipx"=>"pipx install "+QuoteArg(entry.Id+"=="+entry.FromVersion),
            "npm"=>"npm install --global "+QuoteArg(entry.Id+"@"+entry.FromVersion),
            "pnpm"=>"pnpm add --global "+QuoteArg(entry.Id+"@"+entry.FromVersion),
            "Bun"=>"bun add --global "+QuoteArg(entry.Id+"@"+entry.FromVersion),
            "Deno"=>"deno upgrade --version "+QuoteArg(entry.FromVersion),
            "WinGet"=>"winget install --id "+QuoteArg(entry.Id)+" --version "+QuoteArg(entry.FromVersion)+" --exact --force",
            "Chocolatey"=>"choco install "+QuoteArg(entry.Id)+" --version "+QuoteArg(entry.FromVersion)+" --allow-downgrade --yes",
            _=>null
        };
    }

    static readonly Regex GoModuleRegex=new(@"\A[a-zA-Z0-9][a-zA-Z0-9.-]*\.[a-zA-Z]{2,}(?:/[a-zA-Z0-9._~+-]+)+\z",RegexOptions.CultureInvariant);
    internal static bool IsValidGoModule(string module)=>!string.IsNullOrWhiteSpace(module)&&module.Length<=200&&
        GoModuleRegex.IsMatch(module)&&!module.Contains("..",StringComparison.Ordinal);

    internal static string ManagedActionPreview(string manager,string id)=>manager switch{
        "Poetry"=>"poetry self update",
        "vcpkg"=>"vcpkg upgrade --no-dry-run",
        "Go" when IsValidGoModule(id)=>"go install "+QuoteArg(id+"@latest"),
        _=>null
    };

    static string NormalizePipName(string name)=>Regex.Replace(name??"","[-_.]+","-").ToLowerInvariant();

    static bool Matches(Tool tool,Package row,string version,CancellationToken token){
        var result=Invoke(tool,token,query:tool.Name=="npm"?["list","--global","--depth=0","--json"]:["list","--format=json"]);
        if(result.ExitCode!=0||result.TimedOut||result.Truncated)return false;
        try{
            using var doc=JsonDocument.Parse(StripJsonNoise(result.Output,tool.Name=="pip"),InventoryJson);
            var root=doc.RootElement;
            if(tool.Name=="npm")return root.TryGetProperty("dependencies",out var deps)&&deps.TryGetProperty(row.Id,out var dep)
                &&!dep.TryGetProperty("link",out _)&&dep.GetProperty("version").GetString()==version;
            string expected=NormalizePipName(row.Id);
            return root.EnumerateArray().Any(e=>!e.TryGetProperty("editable_project_location",out _)&&
                NormalizePipName(e.GetProperty("name").GetString())==expected&&e.GetProperty("version").GetString()==version);
        }catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException){return false;}
    }

    internal static bool IsValidPackageId(string name,string id)=>name=="WinGet"?WinGet.IsValidPackageId(id):Valid(name,id);

    internal static string InstallPreview(string manager,string id,string source=null){
        if(!IsKnownSource(manager)||!IsValidPackageId(manager,id))throw new InvalidOperationException();
        return manager switch{
            "WinGet"=>"winget install --id "+QuoteArg(id)+" --exact"+(!string.IsNullOrWhiteSpace(source)&&WinGet.IsValidPackageId(source)?" --source "+QuoteArg(source):""),
            "npm"=>"npm install --global "+QuoteArg(id),
            "pnpm"=>"pnpm add --global "+QuoteArg(id),
            "Yarn"=>"yarn global add "+QuoteArg(id),
            "Bun"=>"bun add --global "+QuoteArg(id),
            "Deno"=>"deno upgrade",
            "Composer"=>"composer global require "+QuoteArg(id),
            "pip"=>"python -m pip install "+QuoteArg(id),
            "conda"=>"conda install -y "+QuoteArg(id),
            "Poetry"=>"poetry self add "+QuoteArg(id),
            "pipx"=>"pipx install "+QuoteArg(id),
            "uv"=>"uv tool install "+QuoteArg(id),
            "Chocolatey"=>"choco install "+QuoteArg(id)+" --yes",
            "Skills"=>"skills add "+QuoteArg(id)+" -g",
            ".NET"=>"dotnet tool install --global "+QuoteArg(id),
            "GitHub CLI"=>"gh extension install "+QuoteArg(id),
            "VS Code Insiders"=>"code-insiders --install-extension "+QuoteArg(id),
            "VS Code"=>"code --install-extension "+QuoteArg(id),
            "Cursor"=>"cursor --install-extension "+QuoteArg(id),
            "VSCodium"=>"codium --install-extension "+QuoteArg(id),
            "Windsurf"=>"windsurf --install-extension "+QuoteArg(id),
            "Scoop"=>"scoop install "+QuoteArg(id),
            "Cargo"=>"cargo install "+QuoteArg(id),
            "rustup"=>"rustup update "+QuoteArg(id),
            "Go"=>"go install "+QuoteArg(id)+"@latest",
            "vcpkg"=>"vcpkg install "+QuoteArg(id),
            "RubyGems"=>"gem install "+QuoteArg(id),
            "GitHub Releases"=>"https://github.com/"+id+"/releases/latest",
            "PowerShell"=>"Install-Module -Name "+id+" -Scope CurrentUser",
            "PowerShell 7"=>"pwsh -NoProfile -Command \"Install-Module -Name "+id+" -Scope CurrentUser\"",
            _=>throw new InvalidOperationException()
        };
    }

    internal static bool IsKnownSource(string name)=>name is
        "WinGet" or "npm" or "Skills" or "uv" or "pip" or "conda" or "Poetry" or "Chocolatey" or ".NET" or
        "GitHub CLI" or "GitHub Releases" or "Scoop" or "PowerShell" or "PowerShell 7" or
        "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf" or
        "Cargo" or "rustup" or "pnpm" or "Yarn" or "pipx" or "Bun" or "Deno" or "Composer" or "Go" or "vcpkg" or "RubyGems";

    static string QuoteArg(string arg)=>arg.Any(c=>char.IsWhiteSpace(c)||c=='"')?"\""+arg.Replace("\"","\\\"")+"\"":arg;

    internal static string CommandPreview(Package row,bool includeUnknown=false){
        if(row==null)throw new InvalidOperationException();
        if(row.Manager=="WinGet")
            return "winget "+string.Join(" ",WinGet.UpdateArguments(row,includeUnknown).Select(QuoteArg));
        if(row.Manager is "PowerShell" or "PowerShell 7"){
            Arguments(row.Manager,row);
            string cmd="Update-Module -Name "+row.Id+" -Scope CurrentUser -Confirm:$false";
            return row.Manager=="PowerShell 7"?"pwsh -NoProfile -Command \""+cmd+"\"":cmd;
        }
        string[] args=Arguments(row.Manager,row);
        string prefix=row.Manager switch{
            "npm"=>"npm",
            "pnpm"=>"pnpm",
            "Yarn"=>"yarn",
            "Bun"=>"bun",
            "Deno"=>"deno",
            "Composer"=>"composer",
            "pip"=>"python -m pip",
            "conda"=>"conda",
            "Poetry"=>"poetry",
            "pipx"=>"pipx",
            "uv"=>"uv",
            "Chocolatey"=>"choco",
            "Skills"=>"skills",
            ".NET"=>"dotnet",
            "GitHub CLI"=>"gh",
            "VS Code Insiders"=>"code-insiders",
            "VS Code"=>"code",
            "Cursor"=>"cursor",
            "VSCodium"=>"codium",
            "Windsurf"=>"windsurf",
            "Scoop"=>"scoop",
            "Cargo"=>"cargo",
            "rustup"=>"rustup",
            "Go"=>"go",
            "vcpkg"=>"vcpkg",
            "RubyGems"=>"gem",
            _=>throw new InvalidOperationException()
        };
        return prefix+" "+string.Join(" ",args.Select(QuoteArg));
    }

    internal static WinGetOutput Apply(Package row,CancellationToken token,Action<string> onLine=null){
        if(row.Manager is "Go" or "Poetry" or "vcpkg" or "GitHub Releases")throw new InvalidOperationException();
        var tool=ForEnvironment(Detect().First(t=>t.Name==row.Manager),row,token);
        if(row.Pinned)throw new InvalidOperationException();
        bool cargoOnDemand=tool.Name=="Cargo"&&tool.Variant=="on-demand";
        if(row.Manager is not ("npm" or "pip")){
            Report fresh;
            try{fresh=Parse(tool.Name,Invoke(tool,token),cargoOnDemand);}
            catch(JsonException error){throw new InvalidOperationException("Invalid package metadata",error);}
            if(!fresh.Rows.Any(x=>x.Id==row.Id&&!x.Pinned&&x.Installed==row.Installed&&x.Available==row.Available))
                throw new InvalidOperationException("staleItem");
        }
        bool exact=row.Manager is "npm" or "pip";
        if(exact&&!Matches(tool,row,row.Installed,token))throw new InvalidOperationException("staleItem");
        var result=Invoke(tool,token,row,onLine:onLine);
        if(exact&&!result.TimedOut&&result.ExitCode==0&&!Matches(tool,row,row.Available,token))
            throw new InvalidOperationException("versionUnchanged");
        return result;
    }
}
