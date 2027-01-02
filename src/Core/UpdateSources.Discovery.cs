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
    internal sealed record ProbeEnv(
        string Home,string Local,string Roaming,string Programs,string ProgramData,string Documents,string SystemDir,
        Func<string,string> Env){
        internal static ProbeEnv Current()=>new(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.SystemDirectory,
            Environment.GetEnvironmentVariable);
        internal string Var(string key){
            string value=Env?.Invoke(key)?.Trim().Trim('"');
            return IsRooted(value)?value:null;
        }
    }

    static bool IsRooted(string path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path);
    static string Combine(string root,params string[] parts)=>IsRooted(root)?Path.Combine([root,..parts]):null;
    static bool HasFile(string path){
        if(!IsRooted(path))return false;
        try{return File.Exists(path);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException){return false;}
    }
    static bool HasDir(string path){
        if(!IsRooted(path))return false;
        try{return Directory.Exists(path);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException){return false;}
    }
    static Version ParseDirVersion(string path){
        string name=Path.GetFileName(path);
        if(string.IsNullOrEmpty(name))return null;
        if(name[0] is 'v' or 'V')name=name[1..];
        int dash=name.IndexOfAny(['-','+']);
        if(dash>0)name=name[..dash];
        return Version.TryParse(name,out var version)?version:null;
    }
    static string[] ChildDirs(string path,int limit=32,bool versionSort=false){
        if(!HasDir(path))return [];
        try{
            var dirs=Directory.EnumerateDirectories(path);
            if(versionSort)
                return dirs.OrderByDescending(ParseDirVersion)
                    .ThenByDescending(Path.GetFileName,StringComparer.OrdinalIgnoreCase)
                    .Take(limit).ToArray();
            return dirs.OrderByDescending(Path.GetFileName,StringComparer.OrdinalIgnoreCase).Take(limit).ToArray();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException){return [];}
    }
    static string[] DistinctPaths(params string[] paths)=>paths.Where(IsRooted).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    static string[] ScoopRoots(ProbeEnv env)=>DistinctPaths(env.Var("SCOOP"),Combine(env.Home,"scoop"));
    static string[] CargoBins(ProbeEnv env)=>DistinctPaths(
        [Combine(env.Var("CARGO_HOME"),"bin"),Combine(env.Home,@".cargo\bin"),..ScoopRoots(env).Select(r=>Path.Combine(r,"shims"))]);

    internal static bool IsWindowsAppsPythonStub(string path){
        if(string.IsNullOrWhiteSpace(path))return true;
        string norm=path.Replace('/','\\');
        if(norm.Contains(@"\Microsoft\WindowsApps\",StringComparison.OrdinalIgnoreCase)&&
           Path.GetFileName(norm).StartsWith("python",StringComparison.OrdinalIgnoreCase))
            return true;
        try{
            var fi=new FileInfo(path);
            if(fi.Exists&&fi.Length==0&&(fi.Attributes&FileAttributes.ReparsePoint)!=0)return true;
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return true;}
        return false;
    }

    static string PythonLabelFor(string exe,string loc,string variant){
        string dirName=Path.GetFileName(Path.GetDirectoryName(exe)??"")??"";
        if(string.Equals(dirName,"Scripts",StringComparison.OrdinalIgnoreCase))
            dirName=Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(exe)??"")??"")??"venv";
        var m=Regex.Match(dirName,@"^Python(\d)(\d{1,2})$",RegexOptions.IgnoreCase);
        if(m.Success)return $"Python {m.Groups[1].Value}.{m.Groups[2].Value}";
        if(loc=="conda")return "Conda ("+dirName+")";
        if(loc=="scoop")return "Python (Scoop)";
        if(variant=="venv")return "venv ("+dirName+")";
        return string.IsNullOrWhiteSpace(dirName)?"Python":dirName;
    }

    static string[] QueryPyLauncher(ProbeEnv env){
        string[] launchers=DistinctPaths(
            Combine(env.Local,@"Programs\Python\Launcher\py.exe"),
            Combine(env.SystemDir,"py.exe"),
            Combine(Path.GetDirectoryName(env.SystemDir),"py.exe"));
        string pyLauncher=launchers.FirstOrDefault(HasFile);
        if(pyLauncher==null)return [];
        try{
            var psi=new ProcessStartInfo(pyLauncher){UseShellExecute=false,WorkingDirectory=env.SystemDir??Environment.SystemDirectory};
            psi.ArgumentList.Add("-0p");
            var res=WinGet.Capture(psi,TimeSpan.FromSeconds(3),CancellationToken.None);
            if(res.TimedOut||res.ExitCode!=0||string.IsNullOrWhiteSpace(res.Output))return [];
            return ParsePyLauncherOutput(res.Output);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException){
            Debug.WriteLine("QueryPyLauncher: "+e.GetType().Name);
            return [];
        }
    }

    internal static string[] ParsePyLauncherOutput(string output){
        if(string.IsNullOrWhiteSpace(output))return [];
        var found=new List<string>();
        foreach(string raw in output.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            var m=Regex.Match(raw,@"([A-Za-z]:\\[^\r\n]+?python(?:\d+(?:\.\d+)?)?\.exe)\s*$",RegexOptions.IgnoreCase);
            if(m.Success){
                string p=m.Groups[1].Value.Trim().Trim('"');
                if(!IsWindowsAppsPythonStub(p))found.Add(p);
            }
        }
        return DistinctPaths(found.ToArray());
    }

    internal static PythonEnv[] DiscoverPythons(ProbeEnv env,string[] scoopRoots,Func<string[]> pyLauncherOverride=null){
        var result=new List<PythonEnv>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool IsUnderProgramFiles(string p)=>!string.IsNullOrEmpty(env.Programs)&&
            p.StartsWith(env.Programs.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        void AddPy(string exe,string loc,string variant){
            if(!HasFile(exe)||IsWindowsAppsPythonStub(exe))return;
            string full;
            try{full=Path.GetFullPath(exe);}catch(Exception){return;}
            if(!seen.Add(full))return;
            bool useUser=variant!="venv"&&IsUnderProgramFiles(full);
            var label=PythonLabelFor(full,loc,variant);
            if(!Regex.IsMatch(label,@"^Python \d\.\d{1,2}$"))label=variant switch{
                "conda"=>"Conda","venv"=>"venv","uv"=>"uv tool","pipx"=>"pipx",_=>"Python"};
            // Keep the identity stable across discovery order changes without exposing a path.
            var tag=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full.ToUpperInvariant()));
            result.Add(new PythonEnv(full,label+" · "+Convert.ToHexString(tag,0,6),loc,variant,useUser));
        }

        // 1. Standard user & system Python39..316 installs
        foreach(int v in Enumerable.Range(9,8).Reverse()){
            AddPy(Combine(env.Local,"Programs","Python","Python3"+v,"python.exe"),"standard",null);
            AddPy(Combine(env.Programs,"Python3"+v,"python.exe"),"standard",null);
        }
        // 2. py -0p launcher (only when override supplied or PATH/SystemDir points to live launcher)
        if(pyLauncherOverride!=null){
            foreach(string p in pyLauncherOverride()??[])AddPy(p,"py-launcher",null);
        }else if(!string.IsNullOrEmpty(env.Var("PATH"))){
            foreach(string p in QueryPyLauncher(env))AddPy(p,"py-launcher",null);
        }
        // 3. PATH python.exe (strictly skipping WindowsApps stub)
        string pathVar=env.Env?.Invoke("PATH");
        if(!string.IsNullOrWhiteSpace(pathVar)){
            foreach(string rawDir in pathVar.Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                string dir=rawDir.Trim('"');
                if(IsRooted(dir))AddPy(Path.Combine(dir,"python.exe"),"path",null);
            }
        }
        // 4. Scoop
        foreach(string scoop in scoopRoots)
            AddPy(Path.Combine(scoop,@"apps\python\current\python.exe"),"scoop","scoop");
        // 5. Conda / Mamba / Micromamba
        foreach(string condaRoot in DistinctPaths(
            env.Var("CONDA_PREFIX"),
            Combine(env.Home,"miniconda3"),Combine(env.Home,"anaconda3"),
            Combine(env.Home,"miniforge3"),Combine(env.Home,"mambaforge"),
            Combine(env.Local,"miniconda3"),Combine(env.Local,"anaconda3"))){
            AddPy(Path.Combine(condaRoot,"python.exe"),"conda","conda");
            foreach(string subEnv in ChildDirs(Path.Combine(condaRoot,"envs"),12))
                AddPy(Path.Combine(subEnv,"python.exe"),"conda","conda");
        }
        foreach(var root in DistinctPaths(env.Var("UV_TOOL_DIR"),Combine(env.Roaming,@"uv\tools"),Combine(env.Home,@".local\share\uv\tools")))
            foreach(var dir in ChildDirs(root,32))AddPy(Path.Combine(dir,@"Scripts\python.exe"),"uv","uv");
        foreach(var root in DistinctPaths(env.Var("PIPX_HOME"),Combine(env.Home,"pipx"),Combine(env.Home,@".local\share\pipx")))
            foreach(var dir in ChildDirs(Path.Combine(root,"venvs"),32))AddPy(Path.Combine(dir,@"Scripts\python.exe"),"pipx","pipx");
        // 6. Virtual environments
        AddPy(Combine(env.Var("VIRTUAL_ENV"),@"Scripts\python.exe"),"venv","venv");
        AddPy(Combine(env.Home,@".venv\Scripts\python.exe"),"venv","venv");
        AddPy(Combine(env.Home,@"venv\Scripts\python.exe"),"venv","venv");
        foreach(string dir in ChildDirs(Combine(env.Home,".virtualenvs"),16))
            AddPy(Path.Combine(dir,@"Scripts\python.exe"),"venv","venv");
        return result.ToArray();
    }

    internal static ProbeResult[] Probe(ProbeEnv env=null){
        env??=ProbeEnv.Current();
        var list=new List<ProbeResult>(11);
        string[] scoopRoots=ScoopRoots(env);
        string voltaHome=env.Var("VOLTA_HOME")??Combine(env.Local,"Volta");
        var nodes=FindNodes(env,scoopRoots,voltaHome).ToArray();
        var (nodeExe,nodeDir,nodeLoc)=nodes.FirstOrDefault();
        var npm=NodeCandidates(env,nodes,voltaHome);
        list.Add(npm.Length>0
            ?new("npm",new("npm",npm[0].Exe,[npm[0].Cli],Nodes:npm),null,npm[0].Manager)
            :new("npm",null,nodeExe==null?"NotInstalled":"MissingNpmCli",nodeLoc));

        // Skills
        if(nodeExe==null)list.Add(new("Skills",null,"NotInstalled"));
        else{
            var skillCandidates=new List<string>{
                Combine(env.Roaming,@"npm\node_modules\skills\bin\cli.mjs"),
                Path.Combine(nodeDir,@"node_modules\skills\bin\cli.mjs"),
                Combine(voltaHome,@"tools\image\packages\skills\node_modules\skills\bin\cli.mjs")
            };
            foreach(string scoop in scoopRoots){
                skillCandidates.Add(Path.Combine(scoop,@"persist\nodejs\bin\node_modules\skills\bin\cli.mjs"));
                skillCandidates.Add(Path.Combine(scoop,@"persist\nodejs-lts\bin\node_modules\skills\bin\cli.mjs"));
            }
            string skills=skillCandidates.FirstOrDefault(HasFile);
            list.Add(skills!=null
                ?new("Skills",new("Skills",nodeExe,[skills]),null,nodeLoc)
                :new("Skills",null,"MissingSkills",nodeLoc));
        }

        // uv
        var uvCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("UV_INSTALL_DIR"),"uv.exe"),"uv-env"),
            (Combine(env.Var("UV_TOOL_BIN_DIR"),"uv.exe"),"uv-env"),
            (Combine(env.Home,@".local\bin\uv.exe"),"standard"),
            (Combine(env.Local,@"uv\uv.exe"),"standard"),
            (Combine(env.Var("CARGO_HOME"),@"bin\uv.exe"),"cargo-home"),
            (Combine(env.Home,@".cargo\bin\uv.exe"),"cargo-home")
        };
        foreach(string scoop in scoopRoots)uvCandidates.Add((Path.Combine(scoop,@"shims\uv.exe"),"scoop"));
        var uvHit=uvCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(uvHit.Path!=null?new("uv",new("uv",uvHit.Path,[]),null,uvHit.Loc):new("uv",null,"NotInstalled"));

        // pip (multi-Python environments + uv fast-path when installed)
        var pyEnvs=DiscoverPythons(env,scoopRoots);
        var primaryPy=pyEnvs.FirstOrDefault();
        string pyExe=primaryPy?.Exe,pyLoc=primaryPy?.Location,pyVar=primaryPy?.Variant;
        list.Add(primaryPy!=null
            ?new("pip",new("pip",pyExe,["-I","-m","pip","--disable-pip-version-check","--no-input"],pyVar,PythonEnvs:pyEnvs,UvExe:uvHit.Path),null,pyLoc)
            :new("pip",null,"NotInstalled"));

        // Chocolatey
        var chocoHit=new (string Path,string Loc)[]{
            (Combine(env.ProgramData,@"chocolatey\bin\choco.exe"),"standard"),
            (Combine(env.Var("ChocolateyInstall"),@"bin\choco.exe"),"chocolatey-env")
        }.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(chocoHit.Path!=null?new("Chocolatey",new("Chocolatey",chocoHit.Path,[]),null,chocoHit.Loc):new("Chocolatey",null,"NotInstalled"));

        // .NET
        var dotnetCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("DOTNET_ROOT"),"dotnet.exe"),"dotnet-root"),
            (Combine(env.Programs,@"dotnet\dotnet.exe"),"standard"),
            (Combine(env.Home,@".dotnet\dotnet.exe"),"standard")
        };
        foreach(string scoop in scoopRoots){
            dotnetCandidates.Add((Path.Combine(scoop,@"apps\dotnet-sdk\current\dotnet.exe"),"scoop"));
            dotnetCandidates.Add((Path.Combine(scoop,@"shims\dotnet.exe"),"scoop"));
        }
        var dotnetHit=dotnetCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(dotnetHit.Path==null)list.Add(new(".NET",null,"NotInstalled"));
        else if(!HasDir(Combine(env.Home,@".dotnet\tools")))list.Add(new(".NET",null,"NoGlobalTools",dotnetHit.Loc));
        else list.Add(new(".NET",new(".NET",dotnetHit.Path,[]),null,dotnetHit.Loc));

        // GitHub CLI
        var ghCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Programs,@"GitHub CLI\gh.exe"),"standard"),
            (Combine(env.Local,@"Programs\GitHub CLI\gh.exe"),"standard")
        };
        foreach(string scoop in scoopRoots)ghCandidates.Add((Path.Combine(scoop,@"shims\gh.exe"),"scoop"));
        var ghHit=ghCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(ghHit.Path==null)list.Add(new("GitHub CLI",null,"NotInstalled"));
        else if(!HasDir(Combine(env.Local,@"GitHub CLI\extensions")))list.Add(new("GitHub CLI",null,"NoExtensions",ghHit.Loc));
        else list.Add(new("GitHub CLI",new("GitHub CLI",ghHit.Path,[]),null,ghHit.Loc));

        // Scoop & PowerShell
        string ps=Combine(env.SystemDir,@"WindowsPowerShell\v1.0\powershell.exe");
        string scoopPs1=scoopRoots.SelectMany(r=>new[]{
            Path.Combine(r,@"apps\scoop\current\bin\scoop.ps1"),
            Path.Combine(r,@"shims\scoop.ps1")
        }).FirstOrDefault(HasFile);
        list.Add(HasFile(ps)&&scoopPs1!=null
            ?new("Scoop",new("Scoop",ps,["-NoLogo","-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",scoopPs1]),null,"scoop")
            :new("Scoop",null,"NotInstalled"));

        if(!HasFile(ps))list.Add(new("PowerShell",null,"NotInstalled"));
        else if(!HasDir(Combine(env.Documents,@"WindowsPowerShell\Modules")))list.Add(new("PowerShell",null,"NoUserModules","standard"));
        else list.Add(new("PowerShell",new("PowerShell",ps,["-NoLogo","-NoProfile","-NonInteractive","-Command"]),null,"standard"));

        // VS Code, Cursor & VSCodium (shared Electron CLI discovery)
        void ProbeEditor(string name,string exeName,params (string Dir,string Loc)[] dirs){
            Tool found=null;string foundLoc=null;
            foreach(var (dir,loc) in dirs){
                if(!IsRooted(dir))continue;
                string exe=Path.Combine(dir,exeName);
                if(!HasFile(exe))continue;
                var cli=ChildDirs(dir,32).Where(x=>Regex.IsMatch(Path.GetFileName(x),"^[a-f0-9]{10}$"))
                    .Prepend(dir).Select(x=>Path.Combine(x,@"resources\app\out\cli.js")).FirstOrDefault(HasFile);
                if(cli!=null){found=new(name,exe,[cli]);foundLoc=loc;break;}
            }
            list.Add(found!=null?new(name,found,null,foundLoc):new(name,null,"NotInstalled"));
        }
        ProbeEditor("VS Code","Code.exe",
            [
                (Combine(env.Local,@"Programs\Microsoft VS Code"),"standard"),
                (Combine(env.Programs,"Microsoft VS Code"),"standard"),
                ..scoopRoots.Select(s=>(Path.Combine(s,@"apps\vscode\current"),"scoop"))
            ]);
        ProbeEditor("VS Code Insiders","Code - Insiders.exe",
            (Combine(env.Local,@"Programs\Microsoft VS Code Insiders"),"standard"),
            (Combine(env.Programs,"Microsoft VS Code Insiders"),"standard"));
        ProbeEditor("Cursor","Cursor.exe",
            [
                (Combine(env.Local,@"Programs\cursor"),"standard"),
                (Combine(env.Programs,"cursor"),"standard"),
                ..scoopRoots.Select(s=>(Path.Combine(s,@"apps\cursor\current"),"scoop"))
            ]);
        ProbeEditor("VSCodium","VSCodium.exe",
            [
                (Combine(env.Local,@"Programs\VSCodium"),"standard"),
                (Combine(env.Programs,"VSCodium"),"standard"),
                ..scoopRoots.Select(s=>(Path.Combine(s,@"apps\vscodium\current"),"scoop"))
            ]);
        ProbeEditor("Windsurf","Windsurf.exe",
            [
                (Combine(env.Local,@"Programs\Windsurf"),"standard"),
                (Combine(env.Programs,"Windsurf"),"standard"),
                ..scoopRoots.Select(s=>(Path.Combine(s,@"apps\windsurf\current"),"scoop"))
            ]);

        // PowerShell 7 (pwsh.exe)
        var pwshCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Programs,@"PowerShell\7\pwsh.exe"),"standard"),
            (Combine(env.Local,@"Microsoft\WindowsApps\pwsh.exe"),"standard"),
            (Combine(env.Home,@".dotnet\tools\pwsh.exe"),"dotnet-root")
        };
        foreach(string scoop in scoopRoots){
            pwshCandidates.Add((Path.Combine(scoop,@"apps\pwsh\current\pwsh.exe"),"scoop"));
            pwshCandidates.Add((Path.Combine(scoop,@"shims\pwsh.exe"),"scoop"));
        }
        var pwshHit=pwshCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(pwshHit.Path==null)list.Add(new("PowerShell 7",null,"NotInstalled"));
        else if(!HasDir(Combine(env.Documents,@"PowerShell\Modules")))list.Add(new("PowerShell 7",null,"NoUserModules",pwshHit.Loc));
        else list.Add(new("PowerShell 7",new("PowerShell 7",pwshHit.Path,["-NoLogo","-NoProfile","-NonInteractive","-Command"]),null,pwshHit.Loc));

        // Bun
        var bunCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("BUN_INSTALL"),@"bin\bun.exe"),"bun-install"),
            (Combine(env.Home,@".bun\bin\bun.exe"),"standard")
        };
        foreach(string scoop in scoopRoots){
            bunCandidates.Add((Path.Combine(scoop,@"apps\bun\current\bun.exe"),"scoop"));
            bunCandidates.Add((Path.Combine(scoop,@"shims\bun.exe"),"scoop"));
        }
        var bunHit=bunCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(bunHit.Path==null)list.Add(new("Bun",null,"NotInstalled"));
        else{
            string bunGlobal=new[]{
                Combine(env.Var("BUN_INSTALL"),@"install\global\package.json"),
                Combine(env.Home,@".bun\install\global\package.json")
            }.FirstOrDefault(HasFile);
            list.Add(bunGlobal!=null
                ?new("Bun",new("Bun",bunHit.Path,[]),null,bunHit.Loc)
                :new("Bun",null,"NoGlobalPackages",bunHit.Loc));
        }

        // Composer (direct php.exe + composer.phar, no .bat wrapper)
        var phpCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("PHP_HOME"),"php.exe"),"php-home"),
            (Combine(env.Programs,@"PHP\php.exe"),"standard"),
            (Combine(env.Local,@"Programs\PHP\php.exe"),"standard")
        };
        foreach(string scoop in scoopRoots){
            phpCandidates.Add((Path.Combine(scoop,@"apps\php\current\php.exe"),"scoop"));
            phpCandidates.Add((Path.Combine(scoop,@"shims\php.exe"),"scoop"));
        }
        var phpHit=phpCandidates.FirstOrDefault(c=>HasFile(c.Path));
        var pharCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("COMPOSER_HOME"),"composer.phar"),"composer-home"),
            (Combine(env.ProgramData,@"ComposerSetup\bin\composer.phar"),"standard"),
            (Combine(env.Roaming,@"Composer\composer.phar"),"standard")
        };
        foreach(string scoop in scoopRoots)
            pharCandidates.Add((Path.Combine(scoop,@"apps\composer\current\composer.phar"),"scoop"));
        var pharHit=pharCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(phpHit.Path==null||pharHit.Path==null)list.Add(new("Composer",null,"NotInstalled"));
        else{
            string compGlobal=new[]{
                Combine(env.Var("COMPOSER_HOME"),"composer.json"),
                Combine(env.Roaming,@"Composer\composer.json")
            }.FirstOrDefault(HasFile);
            string compLoc=pharHit.Loc!="standard"?pharHit.Loc:phpHit.Loc;
            list.Add(compGlobal!=null
                ?new("Composer",new("Composer",phpHit.Path,[pharHit.Path]),null,compLoc)
                :new("Composer",null,"NoGlobalPackages",compLoc));
        }

        // Cargo
        string[] cargoBins=CargoBins(env);
        string cargoExe=null,cargoLoc=null;
        foreach(string bin in cargoBins){
            string candidate=Path.Combine(bin,"cargo.exe");
            if(HasFile(candidate)){
                cargoExe=candidate;
                cargoLoc=scoopRoots.Any(r=>bin.StartsWith(r,StringComparison.OrdinalIgnoreCase))?"scoop":"cargo-home";
                break;
            }
        }
        if(cargoExe==null)list.Add(new("Cargo",null,"NotInstalled"));
        else{
            string updater=cargoBins.Select(b=>Path.Combine(b,"cargo-install-update.exe")).FirstOrDefault(HasFile);
            if(updater!=null)
                list.Add(new("Cargo",new("Cargo",cargoExe,[],"updater",Path.GetDirectoryName(updater)),null,cargoLoc));
            else
                list.Add(new("Cargo",new("Cargo",cargoExe,[],"on-demand"),"CargoOnDemand",cargoLoc));
        }

        // pnpm
        var pnpmExeCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("PNPM_HOME"),"pnpm.exe"),"pnpm-home"),
            (Combine(env.Local,@"pnpm\pnpm.exe"),"standard"),
            (Combine(env.Roaming,@"npm\pnpm.exe"),"standard"),
            (Combine(voltaHome,@"bin\pnpm.exe"),"volta")
        };
        foreach(string scoop in scoopRoots){
            pnpmExeCandidates.Add((Path.Combine(scoop,@"shims\pnpm.exe"),"scoop"));
            pnpmExeCandidates.Add((Path.Combine(scoop,@"apps\pnpm\current\pnpm.exe"),"scoop"));
        }
        var pnpmHit=pnpmExeCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(pnpmHit.Path!=null)list.Add(new("pnpm",new("pnpm",pnpmHit.Path,[]),null,pnpmHit.Loc));
        else if(nodeExe!=null){
            string pnpmCjs=new[]{
                Combine(env.Roaming,@"npm\node_modules\pnpm\bin\pnpm.cjs"),
                Path.Combine(nodeDir,@"node_modules\pnpm\bin\pnpm.cjs")
            }.FirstOrDefault(HasFile);
            list.Add(pnpmCjs!=null
                ?new("pnpm",new("pnpm",nodeExe,[pnpmCjs]),null,nodeLoc)
                :new("pnpm",null,"NotInstalled"));
        }else list.Add(new("pnpm",null,"NotInstalled"));

        // pipx
        var pipxCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("PIPX_BIN_DIR"),"pipx.exe"),"standard"),
            (Combine(env.Home,@".local\bin\pipx.exe"),"standard"),
            (Combine(env.Var("CARGO_HOME"),@"bin\pipx.exe"),"cargo-home")
        };
        foreach(string scoop in scoopRoots){
            pipxCandidates.Add((Path.Combine(scoop,@"shims\pipx.exe"),"scoop"));
            pipxCandidates.Add((Path.Combine(scoop,@"apps\pipx\current\pipx.exe"),"scoop"));
        }
        if(pyExe!=null){
            string pyDir=Path.GetDirectoryName(pyExe);
            pipxCandidates.Add((Combine(pyDir,@"Scripts\pipx.exe"),pyLoc));
            pipxCandidates.Add((Combine(pyDir,"pipx.exe"),pyLoc));
        }
        foreach(int v in Enumerable.Range(9,8).Reverse()){
            pipxCandidates.Add((Combine(env.Local,"Programs","Python","Python3"+v,@"Scripts\pipx.exe"),"standard"));
            pipxCandidates.Add((Combine(env.Roaming,"Python","Python3"+v,@"Scripts\pipx.exe"),"standard"));
        }
        var pipxHit=pipxCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(pipxHit.Path!=null?new("pipx",new("pipx",pipxHit.Path,[]),null,pipxHit.Loc):new("pipx",null,"NotInstalled"));

        // Conda / Mamba / Micromamba
        var condaCandidates=new List<(string Path,string Loc)>();
        foreach(string cr in DistinctPaths(env.Var("CONDA_PREFIX"),Combine(env.Home,"miniconda3"),Combine(env.Home,"anaconda3"),
            Combine(env.Home,"miniforge3"),Combine(env.Home,"mambaforge"),Combine(env.Local,"miniconda3"),Combine(env.Local,"anaconda3"))){
            condaCandidates.Add((Path.Combine(cr,@"Scripts\conda.exe"),"conda"));
            condaCandidates.Add((Path.Combine(cr,@"condabin\conda.exe"),"conda"));
            condaCandidates.Add((Path.Combine(cr,@"Library\bin\mamba.exe"),"conda"));
        }
        foreach(string scoop in scoopRoots){
            condaCandidates.Add((Path.Combine(scoop,@"shims\micromamba.exe"),"scoop"));
            condaCandidates.Add((Path.Combine(scoop,@"shims\conda.exe"),"scoop"));
        }
        var condaHit=condaCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(condaHit.Path!=null?new("conda",new("conda",condaHit.Path,[]),null,condaHit.Loc):new("conda",null,"NotInstalled"));

        // Poetry
        var poetryCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Roaming,@"Python\Scripts\poetry.exe"),"standard"),
            (Combine(env.Home,@".local\bin\poetry.exe"),"standard"),
            (Combine(env.Var("POETRY_HOME"),@"bin\poetry.exe"),"poetry-home")
        };
        foreach(string scoop in scoopRoots)poetryCandidates.Add((Path.Combine(scoop,@"shims\poetry.exe"),"scoop"));
        var poetryHit=poetryCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(poetryHit.Path!=null?new("Poetry",new("Poetry",poetryHit.Path,[]),null,poetryHit.Loc):new("Poetry",null,"NotInstalled"));

        // Yarn global (direct node + yarn.js, no .cmd wrapper)
        if(nodeExe==null)list.Add(new("Yarn",null,"NotInstalled"));
        else{
            string yarnJs=new[]{
                Combine(env.Roaming,@"npm\node_modules\yarn\bin\yarn.js"),
                Combine(env.Programs,@"Yarn\bin\yarn.js"),
                Path.Combine(nodeDir,@"node_modules\yarn\bin\yarn.js")
            }.Concat(scoopRoots.Select(s=>Path.Combine(s,@"apps\yarn\current\bin\yarn.js"))).FirstOrDefault(HasFile);
            list.Add(yarnJs!=null?new("Yarn",new("Yarn",nodeExe,[yarnJs]),null,nodeLoc):new("Yarn",null,"NotInstalled"));
        }

        // Deno
        var denoCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("DENO_INSTALL"),@"bin\deno.exe"),"deno-install"),
            (Combine(env.Home,@".deno\bin\deno.exe"),"standard")
        };
        foreach(string scoop in scoopRoots)denoCandidates.Add((Path.Combine(scoop,@"shims\deno.exe"),"scoop"));
        var denoHit=denoCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(denoHit.Path!=null?new("Deno",new("Deno",denoHit.Path,[]),null,denoHit.Loc):new("Deno",null,"NotInstalled"));

        // rustup
        string rustupExe=cargoBins.Select(b=>Path.Combine(b,"rustup.exe")).FirstOrDefault(HasFile);
        list.Add(rustupExe!=null?new("rustup",new("rustup",rustupExe,[]),null,"cargo-home"):new("rustup",null,"NotInstalled"));

        // Go (global tools in GOPATH/bin or ~/go/bin)
        var goCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("GOROOT"),@"bin\go.exe"),"goroot"),
            (Combine(env.Programs,@"Go\bin\go.exe"),"standard")
        };
        foreach(string scoop in scoopRoots)goCandidates.Add((Path.Combine(scoop,@"apps\go\current\bin\go.exe"),"scoop"));
        var goHit=goCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(goHit.Path==null)list.Add(new("Go",null,"NotInstalled"));
        else{
            string goBin=new[]{Combine(env.Var("GOPATH"),"bin"),Combine(env.Home,@"go\bin")}.FirstOrDefault(HasDir);
            list.Add(goBin!=null?new("Go",new("Go",goHit.Path,[],ExtraPath:goBin),null,goHit.Loc):new("Go",null,"NoGlobalTools",goHit.Loc));
        }

        // vcpkg
        var vcpkgCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("VCPKG_ROOT"),"vcpkg.exe"),"vcpkg-root"),
            (Combine(env.Home,@"vcpkg\vcpkg.exe"),"standard")
        };
        foreach(string scoop in scoopRoots)vcpkgCandidates.Add((Path.Combine(scoop,@"shims\vcpkg.exe"),"scoop"));
        var vcpkgHit=vcpkgCandidates.FirstOrDefault(c=>HasFile(c.Path));
        list.Add(vcpkgHit.Path!=null?new("vcpkg",new("vcpkg",vcpkgHit.Path,[]),null,vcpkgHit.Loc):new("vcpkg",null,"NotInstalled"));

        // RubyGems (direct ruby.exe + gem script, no .cmd wrapper)
        var rubyCandidates=new List<(string Path,string Loc)>{
            (Combine(env.Var("RUBY_HOME"),@"bin\ruby.exe"),"ruby-home")
        };
        foreach(string scoop in scoopRoots)rubyCandidates.Add((Path.Combine(scoop,@"apps\ruby\current\bin\ruby.exe"),"scoop"));
        var rubyHit=rubyCandidates.FirstOrDefault(c=>HasFile(c.Path));
        if(rubyHit.Path==null)list.Add(new("RubyGems",null,"NotInstalled"));
        else{
            string gemScript=Path.Combine(Path.GetDirectoryName(rubyHit.Path),"gem");
            list.Add(HasFile(gemScript)?new("RubyGems",new("RubyGems",rubyHit.Path,[gemScript]),null,rubyHit.Loc):new("RubyGems",null,"NotInstalled"));
        }

        return list.ToArray();
    }

    internal static IEnumerable<Tool> Detect(ProbeEnv env=null)=>Probe(env).Where(x=>x.Tool!=null).Select(x=>x.Tool);
}
