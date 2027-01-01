using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CleanupStudio;

internal static class SupportDiagnostics {
    internal sealed class SourceEntry(string name,string status,string reason=null,string location=null){
        public string Name=>name;
        public string Status=>status;
        public string Reason=>reason;
        public string Location=>location;
    }
    internal sealed class Report(string version,string os,string arch,string osArch,string distribution,string storageMode,SourceEntry[] sources){
        public string Version=>version;
        public string Os=>os;
        public string Arch=>arch;
        public string OsArch=>osArch;
        public string Distribution=>distribution;
        public string StorageMode=>storageMode;
        public SourceEntry[] Sources=>sources;
    }

    static readonly HashSet<string> AllowedSources=new(StringComparer.Ordinal){
        "WinGet","npm","Skills","uv","pip","Chocolatey",".NET","GitHub CLI","Scoop","PowerShell","PowerShell 7","VS Code","VS Code Insiders","Cursor","VSCodium","Windsurf","Cargo","rustup","pnpm","Yarn","pipx","conda","Poetry","Bun","Deno","Go","vcpkg","RubyGems","Composer","GitHub Releases"
    };
    static readonly HashSet<string> AllowedReasons=new(StringComparer.Ordinal){
        "NotInstalled","MissingNpmCli","MissingSkills","NoGlobalTools","NoGlobalPackages","NoExtensions","NoUserModules",
        "CargoOnDemand","Partial","Failed","TimedOut"
    };
    static readonly HashSet<string> AllowedLocations=new(StringComparer.Ordinal){
        "standard","nvm","fnm","volta","scoop","dotnet-root","venv","cargo-home","chocolatey-env","pnpm-home","bun-install","php-home","composer-home","uv-env","conda","vcpkg-root","deno-install","gopath"
    };
    static readonly HashSet<string> ReservedWords=new(StringComparer.OrdinalIgnoreCase){
        "Cleanup","Studio","Windows","OS","Lite","Standalone","Unpacked","Portable","Standard","Sources",
        "found","not_found","partial","error","x64","arm64","x86","WinGet","npm","Skills","uv","pip",
        "Chocolatey","Scoop","PowerShell","Code","Insiders","Cursor","VSCodium","Windsurf","Cargo","rustup","pnpm","Yarn","pipx","conda","Poetry","Bun","Deno","Go","vcpkg","RubyGems","Composer","ok","no","id",
        "schemaVersion","mode","version","distribution","storageMode","arch","osArch","name","status","reason","location","support","diagnostics"
    };

    static string SanitizeReason(string value)=>value!=null&&AllowedReasons.Contains(value)?value:null;
    static string SanitizeLocation(string value)=>value!=null&&AllowedLocations.Contains(value)?value:null;
    static string SanitizeDistribution(string value)=>value is "Lite" or "Standalone" or "Unpacked"?value:"Unpacked";
    static string SanitizeVersion(string value)=>!string.IsNullOrWhiteSpace(value)&&Regex.IsMatch(value.Trim(),@"\A\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]{1,32})?\z")?value.Trim():"0.0.0";

    internal static Report Collect(
        string version,
        string distribution,
        bool portable,
        IReadOnlyDictionary<string,string> lastSourceErrors=null,
        UpdateSources.ProbeEnv env=null,
        bool? winGetAvailable=null){
        env??=UpdateSources.ProbeEnv.Current();
        bool hasWinGet=winGetAvailable??(WinGet.PathToExe!=null);
        var entries=new List<SourceEntry>(AllowedSources.Count);

        SourceEntry Build(string name,bool found,string probeReason,string location){
            if(!AllowedSources.Contains(name))throw new InvalidOperationException("Unexpected source");
            string safeLoc=found?SanitizeLocation(location):null;
            if(!found)return new(name,"not_found",SanitizeReason(probeReason)??"NotInstalled",null);
            string err=lastSourceErrors!=null&&lastSourceErrors.TryGetValue(name,out var rawErr)?SanitizeReason(rawErr):null;
            if(err=="Partial")return new(name,"partial","Partial",safeLoc);
            if(err is "Failed" or "TimedOut")return new(name,"error",err,safeLoc);
            return new(name,"found",SanitizeReason(probeReason),safeLoc);
        }

        entries.Add(Build("WinGet",hasWinGet,hasWinGet?null:"NotInstalled",hasWinGet?"standard":null));
        foreach(var probe in UpdateSources.Probe(env))
            entries.Add(Build(probe.Name,probe.Tool!=null,probe.Reason,probe.Location));

        return new(
            SanitizeVersion(version),
            "Windows "+Environment.OSVersion.Version.ToString(3),
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            SanitizeDistribution(distribution),
            portable?"Portable":"Standard",
            entries.ToArray());
    }

    static readonly Regex UserDirWithRest=new(@"\b[A-Za-z]:[\\/]Users[\\/][^\\/\r\n""'<>|]+(?=[\\/])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex UserDirBare=new(@"\b[A-Za-z]:[\\/]Users[\\/][^\\/\s""'<>|]+",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex UncHostPattern=new(@"(?<![\w:\\/])\\\\(?![?.]\\)[^\\/\s""'<>|]+(?=\\)",RegexOptions.CultureInvariant);
    static readonly Regex UrlPattern=new(@"https?://[^\s""'<>]+",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex Ipv4Pattern=new(@"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b",RegexOptions.CultureInvariant);

    static string ReplaceToken(string text,string token,string replacement){
        if(string.IsNullOrWhiteSpace(token))return text;
        string trimmed=token.Trim();
        if(trimmed.Length<2||ReservedWords.Contains(trimmed))return text;
        return Regex.Replace(text,@"(?i)(?<![\p{L}\p{N}_])"+Regex.Escape(trimmed)+@"(?![\p{L}\p{N}_])",replacement);
    }

    // For single-line display only. Never change the identity used for an operation.
    internal static string DisplayLine(string text){
        if(string.IsNullOrEmpty(text))return "";
        return Regex.Replace(WinGet.Escape.Replace(text,""),@"[\p{Cc}\p{Cf}]"," ");
    }

    internal static string CsvCell(string raw){
        string s=DisplayLine(raw);
        if(s.TrimStart() is ['=' or '+' or '-' or '@',..] || raw is ['\t' or '\r' or '\n',..])s="'"+s;
        return s.IndexOfAny([',','"'])>=0 ? "\""+s.Replace("\"","\"\"")+"\"" : s;
    }

    internal static string MaskPaths(string text,UpdateSources.ProbeEnv env=null,string userName=null,string machineName=null,bool maskTokens=true){
        if(string.IsNullOrEmpty(text))return "";
        env??=UpdateSources.ProbeEnv.Current();
        userName??=Environment.UserName;
        machineName??=Environment.MachineName;
        var pairs=new (string Path,string Token)[]{
            (env.Var("TEMP"),"%TEMP%"),
            (env.Var("TMP"),"%TEMP%"),
            (env.Local,"%LOCALAPPDATA%"),
            (env.Roaming,"%APPDATA%"),
            (env.Documents,@"%USERPROFILE%\Documents"),
            (env.Home,"%USERPROFILE%"),
            (env.Programs,"%ProgramFiles%"),
            (env.ProgramData,"%ProgramData%")
        }.Where(p=>!string.IsNullOrWhiteSpace(p.Path))
         .OrderByDescending(p=>p.Path.Length)
         .ToArray();
        string output=text;
        foreach(var (path,token) in pairs){
            string trimmed=path.TrimEnd('\\','/');
            if(trimmed.Length<3)continue;
            output=output.Replace(trimmed,token,StringComparison.OrdinalIgnoreCase);
            string slashed=trimmed.Replace('\\','/');
            if(slashed!=trimmed)output=output.Replace(slashed,token,StringComparison.OrdinalIgnoreCase);
        }
        output=UserDirWithRest.Replace(output,"%USERPROFILE%");
        output=UserDirBare.Replace(output,"%USERPROFILE%");
        output=UncHostPattern.Replace(output,@"\\<host>");
        output=UrlPattern.Replace(output,"<url>");
        output=Ipv4Pattern.Replace(output,"<ip>");
        if(maskTokens){
            output=ReplaceToken(output,userName,"%USERNAME%");
            output=ReplaceToken(output,machineName,"%COMPUTERNAME%");
        }
        return output;
    }

    internal static string FormatText(Report report,UpdateSources.ProbeEnv env=null,string userName=null,string machineName=null){
        var sb=new StringBuilder(512);
        sb.AppendLine(CultureInfo.InvariantCulture,$"Cleanup Studio {report.Version} ({report.Distribution}, {report.StorageMode})");
        sb.AppendLine(CultureInfo.InvariantCulture,$"OS: {report.Os} ({report.Arch}, OS {report.OsArch})");
        sb.AppendLine("Sources:");
        foreach(var s in report.Sources){
            sb.Append("- ").Append(s.Name).Append(": ").Append(s.Status);
            if(!string.IsNullOrEmpty(s.Reason))sb.Append(" [").Append(s.Reason).Append(']');
            if(!string.IsNullOrEmpty(s.Location))sb.Append(" (").Append(s.Location).Append(')');
            sb.AppendLine();
        }
        return MaskPaths(sb.ToString().TrimEnd(),env,userName,machineName,maskTokens:false);
    }

    internal static string FormatJson(Report report,UpdateSources.ProbeEnv env=null,string userName=null,string machineName=null){
        string json=JsonSerializer.Serialize(new Dictionary<string,object>{
            ["schemaVersion"]=1,["mode"]="support-diagnostics",["version"]=report.Version,
            ["distribution"]=report.Distribution,["storageMode"]=report.StorageMode,
            ["os"]=report.Os,["arch"]=report.Arch,["osArch"]=report.OsArch,
            ["sources"]=report.Sources
        },JsonSerializerOptions.Web);
        return MaskPaths(json,env,userName,machineName,maskTokens:false);
    }
}
