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
}
