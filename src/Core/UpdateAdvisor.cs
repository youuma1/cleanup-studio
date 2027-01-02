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

internal sealed class ErrorDiagnosis(string reasonCode,bool retryable,bool needsAdmin,string safeDetail){
    public string ReasonCode=>reasonCode;
    public bool Retryable=>retryable;
    public bool NeedsAdmin=>needsAdmin;
    public string SafeDetail=>safeDetail;
}

public sealed class UpdateIgnoreRule {
    public string Key {get;set;}
    public string Manager {get;set;}
    public string Id {get;set;}
    public string Name {get;set;}
    public string Version {get;set;}
    public string Utc {get;set;}
    public string Reason {get;set;}
    public DateOnly? ReviewOn {get;set;}
}

internal sealed class BundleEntry(string manager,string source,string id,string name,string installed,string available,string command){
    public string Manager=>manager;
    public string Source=>source;
    public string Id=>id;
    public string Name=>name;
    public string Installed=>installed;
    public string Available=>available;
    public string Command=>command;
}

internal static class UpdateAdvisor {
    static readonly Regex NumericVersion=new(@"\A[vV=]?([0-9]+(?:\.[0-9]+){1,3})\z",RegexOptions.CultureInvariant);
    static readonly Regex Pep440Regex=new(
        @"\A[vV=]?(?:(?<epoch>\d+)!)?(?<rel>\d+(?:\.\d+)*)(?:[-_.]?(?<preType>a|alpha|b|beta|c|rc)[-_.]?(?<preNum>\d*))?(?:[-_.]?post[-_.]?(?<postNum>\d+))?(?:[-_.]?dev[-_.]?(?<devNum>\d+))?(?:\+[A-Za-z0-9._-]+)?\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal readonly record struct Pep440Version(int Epoch,int[] Release,int PreStage,int PreNum,int PostNum,int DevNum):IComparable<Pep440Version>{
        public int CompareTo(Pep440Version other){
            int c=Epoch.CompareTo(other.Epoch);
            if(c!=0)return c;
            int len=Math.Max(Release.Length,other.Release.Length);
            for(int i=0;i<len;i++){
                int a=i<Release.Length?Release[i]:0;
                int b=i<other.Release.Length?other.Release[i]:0;
                if(a!=b)return a.CompareTo(b);
            }
            c=PreStage.CompareTo(other.PreStage);
            if(c!=0)return c;
            c=PreNum.CompareTo(other.PreNum);
            if(c!=0)return c;
            c=PostNum.CompareTo(other.PostNum);
            if(c!=0)return c;
            return DevNum.CompareTo(other.DevNum);
        }
    }

    internal static bool TryParsePep440(string raw,out Pep440Version parsed){
        parsed=default;
        if(!IsKnownVersion(raw))return false;
        var m=Pep440Regex.Match(raw.Trim());
        if(!m.Success)return false;
        int epoch=0;
        if(m.Groups["epoch"].Success&&!int.TryParse(m.Groups["epoch"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out epoch))return false;
        string[] segs=m.Groups["rel"].Value.Split('.');
        if(segs.Length>6)return false;
        var rel=new int[segs.Length];
        for(int i=0;i<segs.Length;i++)
            if(!int.TryParse(segs[i],NumberStyles.None,CultureInfo.InvariantCulture,out rel[i]))return false;
        int preStage=4,preNum=0;
        if(m.Groups["preType"].Success){
            preStage=m.Groups["preType"].Value.ToLowerInvariant() switch{"a" or "alpha"=>1,"b" or "beta"=>2,_=>3};
            if(m.Groups["preNum"].Length>0&&!int.TryParse(m.Groups["preNum"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out preNum))return false;
        }
        int postNum=-1;
        if(m.Groups["postNum"].Success){
            if(!int.TryParse(m.Groups["postNum"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out postNum))return false;
            if(preStage==4)preStage=5;
        }
        int devNum=int.MaxValue;
        if(m.Groups["devNum"].Success){
            if(!int.TryParse(m.Groups["devNum"].Value,NumberStyles.None,CultureInfo.InvariantCulture,out devNum))return false;
            if(preStage==4)preStage=0;
        }
        parsed=new Pep440Version(epoch,rel,preStage,preNum,postNum,devNum);
        return true;
    }

    static bool IsCalVer(int[] rel)=>
        rel.Length>=2 &&
        ((rel[0] is >=2020 and <=2099 && rel[1] is >=1 and <=12) ||
         (rel[0] is >=20 and <=99 && rel[1] is >=1 and <=12 && rel.Length>=3 && rel[2] is >=1 and <=31 && (rel.Length==3 || rel[3]==0)));

    static readonly string[] RiskyMlSdkPrefixes=[
        "torch","ultralytics","protobuf","grpcio","opentelemetry","cupy","cuda","nvidia",
        "tensorflow","jax","onnxruntime","transformers","spacy","scipy","numpy","triton","diffusers"
    ];

    internal static bool IsRiskyMlSdkPackage(string manager,string id){
        if(manager!="pip"||string.IsNullOrWhiteSpace(id))return false;
        string norm=Regex.Replace(id,"[-_.]+","-").ToLowerInvariant();
        foreach(string prefix in RiskyMlSdkPrefixes)
            if(norm==prefix||norm.StartsWith(prefix+"-",StringComparison.Ordinal))return true;
        return false;
    }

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
        bool pythonEco=manager is "pip" or "uv" or "pipx" or "conda";
        var a=ParseVersionParts(installed);
        var b=ParseVersionParts(available);
        if(a!=null&&b!=null){
            if(b.AsSpan().SequenceCompareTo(a)<=0)return "unknown";
            if(pythonEco&&IsCalVer(a)&&IsCalVer(b))return "calver";
            if(a[0]!=b[0])return "major";
            if(a[1]!=b[1])return "minor";
            return "patch";
        }
        if(pythonEco&&TryParsePep440(installed,out var pa)&&TryParsePep440(available,out var pb)){
            if(pb.CompareTo(pa)<=0)return "unknown";
            if(pa.Epoch!=pb.Epoch)return "major";
            bool sameRelease=pa.Release.Length==pb.Release.Length&&pa.Release.AsSpan().SequenceEqual(pb.Release);
            if(sameRelease&&pb.PostNum>pa.PostNum)return "post";
            if(IsCalVer(pa.Release)&&IsCalVer(pb.Release))return "calver";
            int a0=pa.Release.Length>0?pa.Release[0]:0,b0=pb.Release.Length>0?pb.Release[0]:0;
            int a1=pa.Release.Length>1?pa.Release[1]:0,b1=pb.Release.Length>1?pb.Release[1]:0;
            if(a0!=b0)return "major";
            if(a1!=b1)return "minor";
            return "patch";
        }
        return "unknown";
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

    internal static string PreviewCommand(Package pkg){
        if(!UpdateSources.IsValidPackageId(pkg.Manager,pkg.Id)||!Regex.IsMatch(pkg.Id,@"\A(?:[a-zA-Z0-9]|@[a-zA-Z0-9])[a-zA-Z0-9._/-]*\z"))return null;
        return pkg.Manager switch{
            "WinGet" when WinGet.IsValidPackageId(pkg.Id)=>"winget upgrade --id "+pkg.Id+" --exact",
            "npm" when Regex.IsMatch(pkg.Id,@"\A(?:@[a-zA-Z0-9._-]+/)?[a-zA-Z0-9][a-zA-Z0-9._-]*\z")=>"npm update -g -- "+pkg.Id,
            "pip" when string.IsNullOrEmpty(pkg.Environment)=>"python -m pip install --upgrade -- "+pkg.Id,
            _=>null
        };
    }

    internal static int QueueRank(Package pkg){
        if(pkg==null)return 20;
        if(pkg.Manager=="pip"&&string.Equals(pkg.Id,"pip",StringComparison.OrdinalIgnoreCase))return -1;
        int tier=pkg.Manager switch{
            "WinGet" or "Chocolatey"=>0,
            "Scoop" or "Cargo" or "pipx" or "uv" or ".NET" =>4,
            _=>8
        };
        string change=ClassifyVersion(pkg.Installed,pkg.Available,pkg.Manager);
        return tier+(change switch { "patch" or "minor" or "post"=>0, "major"=>2, _=>1 });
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

    readonly struct BundleIdentity(string managerId,string sourceId,string packageId) {
        public string manager=>managerId;
        public string source=>sourceId;
        public string id=>packageId;
    }

    internal static string ExportBundleJson(IEnumerable<Package> packages){
        // A transfer list needs identifiers, not display names or free-form CLI output.
        var list=(packages??[])
            .Select(p=>{
                if(p==null||!UpdateSources.IsKnownSource(p.Manager)||!UpdateSources.IsValidPackageId(p.Manager,p.Id))
                    throw new InvalidDataException();
                string source=p.Manager=="WinGet"?p.Source:p.Manager;
                if(p.Manager=="WinGet"&&!WinGet.IsValidPackageId(source))throw new InvalidDataException();
                return new BundleIdentity(p.Manager,source,p.Id);
            })
            .DistinctBy(p=>p.manager+"|"+p.source+"|"+p.id,StringComparer.OrdinalIgnoreCase)
            .Take(MaxBundleItems+1)
            .OrderBy(p=>p.manager,StringComparer.OrdinalIgnoreCase)
            .ThenBy(p=>p.id,StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if(list.Length>MaxBundleItems)throw new InvalidDataException();
        string json=JsonSerializer.Serialize(new Dictionary<string,object>{
            ["schemaVersion"]=1,
            ["exportedUtc"]=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture),
            ["count"]=list.Length,
            ["packages"]=list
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
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or System.ComponentModel.Win32Exception){
            System.Diagnostics.Debug.WriteLine(e.GetType().Name);
            return [];
        }
    }

    internal static bool Matches(UpdateIgnoreRule rule,Package pkg){
        if(rule==null||pkg==null||!string.Equals(rule.Key,pkg.Key,StringComparison.OrdinalIgnoreCase))return false;
        if(string.IsNullOrEmpty(rule.Version))return true;
        return !string.IsNullOrEmpty(pkg.Available)&&string.Equals(rule.Version,pkg.Available,StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ValidReason(string reason)=>reason==null||reason.Length<=120&&
        reason.All(c=>!char.IsControl(c)&&CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.Format&&c is not ('\\' or '/' or '@'))&&
        !SupportBundle.ContainsSecret(reason);

    internal static bool ReviewDue(DateOnly? date,DateOnly today)=>date is { } day&&day<=today;

    internal void Set(Package pkg,string version=null,string reason=null,int days=0){
        if(!ValidReason(reason)||days is not (0 or 14 or 30 or 90))throw new InvalidDataException();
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
                Reason=string.IsNullOrWhiteSpace(reason)?null:reason.Trim(),
                ReviewOn=days==0?null:DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days),
                Utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)
            });
            if(list.Count>MaxRules)throw new InvalidDataException();
        });
    }

    internal void Review(UpdateIgnoreRule expected,int days){
        if(days is not (0 or 14 or 30 or 90))throw new InvalidDataException();
        Save(list=>{
            var rule=list.SingleOrDefault(r=>r.Key.Equals(expected.Key,StringComparison.OrdinalIgnoreCase));
            if(rule==null||rule.Utc!=expected.Utc||rule.ReviewOn!=expected.ReviewOn||rule.Version!=expected.Version)
                throw new InvalidOperationException();
            rule.ReviewOn=days==0?null:DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days);
            rule.Utc=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);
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
