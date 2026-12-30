using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CleanupStudio;

internal sealed record ErrorDiagnosis(string ReasonCode,bool Retryable,bool NeedsAdmin,string SafeDetail);

public sealed class UpdateIgnoreRule {
    public string Key {get;set;}
    public string Manager {get;set;}
    public string Id {get;set;}
    public string Name {get;set;}
    public string Version {get;set;}
    public string Utc {get;set;}
}

internal sealed record BundleEntry(string Manager,string Source,string Id,string Name,string Installed,string Available,string Command);

internal static class UpdateAdvisor {
    static readonly Regex NumericVersion=new(@"\A[vV=]?([0-9]+(?:\.[0-9]+){1,3})\z",RegexOptions.CultureInvariant);

    static readonly HashSet<string> AmbiguousTokens=new(StringComparer.OrdinalIgnoreCase){
        "cli","app","pro","core","sdk","tool","tools","runtime","studio","code","server","client",
        "helper","installer","setup","launcher","viewer","editor","player","manager","updater",
        "driver","plugin","extension","package","module","library","windows","microsoft","google",
        "desktop","portable","community","enterprise","standard","express","classic","home","agent",
        "service","daemon","utils","common","shared","base","data","docs","test","tests","build",
        "host","shell","terminal","console","system","win","win32","win64","x64","arm64","lts"
    };

    static readonly HashSet<string> VariantSuffixes=new(StringComparer.OrdinalIgnoreCase){
        "msvc","gnu","install","installer","portable","cli","bin","lts","x64","x86","arm64",
        "beta","nightly","alpha","preview","dev","desktop","community","oss","win","windows","setup"
    };

    internal static bool IsKnownVersion(string value){
        if(string.IsNullOrWhiteSpace(value))return false;
        string trimmed=value.Trim();
        if(trimmed.StartsWith('<'))return false;
        return !trimmed.Equals("unknown",StringComparison.OrdinalIgnoreCase)&&
               !trimmed.Equals("неизвестно",StringComparison.OrdinalIgnoreCase)&&
               trimmed is not ("-" or "—" or "?");
    }

    static int[] ParseVersionParts(string raw){
        if(!IsKnownVersion(raw))return null;
        var m=NumericVersion.Match(raw.Trim());
        if(!m.Success)return null;
        string[] segs=m.Groups[1].Value.Split('.');
        var parts=new int[4];
        for(int i=0;i<segs.Length;i++){
            if(!int.TryParse(segs[i],NumberStyles.None,CultureInfo.InvariantCulture,out parts[i]))return null;
        }
        return parts;
    }

    internal static string ClassifyVersion(string installed,string available,string manager="WinGet"){
        if(manager!="WinGet"&&string.IsNullOrWhiteSpace(available))return "manual";
        var a=ParseVersionParts(installed);
        var b=ParseVersionParts(available);
        if(a==null||b==null||b.AsSpan().SequenceCompareTo(a)<=0)return "unknown";
        if(a[0]!=b[0])return "major";
        if(a[1]!=b[1])return "minor";
        return "patch";
    }

    static bool IsDeduplicableManager(string manager)=>manager is
        "WinGet" or "Scoop" or "Chocolatey" or "Cargo" or "uv" or "pipx" or "pip" or
        "npm" or "pnpm" or "Bun" or ".NET" or "Composer";

    internal static int ManagerPriority(string manager)=>manager switch{
        "Cargo"=>10,
        "Scoop"=>20,
        "WinGet"=>30,
        "Chocolatey"=>40,
        _=>50
    };

    static string CleanToken(string raw){
        if(string.IsNullOrWhiteSpace(raw))return null;
        var sb=new StringBuilder(raw.Length);
        foreach(char c in raw)
            if(char.IsAsciiLetterOrDigit(c))sb.Append(char.ToLowerInvariant(c));
        string token=sb.ToString();
        if(token.Length<2||AmbiguousTokens.Contains(token))return null;
        return token;
    }

    internal static string CanonicalToken(Package pkg){
        if(pkg==null||!IsDeduplicableManager(pkg.Manager))return null;
        string id=pkg.Id?.Trim()??"";
        if(id.Length==0)return null;
        string candidate;
        if(pkg.Manager=="WinGet"){
            var segs=id.Split('.',StringSplitOptions.RemoveEmptyEntries)
                .Where(s=>!Regex.IsMatch(s,@"\A\d+(?:_\d+)?\z")).ToList();
            while(segs.Count>1&&VariantSuffixes.Contains(segs[^1]))segs.RemoveAt(segs.Count-1);
            candidate=segs.Count>0?segs[^1]:id;
        }else if(pkg.Manager is "npm" or "pnpm" or "Bun" or "Composer"){
            int slash=id.IndexOf('/');
            candidate=slash>=0?id[(slash+1)..]:id;
        }else{
            var segs=id.Split(['.','-','_'],StringSplitOptions.RemoveEmptyEntries).ToList();
            while(segs.Count>1&&VariantSuffixes.Contains(segs[^1]))segs.RemoveAt(segs.Count-1);
            candidate=string.Concat(segs);
        }
        return CleanToken(candidate)??CleanToken(pkg.Name);
    }

    // Process-name matching is deliberately fuzzy. Bulk exclusion needs stronger evidence:
    // keep scoped IDs, release channels and independent runtimes separate.
    static string OfferIdentity(Package pkg){
        if(pkg==null||!IsKnownVersion(pkg.Installed)||!IsKnownVersion(pkg.Available))return null;
        string id=pkg.Id?.Trim();
        if(string.IsNullOrEmpty(id))return null;
        switch(pkg.Manager){
            case "WinGet":
                if(!string.Equals(pkg.Source,"winget",StringComparison.OrdinalIgnoreCase))return null;
                if(id.EndsWith(".MSVC",StringComparison.OrdinalIgnoreCase))id=id[..^5];
                int dot=id.IndexOf('.');
                if(dot<1||dot!=id.LastIndexOf('.'))return null;
                id=id[(dot+1)..];
                break;
            case "Chocolatey":
                if(id.EndsWith(".install",StringComparison.OrdinalIgnoreCase))id=id[..^8];
                break;
            case "Scoop":case "Cargo":break;
            default:return null;
        }
        if(id.Length<2||AmbiguousTokens.Contains(id))return null;
        string installed=pkg.Installed.Trim();
        if(installed.Length>1&&installed[0] is 'v' or 'V'&&char.IsAsciiDigit(installed[1]))installed=installed[1..];
        return id+"|"+installed;
    }

    internal static Dictionary<string,string> AnnotateDuplicates(IEnumerable<Package> packages){
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(packages==null)return result;
        foreach(var group in packages.GroupBy(OfferIdentity,StringComparer.OrdinalIgnoreCase)){
            if(group.Key==null)continue;
            var managers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Package primary=null;
            foreach(var pkg in group){
                // Multiple publishers or channels in a single manager are ambiguous.
                if(!managers.Add(pkg.Manager)){primary=null;break;}
                if(primary==null||ManagerPriority(pkg.Manager)<ManagerPriority(primary.Manager))primary=pkg;
            }
            if(primary==null||managers.Count<2)continue;
            foreach(var pkg in group)if(pkg!=primary)result[pkg.Key]=primary.Manager;
        }
        return result;
    }

    internal static int QueueRank(Package pkg){
        if(pkg==null)return 1;
        string change=ClassifyVersion(pkg.Installed,pkg.Available,pkg.Manager);
        return change switch { "patch" or "minor"=>0, "major"=>2, _=>1 };
    }

    internal static bool MayNeedAdmin(Package pkg){
        if(pkg==null)return false;
        if(pkg.Manager=="Chocolatey")return true;
        return pkg.Manager=="WinGet"&&string.Equals(pkg.Scope,"System",StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] FindRunningApps(IEnumerable<Package> packages,Func<string[]> processNames=null){
        if(packages==null)return [];
        string[] running;
        if(processNames!=null){
            running=processNames()??[];
        }else{
            var names=new List<string>();
            try{
                foreach(var proc in Process.GetProcesses()){
                    try{
                        if(!string.IsNullOrWhiteSpace(proc.ProcessName))names.Add(proc.ProcessName);
                    }catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){
                        Debug.WriteLine("FindRunningApps: "+ex.GetType().Name);
                    }finally{proc.Dispose();}
                }
            }catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){
                Debug.WriteLine("FindRunningApps.Enum: "+ex.GetType().Name);
            }
            running=names.ToArray();
        }
        var procSet=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string p in running){
            string clean=CleanToken(p);
            if(clean!=null&&clean.Length>=4)procSet.Add(clean);
        }
        if(procSet.Count==0)return [];
        var hits=new List<string>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var pkg in packages){
            if(pkg==null||pkg.Manager is "VS Code" or "VS Code Insiders" or "Cursor" or "VSCodium" or "PowerShell" or "PowerShell 7" or "Skills" or "GitHub CLI")continue;
            string token=CanonicalToken(pkg);
            string nameToken=CleanToken(pkg.Name);
            bool match=(token!=null&&token.Length>=4&&procSet.Contains(token))||
                       (nameToken!=null&&nameToken.Length>=4&&procSet.Contains(nameToken));
            if(match&&seen.Add(pkg.Key))hits.Add(pkg.Key);
        }
        return hits.ToArray();
    }

    internal static ErrorDiagnosis ClassifyError(Package pkg,PackageUpdateState state,int? exitCode,string stderr,string status=null){
        string combined=((stderr??"")+"\n"+(status??""));
        string clean=WinGet.Escape.Replace(combined,"").Trim();
        string masked=string.IsNullOrEmpty(clean)?"":SupportDiagnostics.MaskPaths(clean);
        string lower=masked.ToLowerInvariant();
        string safeDetail=masked.Length>220?string.Concat(masked.AsSpan(0,220),"…"):masked;

        if(state==PackageUpdateState.Cancelled)return new("cancelled",true,false,safeDetail);
        if(state==PackageUpdateState.TimedOut)return new("timedOut",true,false,safeDetail);
        if(state==PackageUpdateState.Current)return new("alreadyCurrent",false,false,"");
        if(state==PackageUpdateState.RebootRequired)return new("rebootRequired",false,false,safeDetail);
        if(state is PackageUpdateState.Updated or PackageUpdateState.Completed)return new("ok",false,false,"");

        if(lower.Contains("versionunchanged",StringComparison.Ordinal))
            return new("versionUnchanged",true,false,"");

        int code=exitCode??0;
        const int WinGetAdminRequired=unchecked((int)0x8A150042);
        const int WinGetAppRunning=unchecked((int)0x8A150041);
        const int WinGetHashMismatch=unchecked((int)0x8A150010);
        const int WinGetIntegrity=unchecked((int)0x8A150017);
        const int WinGetNetwork=unchecked((int)0x8A150014);
        const int WinGetNotApplicable=unchecked((int)0x8A15002B);
        const int AccessDeniedHr=unchecked((int)0x80070005);

        if(code==WinGetNotApplicable)
            return new("alreadyCurrent",false,false,safeDetail);
        if(code is WinGetAdminRequired or AccessDeniedHr or 5 or 740||
           lower.Contains("access is denied",StringComparison.Ordinal)||
           lower.Contains("requires elevation",StringComparison.Ordinal)||
           lower.Contains("administrator",StringComparison.Ordinal)||
           lower.Contains("eacces",StringComparison.Ordinal)||
           lower.Contains("eperm",StringComparison.Ordinal)||
           lower.Contains("отказано в доступе",StringComparison.Ordinal))
            return new("adminRequired",false,true,safeDetail);
        if(code is WinGetAppRunning or 1618||
           lower.Contains("currently running",StringComparison.Ordinal)||
           lower.Contains("close the application",StringComparison.Ordinal)||
           lower.Contains("being used by another process",StringComparison.Ordinal)||
           lower.Contains("ebusy",StringComparison.Ordinal)||
           lower.Contains("etxtbsy",StringComparison.Ordinal)||
           lower.Contains("in use",StringComparison.Ordinal))
            return new("appRunning",true,false,safeDetail);
        if(code is WinGetHashMismatch or WinGetIntegrity||
           lower.Contains("hash",StringComparison.Ordinal)&&lower.Contains("mismatch",StringComparison.Ordinal)||
           lower.Contains("checksum",StringComparison.Ordinal)||
           lower.Contains("sha256",StringComparison.Ordinal)&&lower.Contains("fail",StringComparison.Ordinal)||
           lower.Contains("eintegrity",StringComparison.Ordinal))
            return new("hashMismatch",true,false,safeDetail);
        if(Regex.IsMatch(lower,@"(?:http|status|code|error)\s*[:=]?\s*429\b|\(429\)")||
           lower.Contains("rate limit",StringComparison.Ordinal)||
           lower.Contains("too many requests",StringComparison.Ordinal))
            return new("rateLimited",true,false,safeDetail);
        if(code==WinGetNetwork||
           lower.Contains("enotfound",StringComparison.Ordinal)||
           lower.Contains("eai_again",StringComparison.Ordinal)||
           lower.Contains("etimedout",StringComparison.Ordinal)||
           lower.Contains("econnreset",StringComparison.Ordinal)||
           lower.Contains("could not resolve",StringComparison.Ordinal)||
           lower.Contains("no internet",StringComparison.Ordinal)||
           lower.Contains("network error",StringComparison.Ordinal)||
           lower.Contains("network is unreachable",StringComparison.Ordinal)||
           lower.Contains("network failure",StringComparison.Ordinal)||
           lower.Contains("no network",StringComparison.Ordinal)||
           lower.Contains("connection timed out",StringComparison.Ordinal))
            return new("network",true,false,safeDetail);
        if(lower.Contains("eresolve",StringComparison.Ordinal)||
           lower.Contains("peer dep",StringComparison.Ordinal)||
           lower.Contains("dependency",StringComparison.Ordinal)&&lower.Contains("conflict",StringComparison.Ordinal)||
           lower.Contains("incompatible",StringComparison.Ordinal))
            return new("dependencyConflict",false,false,safeDetail);
        if(code is WinGet.RebootRequiredToFinish or WinGet.RebootRequiredForInstall or WinGet.RebootInitiated or WinGet.ErrorSuccessRebootRequired or 1641)
            return new("rebootRequired",false,false,safeDetail);
        if(code==1625)
            return new("policyBlocked",false,true,safeDetail);
        if(code==1638)
            return new("alreadyInstalled",false,false,safeDetail);
        if(code==1223)
            return new("cancelled",true,false,safeDetail);
        if(code==1603)
            return new("msiFatal",true,MayNeedAdmin(pkg),safeDetail);
        if(code==unchecked((int)0x8A150044))
            return new("installerFailed",true,MayNeedAdmin(pkg),safeDetail);
        if(code==unchecked((int)0x8A150011))
            return new("sourceUnavailable",true,false,safeDetail);

        return new("failed",true,MayNeedAdmin(pkg),safeDetail);
    }

    static readonly JsonSerializerOptions BundleJson=new(){WriteIndented=true,PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    const int MaxBundleBytes=512*1024;
    const int MaxBundleItems=500;

    internal static string ExportBundleJson(IEnumerable<Package> packages){
        // A transfer list needs identifiers, not display names or free-form CLI output.
        var list=(packages??[])
            .Select(p=>{
                if(p==null||!UpdateSources.IsKnownSource(p.Manager)||!UpdateSources.IsValidPackageId(p.Manager,p.Id))
                    throw new InvalidDataException();
                string source=p.Manager=="WinGet"?p.Source:p.Manager;
                if(p.Manager=="WinGet"&&!WinGet.IsValidPackageId(source))throw new InvalidDataException();
                return new {manager=p.Manager,source,id=p.Id};
            })
            .DistinctBy(p=>p.manager+"|"+p.source+"|"+p.id,StringComparer.OrdinalIgnoreCase)
            .Take(MaxBundleItems+1)
            .OrderBy(p=>p.manager,StringComparer.OrdinalIgnoreCase)
            .ThenBy(p=>p.id,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if(list.Length>MaxBundleItems)throw new InvalidDataException();
        string json=JsonSerializer.Serialize(new{
            schemaVersion=1,
            exportedUtc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            count=list.Length,
            packages=list
        },BundleJson);
        if(Encoding.UTF8.GetByteCount(json)>MaxBundleBytes)throw new InvalidDataException();
        return json;
    }

    internal static BundleEntry[] ParseBundleJson(string json){
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>MaxBundleBytes)
            throw new InvalidDataException("Invalid bundle size.");
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=6,AllowDuplicateProperties=false});
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||
           !root.TryGetProperty("schemaVersion",out var ver)||ver.ValueKind!=JsonValueKind.Number||ver.GetInt32()!=1||
           !root.TryGetProperty("packages",out var pkgs)||pkgs.ValueKind!=JsonValueKind.Array||
           pkgs.GetArrayLength()>MaxBundleItems)
            throw new InvalidDataException("Unsupported bundle schema.");
        var entries=new List<BundleEntry>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in pkgs.EnumerateArray()){
            if(item.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
            string manager=item.TryGetProperty("manager",out var m)&&m.ValueKind==JsonValueKind.String?m.GetString()?.Trim():null;
            string id=item.TryGetProperty("id",out var i)&&i.ValueKind==JsonValueKind.String?i.GetString()?.Trim():null;
            if(!UpdateSources.IsKnownSource(manager)||!UpdateSources.IsValidPackageId(manager,id))
                throw new InvalidDataException("Invalid package entry.");
            string source=item.TryGetProperty("source",out var s)&&s.ValueKind==JsonValueKind.String?s.GetString()?.Trim():manager;
            if(string.IsNullOrWhiteSpace(source)||!WinGet.IsValidPackageId(source)&&source!=manager)source=manager;
            string name=item.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(n.GetString())?n.GetString().Trim():id;
            if(name.Length>160)name=name[..160];
            string installed=item.TryGetProperty("installed",out var ins)&&ins.ValueKind==JsonValueKind.String?ins.GetString()?.Trim()??"":"";
            string available=item.TryGetProperty("available",out var av)&&av.ValueKind==JsonValueKind.String?av.GetString()?.Trim()??"":"";
            string dedupKey=manager+"|"+source+"|"+id;
            if(!seen.Add(dedupKey))continue;
            entries.Add(new(manager,source,id,name,installed,available,UpdateSources.InstallPreview(manager,id,source)));
        }
        return entries.ToArray();
    }
}

internal sealed class UpdateIgnoreStore {
    const int MaxBytes=65536;
    const int MaxRules=500;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    readonly string dir;
    readonly string path;

    internal UpdateIgnoreStore(string local){
        dir=AppSettings.AppDataDirectory(local);
        path=Path.Combine(dir,"update-ignores.json");
    }

    internal UpdateIgnoreRule[] Load(){
        try{
            if(!Directory.Exists(dir))return [];
            using var guard=FileGuard.LockSettings(dir);
            if(!Directory.Exists(dir))return [];
            FileGuard.ValidateSettingsDirectory(dir);
            using var file=AppSettings.OpenExisting(path,false);
            if(file==null)return [];
            FileGuard.ValidateSettingsFile(file);
            if(file.Stream.Length<=0||file.Stream.Length>MaxBytes)return [];
            var rules=JsonSerializer.Deserialize<List<UpdateIgnoreRule>>(file.Stream)??[];
            return rules
                .Where(r=>r!=null&&!string.IsNullOrWhiteSpace(r.Key)&&UpdateSources.IsKnownSource(r.Manager)&&UpdateSources.IsValidPackageId(r.Manager,r.Id))
                .GroupBy(r=>r.Key,StringComparer.OrdinalIgnoreCase)
                .Select(g=>g.Last())
                .Take(MaxRules)
                .ToArray();
        }catch{return [];}
    }

    internal static bool Matches(UpdateIgnoreRule rule,Package pkg){
        if(rule==null||pkg==null||!string.Equals(rule.Key,pkg.Key,StringComparison.OrdinalIgnoreCase))return false;
        if(string.IsNullOrEmpty(rule.Version))return true;
        return !string.IsNullOrEmpty(pkg.Available)&&string.Equals(rule.Version,pkg.Available,StringComparison.OrdinalIgnoreCase);
    }

    internal void Set(Package pkg,string version=null){
        if(pkg==null||!UpdateSources.IsKnownSource(pkg.Manager)||!UpdateSources.IsValidPackageId(pkg.Manager,pkg.Id))
            throw new InvalidOperationException();
        string cleanVer=string.IsNullOrWhiteSpace(version)?"":version.Trim();
        if(cleanVer.Length>96)throw new InvalidDataException();
        Save(list=>{
            list.RemoveAll(r=>string.Equals(r.Key,pkg.Key,StringComparison.OrdinalIgnoreCase));
            list.Add(new UpdateIgnoreRule{
                Key=pkg.Key,
                Manager=pkg.Manager,
                Id=pkg.Id,
                Name=string.IsNullOrWhiteSpace(pkg.Name)?pkg.Id:pkg.Name,
                Version=cleanVer,
                Utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)
            });
            if(list.Count>MaxRules)throw new InvalidDataException();
        });
    }

    internal void Remove(string key){
        if(string.IsNullOrWhiteSpace(key))return;
        Save(list=>list.RemoveAll(r=>string.Equals(r.Key,key,StringComparison.OrdinalIgnoreCase)));
    }

    void Save(Action<List<UpdateIgnoreRule>> mutate){
        string parent=Path.GetDirectoryName(dir);
        using var guard=FileGuard.LockSettings(dir);
        using var parentLease=FileGuard.HoldDirectory(parent);
        FileGuard.CreateSettingsDirectory(dir);
        using var dirLease=FileGuard.HoldDirectory(dir);
        FileGuard.ValidateSettingsDirectory(dir);
        using var existing=AppSettings.OpenExisting(path,true);
        var list=new List<UpdateIgnoreRule>();
        if(existing!=null){
            FileGuard.ValidateSettingsFile(existing);
            if(existing.Stream.Length<=0||existing.Stream.Length>MaxBytes)throw new InvalidDataException();
            list=JsonSerializer.Deserialize<List<UpdateIgnoreRule>>(existing.Stream)??throw new InvalidDataException();
            if(list.Any(r=>r==null||string.IsNullOrWhiteSpace(r.Key)))throw new InvalidDataException();
        }
        mutate(list);
        string json=JsonSerializer.Serialize(list);
        if(Utf8.GetByteCount(json)>MaxBytes)throw new InvalidDataException();
        AppSettings.WriteText(path,json,Utf8,existing,settings:true);
    }
}
