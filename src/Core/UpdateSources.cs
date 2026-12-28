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
    internal sealed record Tool(string Name,string Exe,string[] Prefix);
    internal sealed record Report(string Name,Package[] Rows,string Error=null);
    static string Folder(Environment.SpecialFolder folder)=>Environment.GetFolderPath(folder);
    static readonly string Local=Folder(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Programs=Folder(Environment.SpecialFolder.ProgramFiles);
    static readonly string Home=Folder(Environment.SpecialFolder.UserProfile);
    internal static IEnumerable<Tool> Detect(){
        string node=Path.Combine(Programs,@"nodejs\node.exe");
        string npm=Path.Combine(Programs,@"nodejs\node_modules\npm\bin\npm-cli.js");
        if(File.Exists(node)&&File.Exists(npm))yield return new("npm",node,[npm]);
        var skills=Path.Combine(Folder(Environment.SpecialFolder.ApplicationData),@"npm\node_modules\skills\bin\cli.mjs");
        if(File.Exists(node)&&File.Exists(skills))yield return new("Skills",node,[skills]);
        var uv=Path.Combine(Home,@".local\bin\uv.exe");
        if(File.Exists(uv))yield return new("uv",uv,[]);
        var python=Enumerable.Range(9,8).Reverse().Select(v=>Path.Combine(Local,"Programs","Python","Python3"+v,"python.exe")).FirstOrDefault(File.Exists);
        if(python!=null)yield return new("pip",python,["-I","-m","pip","--disable-pip-version-check","--no-input"]);
        var choco=Path.Combine(Folder(Environment.SpecialFolder.CommonApplicationData),@"chocolatey\bin\choco.exe");
        if(File.Exists(choco))yield return new("Chocolatey",choco,[]);
        var dotnet=Path.Combine(Programs,@"dotnet\dotnet.exe");
        if(File.Exists(dotnet)&&Directory.Exists(Path.Combine(Home,@".dotnet\tools")))yield return new(".NET",dotnet,[]);
        var gh=Path.Combine(Programs,@"GitHub CLI\gh.exe");
        if(File.Exists(gh)&&Directory.Exists(Path.Combine(Local,@"GitHub CLI\extensions")))yield return new("GitHub CLI",gh,[]);
        var ps=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        if(File.Exists(ps)&&File.Exists(Path.Combine(Home,@"scoop\apps\scoop\current\bin\scoop.ps1")))
            yield return new("Scoop",ps,["-NoLogo","-NoProfile","-NonInteractive","-File",Path.Combine(Home,@"scoop\apps\scoop\current\bin\scoop.ps1")]);
        if(File.Exists(ps)&&Directory.Exists(Path.Combine(Folder(Environment.SpecialFolder.MyDocuments),@"WindowsPowerShell\Modules")))
            yield return new("PowerShell",ps,["-NoLogo","-NoProfile","-NonInteractive","-Command"]);
        foreach(string dir in new[]{Path.Combine(Local,@"Programs\Microsoft VS Code"),Path.Combine(Programs,"Microsoft VS Code")}){
            string exe=Path.Combine(dir,"Code.exe");
            if(!File.Exists(exe))continue;
            var cli=Directory.EnumerateDirectories(dir).Where(x=>Regex.IsMatch(Path.GetFileName(x),"^[a-f0-9]{10}$"))
                .Prepend(dir).Select(x=>Path.Combine(x,@"resources\app\out\cli.js")).FirstOrDefault(File.Exists);
            if(cli!=null){yield return new("VS Code",exe,[cli]);break;}
        }
    }

    static bool Valid(string name,string id)=>id!=null&&id.Length<=180&&!id.Contains("..",StringComparison.Ordinal)
        &&Regex.IsMatch(id,name switch{
            "npm"=>@"\A(?:@[a-zA-Z0-9][a-zA-Z0-9._-]*/)?[a-zA-Z0-9][a-zA-Z0-9._-]*\z",
            "GitHub CLI"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*/gh-[a-zA-Z0-9._-]+\z",
            "VS Code"=>@"\A[a-zA-Z0-9][a-zA-Z0-9-]*\.[a-zA-Z0-9._-]+\z",
            _=>@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*\z"});
    static bool VersionToken(string v)=>v!=null&&Regex.IsMatch(v,@"\A[0-9a-zA-Z][0-9a-zA-Z.+_-]{0,95}\z");
    internal static string[] Arguments(string name,Package row=null){
        bool scan=row==null;
        string id=row?.Id,version=row?.Available;
        if(!scan&&(name is "npm" or "pip" or "Chocolatey"&&string.IsNullOrEmpty(version)||!Valid(name,id)||row.Pinned||row.Manager!=name||!string.IsNullOrEmpty(version)&&!VersionToken(version)))throw new InvalidOperationException();
        return name switch{
            "npm"=>scan?["outdated","--global","--json","--fetch-retries=0"]:["install","--global",id+"@"+version,"--no-audit","--no-fund"],
            "pip"=>scan?["list","--user","--outdated","--format=json","--only-binary=:all:"]:["install","--user","--upgrade","--only-binary=:all:",id+"=="+version],
            "uv"=>scan?["tool","list","--outdated","--color","never"]:["tool","upgrade",id],
            "Chocolatey"=>scan?["outdated","--limit-output","--no-color"]:["upgrade",id,"--version="+version,"--yes","--no-progress"],
            "Skills"=>scan?["check","-g","--json"]:["update",id,"-g","-y","--json"],
            ".NET"=>scan?["tool","list","--global"]:["tool","update","--global",id],
            "GitHub CLI"=>scan?["extension","list"]:["extension","upgrade",id],
            "VS Code"=>scan?["--list-extensions","--show-versions"]:["--install-extension",id],
            "Scoop"=>scan?["status"]:["update",id],
            "PowerShell"=>scan?["$ErrorActionPreference='Stop'; $p=[Environment]::GetFolderPath('MyDocuments')+'\\WindowsPowerShell\\Modules\\'; ConvertTo-Json -Compress -InputObject @(Get-InstalledModule | Where-Object { $_.InstalledLocation.StartsWith($p,[StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { [pscustomobject]@{name=$_.Name;version=$_.Version.ToString()} })"]:
                ["$ErrorActionPreference='Stop'; Update-Module -Name $env:CLEANUP_MODULE -Scope CurrentUser -Confirm:$false"],
            _=>throw new InvalidOperationException()
        };
    }

    static readonly JsonDocumentOptions InventoryJson=new(){AllowDuplicateProperties=false};
    internal static Report Parse(string name,WinGetOutput result){
        if(result.TimedOut)return new(name,[],"TimedOut");
        if(result.Truncated||result.ExitCode!=0&&!(result.ExitCode==1&&name is "npm" or "Skills")&&!(result.ExitCode==2&&name=="Chocolatey"))
            return new(name,[],"Failed");
        var rows=new Dictionary<string,Package>(StringComparer.OrdinalIgnoreCase);
        var conflicts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool incomplete=false;
        bool onDemand=name is "VS Code" or ".NET" or "GitHub CLI" or "PowerShell";
        void Add(string id,string current,string target="",bool pinned=false){
            if(!Valid(name,id)||!VersionToken(current)||!(onDemand&&target=="")&&!VersionToken(target)){incomplete=true;return;}
            if(conflicts.Contains(id))return;
            if(rows.TryGetValue(id,out var old)&&(old.Installed!=current||old.Available!=target||old.Pinned!=pinned)){
                conflicts.Add(id);rows.Remove(id);incomplete=true;return;
            }
            rows[id]=new Package{Manager=name,Source=name,Id=id,Name=id,Installed=current,Available=target,Pinned=pinned};
        }
        var output=result.Output??"";
        static string Read(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
        if(name is "npm" or "pip" or "Skills" or "PowerShell"){
            using var doc=JsonDocument.Parse(output,InventoryJson);
            if(name=="npm"){
                if(doc.RootElement.ValueKind!=JsonValueKind.Object)return new(name,[],"Failed");
                if(doc.RootElement.TryGetProperty("error",out var err)&&(err.ValueKind!=JsonValueKind.Object||!err.TryGetProperty("current",out _)))return new(name,[],"Failed");
                foreach(var prop in doc.RootElement.EnumerateObject())
                    Add(prop.Name,Read(prop.Value,"current"),Read(prop.Value,"wanted"));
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
            var match=Regex.Match(line,name switch{
                "uv"=>@"^(\S+) v(\S+) \[latest: ([^\]]+)\]$",
                "VS Code"=>@"^([^@]+)@(\S+)$",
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

    static WinGetOutput Invoke(Tool tool,CancellationToken token,Package row=null,string[] query=null){
        var info=new ProcessStartInfo(tool.Exe){UseShellExecute=false,WorkingDirectory=Environment.SystemDirectory};
        foreach(var arg in tool.Prefix.Concat(query??Arguments(tool.Name,row)))info.ArgumentList.Add(arg);
        if(tool.Name=="PowerShell"&&row!=null)info.Environment["CLEANUP_MODULE"]=row.Id;
        // Isolated Python excludes user packages from sys.path. Inspect their metadata explicitly.
        if(tool.Name=="pip"&&row==null){
            info.ArgumentList.Remove("--user");
            info.ArgumentList.Add("--path");
            info.ArgumentList.Add(Path.Combine(Folder(Environment.SpecialFolder.ApplicationData),"Python",
                Path.GetFileName(Path.GetDirectoryName(tool.Exe)),"site-packages"));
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
        if(tool.Name=="VS Code")info.Environment["ELECTRON_RUN_AS_NODE"]="1";
        return WinGet.Capture(info,TimeSpan.FromSeconds(row==null?45:900),token,row!=null);
    }
    internal static Task Scan(Action<Report> publish,CancellationToken token)=>Parallel.ForEachAsync(Detect(),
        new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=token},(tool,ct)=>{
            Report report;
            try{report=Parse(tool.Name,Invoke(tool,ct));}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException){
                report=new(tool.Name,[],"Failed");
            }
            publish(report);
            return ValueTask.CompletedTask;
        });

    internal static Package Reverse(WinGetHistoryEntry entry){
        if(!entry.Success||entry.Manager is not ("npm" or "pip")||entry.Manager!=entry.Source||
            !Valid(entry.Manager,entry.Id)||!VersionToken(entry.FromVersion)||!VersionToken(entry.ToVersion)||
            !char.IsAsciiDigit(entry.FromVersion[0])||!char.IsAsciiDigit(entry.ToVersion[0])||
            entry.FromVersion==entry.ToVersion)return null;
        return new Package{Manager=entry.Manager,Source=entry.Manager,Id=entry.Id,Name=entry.Id,
            Installed=entry.ToVersion,Available=entry.FromVersion};
    }

    static bool Matches(Tool tool,Package row,string version,CancellationToken token){
        var result=Invoke(tool,token,query:tool.Name=="npm"?["list","--global","--depth=0","--json"]:["list","--format=json"]);
        if(result.ExitCode!=0||result.TimedOut||result.Truncated)return false;
        try{
            using var doc=JsonDocument.Parse(result.Output,InventoryJson);
            var root=doc.RootElement;
            if(tool.Name=="npm")return root.TryGetProperty("dependencies",out var deps)&&deps.TryGetProperty(row.Id,out var dep)
                &&!dep.TryGetProperty("link",out _)&&dep.GetProperty("version").GetString()==version;
            return root.EnumerateArray().Any(e=>!e.TryGetProperty("editable_project_location",out _)&&
                e.GetProperty("name").GetString()==row.Id&&e.GetProperty("version").GetString()==version);
        }catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException){return false;}
    }

    internal static WinGetOutput Apply(Package row,CancellationToken token){
        var tool=Detect().First(t=>t.Name==row.Manager);
        if(row.Pinned)throw new InvalidOperationException();
        if(row.Manager is not ("npm" or "pip")){
            Report fresh;
            try{fresh=Parse(tool.Name,Invoke(tool,token));}
            catch(JsonException error){throw new InvalidOperationException("Invalid package metadata",error);}
            if(!fresh.Rows.Any(x=>x.Id==row.Id&&!x.Pinned&&x.Installed==row.Installed&&x.Available==row.Available))
                throw new InvalidOperationException();
        }
        bool exact=row.Manager is "npm" or "pip";
        if(exact&&!Matches(tool,row,row.Installed,token))throw new InvalidOperationException();
        var result=Invoke(tool,token,row);
        if(exact&&!result.TimedOut&&result.ExitCode==0&&!Matches(tool,row,row.Available,token))
            throw new InvalidOperationException();
        return result;
    }
}
