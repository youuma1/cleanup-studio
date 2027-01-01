using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Threading;
using Microsoft.Win32;

namespace CleanupStudio;

internal static class PackageConfigAudit {
    internal sealed record ManagerConfigSummary(
        [property: JsonPropertyName("manager")] string Manager,
        [property: JsonPropertyName("detected")] bool Detected,
        [property: JsonPropertyName("sources")] string[] Sources,
        [property: JsonPropertyName("cacheBytes")] long CacheBytes,
        [property: JsonPropertyName("secretsRedacted")] bool SecretsRedacted){
        [JsonPropertyName("settings")] public string[] Settings {get;init;}=[];
        [JsonPropertyName("sourcesAvailable")] public bool SourcesAvailable {get;init;}=true;
        [JsonPropertyName("installMode")] public string InstallMode {get;init;}="unavailable";
    }

    static string ReadLocal(string path){
        try{
            if(!FileGuard.IsAbsoluteDrivePath(path))return "";
            using var file=FileGuard.OpenRegularRead(path);
            if(file.Stream.Length is <=0 or >256*1024)return "";
            using var reader=new StreamReader(file.Stream);
            return reader.ReadToEnd();
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){return "";}
    }

    internal static ManagerConfigSummary[] InspectLocal(bool privacy,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var choco=Environment.GetEnvironmentVariable("ChocolateyInstall");
        var scoop=Environment.GetEnvironmentVariable("SCOOP");
        if(!FileGuard.IsAbsoluteDrivePath(choco))choco=Path.Combine(common,"chocolatey");
        if(!FileGuard.IsAbsoluteDrivePath(scoop))scoop=Path.Combine(profile,"scoop");
        ManagerConfigSummary winget;
        try{
            using var policy=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\AppInstaller",false);
            winget=InspectWinGet(local,name=>policy?.GetValue(name));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){
            winget=InspectWinGet(local);
        }
        return [
            winget,
            ParseChocolateyConfig(ReadLocal(Path.Combine(choco,@"config\chocolatey.config")),CacheBytes(Path.Combine(choco,"cache"),token)),
            InspectScoop(scoop,privacy,token)
        ];
    }

    internal static ManagerConfigSummary InspectWinGet(string local,Func<string,object> policy=null){
        if(!FileGuard.IsAbsoluteDrivePath(local))
            return ParseWinGet("","",policy);
        string packaged=Path.Combine(local,@"Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState");
        string settings=ReadLocal(Path.Combine(packaged,"settings.json"));
        if(settings.Length!=0)return ParseWinGet(settings,"",policy) with {InstallMode="packaged"};
        string unpackaged=Path.Combine(local,@"Microsoft\WinGet\Settings");
        string state=Path.Combine(unpackaged,"defaultState");
        settings=ReadLocal(Path.Combine(state,"settings.json"));
        if(settings.Length==0)settings=ReadLocal(Path.Combine(unpackaged,"settings.json"));
        string sources=ReadLocal(Path.Combine(state,"user_sources"));
        return ParseWinGet(settings,sources,policy) with {
            InstallMode=settings.Length!=0||sources.Length!=0?"unpackaged":"unavailable"
        };
    }

    internal static ManagerConfigSummary ParseWinGet(string json,string localSources,Func<string,object> policy=null){
        var flags=new List<string>();
        bool parsed=false;
        if(json is {Length:>0 and <=262144}){
            try{
                using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true,MaxDepth=16,AllowDuplicateProperties=false});
                var root=doc.RootElement;
                parsed=root.ValueKind==JsonValueKind.Object;
                if(parsed&&root.TryGetProperty("source",out var source)&&source.ValueKind==JsonValueKind.Object&&
                    source.TryGetProperty("autoUpdateIntervalInMinutes",out var interval)&&interval.ValueKind==JsonValueKind.Number&&
                    interval.TryGetInt32(out int minutes)&&minutes>=0)
                    flags.Add(FormattableString.Invariant($"source.autoUpdateIntervalInMinutes = {minutes}"));
                foreach(string key in new[]{"experimentalFeatures","visual","network"}){
                    if(parsed&&root.TryGetProperty(key,out var group)&&group.ValueKind==JsonValueKind.Object)
                        flags.Add(key+" = "+group.EnumerateObject().Count().ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }catch(JsonException e){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
        }
        var sources=new List<string>();
        // Only accept the narrow sequence emitted by WinGet. Never return user-provided strings.
        if(localSources is {Length:>0 and <=262144}){
            string name=null;
            bool? disabled=null;
            void Add(){
                if(name==null||disabled==null||sources.Count>=32)return;
                string label=name is "winget" or "msstore" or "winget-font"?name:
                    "#"+(sources.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                sources.Add(label+(disabled.Value?" (−)":" (+)"));
            }
            using var reader=new StringReader(localSources);
            if(reader.ReadLine()?.Trim()=="Sources:"){
                while(reader.ReadLine() is {} line){
                    line=line.Trim();
                    if(line.StartsWith("- Name:",StringComparison.Ordinal)){
                        Add();
                        name=line[7..].Trim().Trim('"','\'');
                        disabled=null;
                    }else if(line.StartsWith("IsTombstone:",StringComparison.Ordinal))
                        disabled=bool.TryParse(line[12..].Trim(),out bool b)?b:null;
                }
                Add();
            }
        }
        foreach(string key in new[]{"EnableDefaultSource","EnableMicrosoftStoreSource","EnableSettings","EnableExperimentalFeatures"}){
            if(policy?.Invoke(key) is int value&&value is 0 or 1)
                flags.Add("policy."+key+(value==0?" = 0":" = 1"));
        }
        return new("WinGet",parsed||sources.Count>0||flags.Count>0,sources.ToArray(),0,true){
            Settings=flags.ToArray(),SourcesAvailable=sources.Count>0
        };
    }

    internal static ManagerConfigSummary ParseChocolateyConfig(string xmlContent,long cacheBytes=0){
        if(string.IsNullOrWhiteSpace(xmlContent)||xmlContent.Length>256*1024)
            return new("Chocolatey",false,[],cacheBytes,false);
        var sources=new List<string>();
        bool redacted=false;
        try{
            using var reader=XmlReader.Create(new StringReader(xmlContent),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=256*1024});
            while(reader.Read()){
                if(reader.NodeType!=XmlNodeType.Element)continue;
                if(reader.LocalName.Equals("apiKey",StringComparison.OrdinalIgnoreCase))redacted=true;
                if(!reader.LocalName.Equals("source",StringComparison.OrdinalIgnoreCase)||sources.Count>=32)continue;
                string id=reader.GetAttribute("id")??"";
                bool disabled=string.Equals(reader.GetAttribute("disabled"),"true",StringComparison.OrdinalIgnoreCase);
                redacted=true; // Source URLs and credentials are omitted by design.
                string label=id=="chocolatey"?id:"#"+(sources.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if(disabled)label+=" (−)";
                sources.Add(label);
            }
            return new("Chocolatey",true,sources.ToArray(),Math.Max(0,cacheBytes),redacted);
        }catch(XmlException){
            return new("Chocolatey",false,[],Math.Max(0,cacheBytes),redacted);
        }
    }

    internal static ManagerConfigSummary InspectScoop(string scoopRoot,bool privacy=false,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(scoopRoot)||!Directory.Exists(scoopRoot)||!FileGuard.SafeDirectory(scoopRoot))
            return new("Scoop",false,[],0,false);
        var buckets=new List<string>();
        string bucketsDir=Path.Combine(scoopRoot,"buckets");
        if(Directory.Exists(bucketsDir)&&FileGuard.SafeDirectory(bucketsDir)){
            try{
                foreach(string d in Directory.EnumerateDirectories(bucketsDir).Take(32)){
                    token.ThrowIfCancellationRequested();
                    string name=Path.GetFileName(d);
                    buckets.Add(privacy&&name is not ("main" or "extras" or "versions" or "nerd-fonts")?
                        "#"+(buckets.Count+1).ToString(System.Globalization.CultureInfo.InvariantCulture):
                        SupportBundle.ScrubSecrets(SupportDiagnostics.DisplayLine(name)));
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
        }
        return new("Scoop",true,buckets.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(),CacheBytes(Path.Combine(scoopRoot,"cache"),token),false);
    }

    static long CacheBytes(string cacheDir,CancellationToken token){
        long cacheBytes=0;
        if(Directory.Exists(cacheDir)&&FileGuard.SafeDirectory(cacheDir)){
            try{
                foreach(string f in Directory.EnumerateFiles(cacheDir).Take(512)){
                    token.ThrowIfCancellationRequested();
                    var item=new FileInfo(f);
                    if((item.Attributes&FileAttributes.ReparsePoint)==0)cacheBytes+=item.Length;
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
        }
        return cacheBytes;
    }
}
