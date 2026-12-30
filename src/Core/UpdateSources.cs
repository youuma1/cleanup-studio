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
internal static class UpdateSources {
    internal sealed record PythonEnv(string Exe,string Label,string Location,string Variant,bool UseUserFlag);
    internal sealed record Tool(string Name,string Exe,string[] Prefix,string Variant=null,string ExtraPath=null,PythonEnv[] PythonEnvs=null,string UvExe=null);
    internal sealed record ProbeResult(string Name,Tool Tool,string Reason=null,string Location=null):IUpdateProvider {
        public WinGetOutput Query(CancellationToken token)=>Invoke(Tool,token);
    }
    internal sealed record Report(string Name,Package[] Rows,string Error=null,string Reason=null,long ElapsedMs=0,int ExitCode=0,bool TimedOut=false,bool Truncated=false,string SafeError=null,string[] Environments=null);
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

    static (string Exe,string Dir,string Location) FindNode(ProbeEnv env,string[] scoopRoots,string voltaHome){
        var candidates=new List<(string Dir,string Location)>();
        void AddDir(string dir,string loc){if(IsRooted(dir))candidates.Add((dir,loc));}
        AddDir(Combine(env.Programs,"nodejs"),"standard");
        AddDir(env.Var("NVM_SYMLINK"),"nvm");
        AddDir(env.Var("FNM_MULTISHELL_PATH"),"fnm");
        foreach(string fnmRoot in DistinctPaths(env.Var("FNM_DIR"),Combine(env.Roaming,"fnm"),Combine(env.Local,"fnm"))){
            AddDir(Path.Combine(fnmRoot,@"aliases\default\installation"),"fnm");
            foreach(string ver in ChildDirs(Path.Combine(fnmRoot,"node-versions"),16,versionSort:true))
                AddDir(Path.Combine(ver,"installation"),"fnm");
        }
        foreach(string nvmRoot in DistinctPaths(env.Var("NVM_HOME"),Combine(env.Roaming,"nvm"),Combine(env.Local,"nvm")))
            foreach(string ver in ChildDirs(nvmRoot,16,versionSort:true))
                if(ParseDirVersion(ver)!=null)AddDir(ver,"nvm");
        if(IsRooted(voltaHome)){
            foreach(string ver in ChildDirs(Path.Combine(voltaHome,@"tools\image\node"),16,versionSort:true))
                AddDir(ver,"volta");
            AddDir(Path.Combine(voltaHome,"bin"),"volta");
        }
        foreach(string scoop in scoopRoots){
            AddDir(Path.Combine(scoop,@"apps\nodejs\current"),"scoop");
            AddDir(Path.Combine(scoop,@"apps\nodejs-lts\current"),"scoop");
            AddDir(Path.Combine(scoop,"shims"),"scoop");
        }
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (dir,loc) in candidates){
            if(!seen.Add(dir))continue;
            string exe=Path.Combine(dir,"node.exe");
            if(HasFile(exe))return (exe,dir,loc);
        }
        return (null,null,null);
    }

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
        var (nodeExe,nodeDir,nodeLoc)=FindNode(env,scoopRoots,voltaHome);

        // npm
        if(nodeExe==null)list.Add(new("npm",null,"NotInstalled"));
        else{
            var npmCandidates=new List<string>{
                Path.Combine(nodeDir,@"node_modules\npm\bin\npm-cli.js"),
                Combine(env.Roaming,@"npm\node_modules\npm\bin\npm-cli.js")
            };
            if(nodeLoc=="volta"&&IsRooted(voltaHome))
                foreach(string ver in ChildDirs(Path.Combine(voltaHome,@"tools\image\npm"),8,versionSort:true))
                    npmCandidates.Add(Path.Combine(ver,@"bin\npm-cli.js"));
            foreach(string scoop in scoopRoots){
                npmCandidates.Add(Path.Combine(scoop,@"apps\nodejs\current\node_modules\npm\bin\npm-cli.js"));
                npmCandidates.Add(Path.Combine(scoop,@"apps\nodejs-lts\current\node_modules\npm\bin\npm-cli.js"));
            }
            string npmCli=npmCandidates.FirstOrDefault(HasFile);
            list.Add(npmCli!=null
                ?new("npm",new("npm",nodeExe,[npmCli]),null,nodeLoc)
                :new("npm",null,"MissingNpmCli",nodeLoc));
        }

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

    static readonly JsonDocumentOptions InventoryJson=new(){AllowDuplicateProperties=false};
    static string StripJsonNoise(string raw,bool expectArray){
        if(string.IsNullOrWhiteSpace(raw))return raw;
        string t=WinGet.Escape.Replace(raw,"").TrimStart('\uFEFF').Trim();
        char open=expectArray?'[':'{',close=expectArray?']':'}';
        int start=-1;
        for(int i=0;i<t.Length;i++){
            if(t[i]!=open)continue;
            if(expectArray){
                int j=i+1;
                while(j<t.Length&&char.IsWhiteSpace(t[j]))j++;
                // Real JSON array of objects or empty array: "[{...}]" or "[]", never "[notice] ...".
                if(j<t.Length&&t[j] is '{' or ']') {start=i;break;}
            }else{
                start=i;break;
            }
        }
        int end=t.LastIndexOf(close);
        if(start==0&&end==t.Length-1)return t;
        if(start>=0&&end>start){
            string prefix=t[..start].Trim();
            if(prefix.Length==0||prefix.Contains("warning",StringComparison.OrdinalIgnoreCase)||
               prefix.Contains("notice",StringComparison.OrdinalIgnoreCase)||
               prefix.Contains("warn",StringComparison.OrdinalIgnoreCase)||
               prefix.Contains("deprecat",StringComparison.OrdinalIgnoreCase))
                return t[start..(end+1)];
        }
        return t;
    }
    internal static Report Parse(string name,WinGetOutput result,bool cargoOnDemand=false){
        if(result.TimedOut)return new(name,[],"TimedOut");
        if(result.Truncated||result.ExitCode!=0&&!(result.ExitCode==1&&name is "npm" or "pnpm" or "Skills")&&!(result.ExitCode==2&&name=="Chocolatey"))
            return new(name,[],"Failed");
        var rows=new Dictionary<string,Package>(StringComparer.OrdinalIgnoreCase);
        var conflicts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool incomplete=false;
        bool onDemand=name is "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf" or ".NET" or "GitHub CLI" or "PowerShell" or "PowerShell 7" or "pipx" or "Bun" or "Yarn" or "Deno" or "conda" or "Poetry" or "Go" or "vcpkg"||(name=="Cargo"&&cargoOnDemand);
        void Add(string id,string current,string target="",bool pinned=false,string envLabel=null){
            if(!Valid(name,id)||!VersionToken(current)||!(onDemand&&target=="")&&!VersionToken(target)){incomplete=true;return;}
            string rowKey=name=="pip"?(envLabel??"")+"|"+NormalizePipName(id):(envLabel??"")+"|"+id;
            if(conflicts.Contains(rowKey))return;
            if(rows.TryGetValue(rowKey,out var old)&&(old.Installed!=current||old.Available!=target||old.Pinned!=pinned)){
                conflicts.Add(rowKey);rows.Remove(rowKey);incomplete=true;return;
            }
            rows[rowKey]=new Package{
                Manager=name,Source=name,Id=id,Name=id,Installed=current,Available=target,Pinned=pinned,
                Environment=envLabel,
                RiskTag=UpdateAdvisor.IsRiskyMlSdkPackage(name,id)?"ml-sdk":null
            };
        }
        var output=WinGet.Escape.Replace(result.Output??"","").TrimStart('\uFEFF');
        if(output.Contains('\uFFFD'))incomplete=true;
        static string Read(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        if(name=="Cargo"&&cargoOnDemand){
            foreach(string rawLine in output.Split('\n')){
                if(string.IsNullOrWhiteSpace(rawLine))continue;
                if(char.IsWhiteSpace(rawLine[0]))continue;
                string line=rawLine.Trim();
                var m=Regex.Match(line,@"^(\S+)\s+v(\S+)(?:\s+\(.+\))?:$");
                if(!m.Success){incomplete=true;continue;}
                if(line.Contains(" (",StringComparison.Ordinal))continue;
                Add(m.Groups[1].Value,m.Groups[2].Value,"");
            }
        }else if(name=="Cargo"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                if(line.StartsWith("Updating ",StringComparison.OrdinalIgnoreCase)||
                   line.StartsWith("No packages ",StringComparison.OrdinalIgnoreCase)||
                   line.StartsWith("All packages ",StringComparison.OrdinalIgnoreCase)||
                   Regex.IsMatch(line,@"^Package\s+Installed\s+Latest\s+Needs\s+update$",RegexOptions.IgnoreCase))continue;
                var m=Regex.Match(line,@"^(\S+)\s+(\S+)\s+(\S+)\s+(Yes|No)$",RegexOptions.IgnoreCase);
                if(!m.Success){incomplete=true;continue;}
                if(string.Equals(m.Groups[4].Value,"No",StringComparison.OrdinalIgnoreCase))continue;
                Add(m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Value);
            }
        }else if(name=="Bun"){
            foreach(string rawLine in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                if(rawLine.Contains("node_modules",StringComparison.OrdinalIgnoreCase))continue;
                var m=Regex.Match(rawLine,@"(?:^|\s)((?:@[a-zA-Z0-9][a-zA-Z0-9._-]*/)?[a-zA-Z0-9][a-zA-Z0-9._-]*)@([0-9a-zA-Z][0-9a-zA-Z.+_-]{0,95})$");
                if(!m.Success){
                    if(rawLine.Contains('@',StringComparison.Ordinal))incomplete=true;
                    continue;
                }
                Add(m.Groups[1].Value,m.Groups[2].Value,"");
            }
        }else if(name=="rustup"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                var m=Regex.Match(line,@"^(\S+)\s+-\s+Update available\s*:\s*([0-9][0-9a-zA-Z.+-]*)(?:\s+\([^)]*\))?\s*->\s*([0-9][0-9a-zA-Z.+-]*)",RegexOptions.IgnoreCase);
                if(m.Success)Add(m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Value);
            }
        }else if(name=="RubyGems"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                var m=Regex.Match(line,@"^(\S+)\s+\(([^\s,)]+)\s*<\s*([^\s)]+)\)");
                if(m.Success)Add(m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Value);
            }
        }else if(name=="Yarn"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                var m=Regex.Match(line,@"info\s+""((?:@[a-zA-Z0-9][a-zA-Z0-9._-]*/)?[a-zA-Z0-9][a-zA-Z0-9._-]*)@([0-9a-zA-Z][0-9a-zA-Z.+_-]{0,95})""");
                if(m.Success)Add(m.Groups[1].Value,m.Groups[2].Value,"");
            }
        }else if(name=="Deno"){
            var m=Regex.Match(output,@"deno\s+([0-9][0-9a-zA-Z.+_-]*)",RegexOptions.IgnoreCase);
            if(m.Success)Add("deno",m.Groups[1].Value,"");
        }else if(name=="Poetry"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                var m=Regex.Match(line,@"^\s*•\s+([a-zA-Z0-9][a-zA-Z0-9._-]*)\s+\(([0-9][0-9a-zA-Z.+_-]*)\)");
                if(m.Success)Add(m.Groups[1].Value,m.Groups[2].Value,"");
            }
        }else if(name=="vcpkg"){
            foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
                var m=Regex.Match(line,@"^([a-zA-Z0-9][a-zA-Z0-9._:-]*)\s+([0-9][0-9a-zA-Z.+_-]*)");
                if(m.Success)Add(m.Groups[1].Value,m.Groups[2].Value,"");
            }
        }else if(name is "npm" or "pnpm" or "pip" or "conda" or "pipx" or "Skills" or "PowerShell" or "PowerShell 7" or "Composer"){
            if(name is "pnpm" or "Composer" or "conda"&&result.ExitCode==0&&string.IsNullOrWhiteSpace(output))return new(name,[]);
            string jsonBody=name is "pip" or "conda"?StripJsonNoise(output,expectArray:true):name is "npm" or "pnpm"?StripJsonNoise(output,expectArray:false):output;
            using var doc=JsonDocument.Parse(jsonBody,InventoryJson);
            if(name is "npm" or "pnpm"){
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)return new(name,[],"Failed");
                if(doc.RootElement.TryGetProperty("error",out var err)&&(err.ValueKind!=JsonValueKind.Object||!err.TryGetProperty("current",out _)))return new(name,[],"Failed");
                foreach(var prop in doc.RootElement.EnumerateObject())
                    Add(prop.Name,Read(prop.Value,"current"),Read(prop.Value,"wanted"));
            }else if(name=="Composer"){
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)return new(name,[],"Failed");
                if(!doc.RootElement.TryGetProperty("installed",out var installed))return new(name,[]);
                if(installed.ValueKind!=JsonValueKind.Array)return new(name,[],"Failed");
                foreach(var entry in installed.EnumerateArray()){
                    if(entry.ValueKind!=JsonValueKind.Object){incomplete=true;continue;}
                    Add(Read(entry,"name"),Read(entry,"version"),Read(entry,"latest"));
                }
            }else if(name=="pipx"){
                if(doc.RootElement.ValueKind!=JsonValueKind.Object||!doc.RootElement.TryGetProperty("venvs",out var venvs)||venvs.ValueKind!=JsonValueKind.Object)
                    return new(name,[],"Failed");
                foreach(var prop in venvs.EnumerateObject()){
                    if(prop.Value.ValueKind!=JsonValueKind.Object||!prop.Value.TryGetProperty("metadata",out var meta)||
                       meta.ValueKind!=JsonValueKind.Object||!meta.TryGetProperty("main_package",out var pkg)||pkg.ValueKind!=JsonValueKind.Object){
                        incomplete=true;continue;
                    }
                    Add(prop.Name,Read(pkg,"package_version"),"");
                }
            }else{
                if(doc.RootElement.ValueKind!=JsonValueKind.Array)return new(name,[],"Failed");
                foreach(var entry in doc.RootElement.EnumerateArray()){
                    if(entry.ValueKind!=JsonValueKind.Object){incomplete=true;continue;}
                    string id=Read(entry,"name");
                    if(name=="Skills"){
                        var state=Read(entry,"status");
                        if(state=="up_to_date")continue;
                        if(state!="outdated"||Read(entry,"scope")!="global"||!entry.TryGetProperty("modified",out var modified)||modified.ValueKind!=JsonValueKind.False){incomplete=true;continue;}
                        Add(id,Read(entry,"hash"),Read(entry,"latestHash"));
                    }else Add(id,Read(entry,"version"),name=="pip"?Read(entry,"latest_version"):"");
                }
            }
        }else foreach(string line in output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            if(name=="Chocolatey"){
                var cols=line.Split('|');
                if(cols.Length!=4||!bool.TryParse(cols[3],out bool pin)){incomplete=true;continue;}
                Add(cols[0],cols[1],cols[2],pin);continue;
            }
            if(name=="uv"&&line.StartsWith("- ",StringComparison.Ordinal))continue;
            if(name is ".NET" or "Scoop"&&(line.StartsWith("--",StringComparison.Ordinal)||line.StartsWith("Name ",StringComparison.Ordinal)))continue;
            if(name=="Scoop"&&(line.StartsWith("Scoop is ",StringComparison.OrdinalIgnoreCase)||
                line.StartsWith("Everything is ok",StringComparison.OrdinalIgnoreCase)||
                line.StartsWith("Updates are available",StringComparison.OrdinalIgnoreCase)||
                line.StartsWith("WARN ",StringComparison.OrdinalIgnoreCase)||
                line.StartsWith("These app manifests",StringComparison.OrdinalIgnoreCase)))continue;
            var match=Regex.Match(line,name switch{
                "uv"=>@"^(\S+) v(\S+) \[latest: ([^\]]+)\]$",
                "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "Windsurf"=>@"^([^@]+)@(\S+)$",
                "GitHub CLI"=>@"^gh\s+\S+\s+(\S+/gh-\S+)\s+(\S+)",
                "Scoop"=>@"^(\S+)\s+(v?\d\S*)\s+(v?\d\S*)(.*)$",
                _=>@"^(\S+)\s+([0-9]\S+)\s+.+$"});
            if(!match.Success){
                if(name!=".NET"||!line.Contains("  ",StringComparison.Ordinal))incomplete=true;
                continue;
            }
            Add(match.Groups[1].Value,match.Groups[2].Value,match.Groups[3].Value,name=="Scoop"&&!string.IsNullOrWhiteSpace(match.Groups[4].Value));
        }
        return new(name,rows.Values.Where(x=>!StringComparer.OrdinalIgnoreCase.Equals(x.Installed,x.Available)).ToArray(),incomplete?"Partial":null);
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
        TimeSpan scanTimeout=TimeSpan.FromSeconds(45);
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

    internal static Tool ForEnvironment(Tool tool,Package row){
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
            var res=Invoke(ForEnvironment(tool,row),token,query:["check"]);
            if(res.TimedOut||res.ExitCode==0)return null;
            string clean=SupportDiagnostics.MaskPaths(WinGet.Escape.Replace((res.Output+"\n"+res.Error).Trim(),""));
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
        var tool=ForEnvironment(Detect().First(t=>t.Name==row.Manager),row);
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
