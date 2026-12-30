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
    internal sealed record Tool(string Name,string Exe,string[] Prefix,string Variant=null,string ExtraPath=null);
    internal sealed record ProbeResult(string Name,Tool Tool,string Reason=null,string Location=null);
    internal sealed record Report(string Name,Package[] Rows,string Error=null,string Reason=null);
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

    static (string Exe,string Location,string Variant) FindPython(ProbeEnv env,string[] scoopRoots){
        foreach(int v in Enumerable.Range(9,8).Reverse()){
            string userPy=Combine(env.Local,"Programs","Python","Python3"+v,"python.exe");
            if(HasFile(userPy))return (userPy,"standard",null);
            string sysPy=Combine(env.Programs,"Python3"+v,"python.exe");
            if(HasFile(sysPy))return (sysPy,"standard",null);
        }
        foreach(string scoop in scoopRoots){
            string scoopPy=Path.Combine(scoop,@"apps\python\current\python.exe");
            if(HasFile(scoopPy))return (scoopPy,"scoop","scoop");
        }
        var venvs=new List<string>();
        string activeVenv=Combine(env.Var("VIRTUAL_ENV"),@"Scripts\python.exe");
        if(activeVenv!=null)venvs.Add(activeVenv);
        string condaPy=Combine(env.Var("CONDA_PREFIX"),"python.exe");
        if(condaPy!=null)venvs.Add(condaPy);
        string dotVenv=Combine(env.Home,@".venv\Scripts\python.exe");
        if(dotVenv!=null)venvs.Add(dotVenv);
        string homeVenv=Combine(env.Home,@"venv\Scripts\python.exe");
        if(homeVenv!=null)venvs.Add(homeVenv);
        foreach(string dir in ChildDirs(Combine(env.Home,".virtualenvs"),16))
            venvs.Add(Path.Combine(dir,@"Scripts\python.exe"));
        foreach(string py in DistinctPaths(venvs.ToArray()))
            if(HasFile(py))return (py,"venv","venv");
        return (null,null,null);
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

        // pip
        var (pyExe,pyLoc,pyVar)=FindPython(env,scoopRoots);
        list.Add(pyExe!=null
            ?new("pip",new("pip",pyExe,["-I","-m","pip","--disable-pip-version-check","--no-input"],pyVar),null,pyLoc)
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

        return list.ToArray();
    }

    internal static IEnumerable<Tool> Detect(ProbeEnv env=null)=>Probe(env).Where(x=>x.Tool!=null).Select(x=>x.Tool);

    static bool Valid(string name,string id)=>id!=null&&id.Length<=180&&!id.Contains("..",StringComparison.Ordinal)
        &&Regex.IsMatch(id,name switch{
            "npm" or "pnpm" or "Bun"=>@"\A(?:@[a-zA-Z0-9][a-zA-Z0-9._-]*/)?[a-zA-Z0-9][a-zA-Z0-9._-]*\z",
            "Composer"=>@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*/[a-zA-Z0-9][a-zA-Z0-9._-]*\z",
            "GitHub CLI"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*/gh-[a-zA-Z0-9._-]+\z",
            "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*\.[a-zA-Z0-9._-]+\z",
            _=>@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*\z"});
    static bool VersionToken(string v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9a-zA-Z][0-9a-zA-Z.+_-]{0,95}\z");
    internal static string[] Arguments(string name,Package row=null,bool onDemand=false){
        bool scan=row==null;
        string id=row?.Id,version=row?.Available;
        if(!scan&&(name is "npm" or "pnpm" or "pip" or "Chocolatey" or "Composer"&&string.IsNullOrEmpty(version)||!Valid(name,id)||row.Pinned||row.Manager!=name||!string.IsNullOrEmpty(version)&&!VersionToken(version)))throw new InvalidOperationException();
        return name switch{
            "npm"=>scan?["outdated","--global","--json","--fetch-retries=0"]:["install","--global",id+"@"+version,"--no-audit","--no-fund"],
            "pnpm"=>scan?["outdated","--global","--format","json"]:["add","--global",id+"@"+version],
            "Bun"=>scan?["pm","ls","--global"]:["update","--global",id],
            "Composer"=>scan?["global","outdated","--format=json","--direct","--no-interaction","--no-ansi"]:["global","require",id+":"+version,"--no-interaction","--no-ansi"],
            "pip"=>scan?["list","--user","--outdated","--format=json","--only-binary=:all:"]:["install","--user","--upgrade","--only-binary=:all:",id+"=="+version],
            "pipx"=>scan?["list","--json"]:["upgrade",id],
            "uv"=>scan?["tool","list","--outdated","--color","never"]:["tool","upgrade",id],
            "Chocolatey"=>scan?["outdated","--limit-output","--no-color"]:["upgrade",id,"--version="+version,"--yes","--no-progress"],
            "Skills"=>scan?["check","-g","--json"]:["update",id,"-g","-y","--json"],
            ".NET"=>scan?["tool","list","--global"]:["tool","update","--global",id],
            "GitHub CLI"=>scan?["extension","list"]:["extension","upgrade",id],
            "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium"=>scan?["--list-extensions","--show-versions"]:["--install-extension",id,"--force"],
            "Scoop"=>scan?["status"]:["update",id],
            "Cargo"=>scan?(onDemand?["install","--list"]:["install-update","--list"]):(string.IsNullOrEmpty(version)?["install",id]:["install-update",id]),
            "PowerShell"=>scan?["$ErrorActionPreference='Stop'; $p=[Environment]::GetFolderPath('MyDocuments')+'\\WindowsPowerShell\\Modules\\'; ConvertTo-Json -Compress -InputObject @(Get-InstalledModule | Where-Object { $_.InstalledLocation.StartsWith($p,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { [pscustomobject]@{name=$_.Name;version=$_.Version.ToString()} })"]:
                ["$ErrorActionPreference='Stop'; $u=@{Name=$env:CLEANUP_MODULE;Confirm=$false}; if((Get-Command Update-Module).Parameters.ContainsKey('Scope')){$u.Scope='CurrentUser'}; Update-Module @u"],
            "PowerShell 7"=>scan?["$ErrorActionPreference='Stop'; $p=[Environment]::GetFolderPath('MyDocuments')+'\\PowerShell\\Modules\\'; ConvertTo-Json -Compress -InputObject @(Get-InstalledModule | Where-Object { $_.InstalledLocation.StartsWith($p,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { [pscustomobject]@{name=$_.Name;version=$_.Version.ToString()} })"]:
                ["$ErrorActionPreference='Stop'; Update-Module -Name $env:CLEANUP_MODULE -Scope CurrentUser -Confirm:$false"],
            _=>throw new InvalidOperationException()
        };
    }

    static readonly JsonDocumentOptions InventoryJson=new(){AllowDuplicateProperties=false};
    internal static Report Parse(string name,WinGetOutput result,bool cargoOnDemand=false){
        if(result.TimedOut)return new(name,[],"TimedOut");
        if(result.Truncated||result.ExitCode!=0&&!(result.ExitCode==1&&name is "npm" or "pnpm" or "Skills")&&!(result.ExitCode==2&&name=="Chocolatey"))
            return new(name,[],"Failed");
        var rows=new Dictionary<string,Package>(StringComparer.OrdinalIgnoreCase);
        var conflicts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool incomplete=false;
        bool onDemand=name is "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or ".NET" or "GitHub CLI" or "PowerShell" or "PowerShell 7" or "pipx" or "Bun"||(name=="Cargo"&&cargoOnDemand);
        void Add(string id,string current,string target="",bool pinned=false){
            if(!Valid(name,id)||!VersionToken(current)||!(onDemand&&target=="")&&!VersionToken(target)){incomplete=true;return;}
            if(conflicts.Contains(id))return;
            if(rows.TryGetValue(id,out var old)&&(old.Installed!=current||old.Available!=target||old.Pinned!=pinned)){
                conflicts.Add(id);rows.Remove(id);incomplete=true;return;
            }
            rows[id]=new Package{Manager=name,Source=name,Id=id,Name=id,Installed=current,Available=target,Pinned=pinned};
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
        }else if(name is "npm" or "pnpm" or "pip" or "pipx" or "Skills" or "PowerShell" or "PowerShell 7" or "Composer"){
            if(name is "pnpm" or "Composer"&&result.ExitCode==0&&string.IsNullOrWhiteSpace(output))return new(name,[]);
            using var doc=JsonDocument.Parse(output,InventoryJson);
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
                "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium"=>@"^([^@]+)@(\S+)$",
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

    static WinGetOutput Invoke(Tool tool,CancellationToken token,Package row=null,string[] query=null,Action<string> onLine=null){
        var info=new ProcessStartInfo(tool.Exe){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
        bool cargoOnDemand=tool.Name=="Cargo"&&tool.Variant=="on-demand";
        foreach(var arg in tool.Prefix.Concat(query??Arguments(tool.Name,row,cargoOnDemand)))info.ArgumentList.Add(arg);
        if(tool.Name is "PowerShell" or "PowerShell 7"&&row!=null)info.Environment["CLEANUP_MODULE"]=row.Id;
        // Isolated Python excludes user packages from sys.path. Inspect their metadata explicitly.
        if(tool.Name=="pip"){
            if(tool.Variant=="venv"){
                info.ArgumentList.Remove("--user");
                if(row==null){
                    string scriptsDir=Path.GetDirectoryName(tool.Exe);
                    string venvRoot=string.Equals(Path.GetFileName(scriptsDir),"Scripts",StringComparison.OrdinalIgnoreCase)
                        ?Path.GetDirectoryName(scriptsDir):scriptsDir;
                    string venvSite=Combine(venvRoot,@"Lib\site-packages");
                    if(HasDir(venvSite)){info.ArgumentList.Add("--path");info.ArgumentList.Add(venvSite);}
                }
            }else{
                string userSite=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Python",
                    Path.GetFileName(Path.GetDirectoryName(tool.Exe)),"site-packages");
                string scoopSite=tool.Variant=="scoop"?Combine(Path.GetDirectoryName(tool.Exe),@"Lib\site-packages"):null;
                bool useScoopSite=scoopSite!=null&&!HasDir(userSite)&&HasDir(scoopSite);
                if(useScoopSite||row==null)info.ArgumentList.Remove("--user");
                if(row==null){
                    info.ArgumentList.Add("--path");
                    info.ArgumentList.Add(useScoopSite?scoopSite:userSite);
                }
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
        if(tool.Name is "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium")info.Environment["ELECTRON_RUN_AS_NODE"]="1";
        return WinGet.Capture(info,TimeSpan.FromSeconds(row==null?45:900),token,row!=null,onLine:onLine);
    }
    // Up to six local managers are polled at once: enough to hide slow network-bound
    // checks behind fast ones without flooding the machine with child processes.
    internal const int MaxParallelScans=6;
    internal static Task Scan(Action<Report> publish,CancellationToken token,ProbeResult[] probes=null){
        var active=(probes??Probe()).Where(x=>x.Tool!=null).ToArray();
        return Parallel.ForEachAsync(active,
            new ParallelOptions{MaxDegreeOfParallelism=MaxParallelScans,CancellationToken=token},(probe,ct)=>{
                var tool=probe.Tool;
                bool cargoOnDemand=tool.Name=="Cargo"&&tool.Variant=="on-demand";
                Report report;
                try{report=Parse(tool.Name,Invoke(tool,ct),cargoOnDemand) with {Reason=probe.Reason};}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException){
                    report=new(tool.Name,[],"Failed",probe.Reason);
                }
                publish(report);
                return ValueTask.CompletedTask;
            });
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
            using var doc=JsonDocument.Parse(result.Output,InventoryJson);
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
            "Bun"=>"bun add --global "+QuoteArg(id),
            "Composer"=>"composer global require "+QuoteArg(id),
            "pip"=>"python -m pip install --user "+QuoteArg(id),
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
            "Scoop"=>"scoop install "+QuoteArg(id),
            "Cargo"=>"cargo install "+QuoteArg(id),
            "PowerShell"=>"Install-Module -Name "+id+" -Scope CurrentUser",
            "PowerShell 7"=>"pwsh -NoProfile -Command \"Install-Module -Name "+id+" -Scope CurrentUser\"",
            _=>throw new InvalidOperationException()
        };
    }

    internal static bool IsKnownSource(string name)=>name is
        "WinGet" or "npm" or "Skills" or "uv" or "pip" or "Chocolatey" or ".NET" or
        "GitHub CLI" or "Scoop" or "PowerShell" or "PowerShell 7" or "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or
        "Cargo" or "pnpm" or "pipx" or "Bun" or "Composer";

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
            "Bun"=>"bun",
            "Composer"=>"composer",
            "pip"=>"python -m pip",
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
            "Scoop"=>"scoop",
            "Cargo"=>"cargo",
            _=>throw new InvalidOperationException()
        };
        return prefix+" "+string.Join(" ",args.Select(QuoteArg));
    }

    internal static WinGetOutput Apply(Package row,CancellationToken token,Action<string> onLine=null){
        var tool=Detect().First(t=>t.Name==row.Manager);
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
