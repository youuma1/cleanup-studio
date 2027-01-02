using System;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
namespace CleanupStudio;

internal sealed record Game(string source,string name,string path,long bytes,long workshop,long shaders,DateTimeOffset? played,bool partial){
    public Guid id {get;}=Guid.NewGuid();
}
internal sealed record Finding(string source,string category,string path,long bytes,bool partial,bool eligible=false){
    public Guid id {get;}=Guid.NewGuid();
}
internal sealed class GameLibrary(CancellationToken token=default){
    internal readonly List<Game> Games=[];
    readonly HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> steamRoots=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> epicRoots=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> installed=[];
    readonly Dictionary<string,List<Game>> copies=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Guid,ScanEntry> previews=[];
    internal readonly List<Finding> Findings=[];
    internal int skipped;

    internal string Resolve(Guid id)=>Games.SingleOrDefault(g=>g.id==id)?.path??Findings.Single(f=>f.id==id).path;
    void Children(string root,Action<string> visit){
        if(!Local(root))return;
        Read(()=>{foreach(var path in Directory.EnumerateDirectories(root))Read(()=>{
            if(Local(path))visit(path);else skipped++;
        });});
    }
    void Inspect(string source,string category,string path,bool download=false){
        int before=skipped;
        ScanEntry expected=null;
        if(download){
            try{expected=FileGuard.Capture(path,true);}
            catch(Exception e) when(e is not OperationCanceledException){skipped++;return;}
        }
        long bytes=Size(path);
        if(bytes==0&&(category=="Unmatched folders"||before==skipped))return;
        var item=new Finding(source,category,path,bytes,before!=skipped,download&&before==skipped&&bytes>0);
        Findings.Add(item);
        if(item.eligible)previews.Add(item.id,expected);
    }
    static readonly HashSet<string> epicService=new(StringComparer.OrdinalIgnoreCase){"Launcher","DirectXRedist","GamingRepairBot","GameRepairBot",".egstore","EOSOverlay"};
    static readonly HashSet<string> xboxService=new(StringComparer.OrdinalIgnoreCase){"GameSave","SystemAppData",".GamingRoot"};
    static readonly HashSet<string> steamService=new(StringComparer.OrdinalIgnoreCase){"Steamworks Shared","Steam.dll","SteamVR","Steam Controller Configs","Steam Linux Runtime","SteamLinuxRuntime","SteamLinuxRuntime_soldier","SteamLinuxRuntime_sniper","_CommonRedist"};
    internal void Xbox(string root)=>Children(root,path=>{
        if(xboxService.Contains(Path.GetFileName(path)))return;
        var content=Path.Combine(path,"Content");
        if(Local(content)&&File.Exists(Path.Combine(content,"MicrosoftGame.config"))&&
            !File.GetAttributes(Path.Combine(content,"MicrosoftGame.config")).HasFlag(FileAttributes.ReparsePoint))Add("Xbox",null,path);
        else Inspect("Xbox","Unmatched folders",path);
    });
    // Compare against every library before classifying a Workshop subscription.
    internal void Detect(){
        foreach(var root in epicRoots)Children(root,p=>{if(!epicService.Contains(Path.GetFileName(p))&&!seen.Contains(p))Inspect("Epic","Unmatched folders",p);});
        foreach(var apps in steamRoots){
            Children(Path.Combine(apps,"common"),p=>{if(!steamService.Contains(Path.GetFileName(p))&&!seen.Contains(p))Inspect("Steam","Unmatched folders",p);});
            string commonPrefix=Path.Combine(apps,"common")+Path.DirectorySeparatorChar;
            Children(Path.Combine(apps,"workshop","content"),p=>{
                string id=Path.GetFileName(p);
                if(AppId(p)&&!installed.Contains(id)){
                    Inspect("Steam","Orphaned Workshop",p);
                    return;
                }
                // A subscription can live in another library. Only the local copy
                // already includes this directory in its measured workshop bytes.
                if(copies.TryGetValue("Steam:"+id,out var installs)&&
                   installs.Any(g=>g.path.StartsWith(commonPrefix,StringComparison.OrdinalIgnoreCase)))return;
                Inspect("Steam","Steam Workshop",p);
            });
            foreach(var kind in new[]{"temp","downloading"})Children(Path.Combine(apps,kind),p=>
                Inspect("Steam","Pending downloads",p,kind=="downloading"&&AppId(p)&&!Games.Any(g=>Overlaps(g.path,p))));
        }
        foreach(var group in copies.Values.Where(g=>g.Count>1))
            foreach(var g in group)Findings.Add(new(g.source,"Multiple installs",g.path,g.bytes,g.partial));
    }
    static bool AppId(string path)=>Regex.IsMatch(Path.GetFileName(path),@"\A[1-9][0-9]{0,9}\z");
    static bool Overlaps(string a,string b)=>ProtectedPaths.IsUnderRoot(a,b)||ProtectedPaths.IsUnderRoot(b,a);
    static readonly HashSet<string> GpuCaches=new(new[]{"D3DSCache",@"NVIDIA\DXCache",@"NVIDIA\GLCache",@"AMD\DxCache",@"AMD\GLCache"}
        .Select(cache=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),cache)),StringComparer.OrdinalIgnoreCase);
    long Shader(string source,string path){
        if(!Local(path))return 0;
        int before=Findings.Count;
        Inspect(source,"Shader caches",path,true);
        return Findings.Count==before?0:Findings[^1].bytes;
    }
    internal Finding Download(Guid id){
        var item=Findings.Single(x=>x.id==id);
        string parent=Path.GetDirectoryName(item.path);
        bool shader=item.category=="Shader caches";
        bool steam=AppId(item.path)&&steamRoots.Contains(Path.GetDirectoryName(parent))&&
            Path.GetFileName(parent)==(shader?"shadercache":"downloading");
        if(!item.eligible||!previews.ContainsKey(id)||!Local(item.path)||!(steam||shader&&GpuCaches.Contains(item.path))||
            Games.Any(g=>Overlaps(g.path,item.path))||
            Findings.Any(f=>f.id!=id&&Overlaps(item.path,f.path)))throw new InvalidOperationException();
        return item;
    }
    internal void MoveDownload(Guid id,QuarantineStore store,Func<string,bool> excluded,CancellationToken cancel){
        var item=Download(id);
        var processes=GpuCaches.Contains(item.path)?Array.Empty<Process>():Process.GetProcessesByName("steam");
        foreach(var process in processes)process.Dispose();
        if(processes.Length!=0||excluded(item.path))throw new IOException();
        var expected=previews[id];
        previews.Remove(id);
        store.QuarantineDirectory(expected,entry=>{
            if(excluded(entry.Path))throw new IOException();
        },cancel,QuarantineKind.Downloads);
    }
    internal static bool Local(string path)=>!string.IsNullOrWhiteSpace(path)&&Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]")&&
        !path[2..].Contains(':')&&new DriveInfo(path[..3]).DriveType==DriveType.Fixed&&FileGuard.SafeDirectory(path);
    void Read(Action read){
        token.ThrowIfCancellationRequested();
        try{read();}catch(Exception e) when(e is not OperationCanceledException){skipped++;}
    }
    static string Text(string file){
        string dir=Path.GetDirectoryName(file);
        if(!Local(dir))throw new InvalidDataException();
        using var verified=FileGuard.OpenRegularRead(file,allowReplace:true,allowHardLinks:true);
        if(verified.Stream.Length is 0 or >4194304)throw new InvalidDataException();
        using var reader=new StreamReader(verified.Stream,System.Text.Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
        return reader.ReadToEnd();
    }
    sealed class FastSizeEnumerator(string directory,CancellationToken token):FileSystemEnumerator<long>(directory,new EnumerationOptions{
        IgnoreInaccessible=false,RecurseSubdirectories=true,AttributesToSkip=0,ReturnSpecialDirectories=false
    }){
        internal int Skipped;
        bool Accessible(FileAttributes attributes){
            token.ThrowIfCancellationRequested();
            if((attributes&FileAttributes.ReparsePoint)==0&&!FileGuard.IsCloud((uint)attributes))return true;
            Skipped++;
            return false;
        }
        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry)=>Accessible(entry.Attributes);
        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)=>!entry.IsDirectory&&Accessible(entry.Attributes);
        protected override long TransformEntry(ref FileSystemEntry entry)=>entry.Length;
        protected override bool ContinueOnError(int error){Skipped++;return true;}
    }
    static (long bytes,int skipped) MeasurePath(string path,CancellationToken token){
        int localSkipped=0;
        long total=0;
        try{
            token.ThrowIfCancellationRequested();
            // Optional Workshop roots can be absent. Access errors make the size partial.
            if(!FileGuard.ExistsForRecovery(path))return (0,0);
            if(!Local(path))return (0,1);
            using var en=new FastSizeEnumerator(path,token);
            while(en.MoveNext())total+=en.Current;
            localSkipped+=en.Skipped;
        }catch(Exception e) when(e is not OperationCanceledException){
            localSkipped++;
        }
        return (total,localSkipped);
    }
    long Size(string path){
        var (bytes,s)=MeasurePath(path,token);
        skipped+=s;
        return bytes;
    }
    readonly record struct PendingGame(string Source,string Name,string Path,string Apps,string Id,long Last);
    void AddBatch(List<PendingGame> candidates){
        if(candidates.Count==0)return;
        var active=new List<PendingGame>(candidates.Count);
        foreach(var c in candidates){
            if(!Local(c.Path))continue;
            string norm=Path.TrimEndingDirectorySeparator(Path.GetFullPath(c.Path));
            if(norm.Length<=3||!seen.Add(norm))continue;
            if(c.Apps!=null)installed.Add(c.Id);
            if(c.Source!="Custom"&&Utility(c.Name,c.Id))continue;
            active.Add(c with{Path=norm});
        }
        if(active.Count==0)return;
        var results=new (long Bytes,long Workshop,int Skipped)[active.Count];
        void Measure(int i){
            token.ThrowIfCancellationRequested();
            var c=active[i];
            var (bytes,errors)=MeasurePath(c.Path,token);
            var (workshop,workshopErrors)=c.Apps==null?(0L,0):MeasurePath(Path.Combine(c.Apps,"workshop","content",c.Id),token);
            results[i]=(bytes,workshop,errors+workshopErrors);
        }
        if(active.Count==1)Measure(0);
        else Parallel.For(0,active.Count,new ParallelOptions{
            CancellationToken=token,MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount,2,6)
        },Measure);
        for(int i=0;i<active.Count;i++){
            var c=active[i];
            var r=results[i];
            int errorsBefore=skipped;
            skipped+=r.Skipped;
            long shaders=c.Apps==null?0:Shader(c.Source,Path.Combine(c.Apps,"shadercache",c.Id));
            Games.Add(new(c.Source,string.IsNullOrWhiteSpace(c.Name)?Path.GetFileName(c.Path):c.Name,c.Path,r.Bytes,r.Workshop,shaders,
                c.Last>0&&c.Last<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()?DateTimeOffset.FromUnixTimeSeconds(c.Last):null,errorsBefore!=skipped));
            if(c.Source!="Custom"){
                var key=c.Source+":"+(c.Id??Games[^1].name);
                if(!copies.TryGetValue(key,out var group))copies[key]=group=[];
                group.Add(Games[^1]);
            }
        }
    }
    static readonly (string label,string key,string path,string title)[] RegistryGames=[("GOG",@"GOG.com\Games","path","gameName"),("Ubisoft",@"Ubisoft\Launcher\Installs","InstallDir","DisplayName"),("EA",@"EA Games","Install Dir","DisplayName")];
    static readonly string[] UtilityPrefixes=["Steamworks Common Redistributables","Wallpaper Engine","Steam Linux Runtime","Proton","Discord","SteamVR","Steam Controller Configs"];
    internal static bool Utility(string name,string id)=>id is "228980" or "431960" ||
        UtilityPrefixes.Any(prefix=>name?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    void Add(string source,string name,string path)=>AddBatch([new(source,name,path,null,null,0)]);
    // Parse the entire KeyValues document before trusting any path.
    static List<(string key,string value)> Fields(string file){
        string text=Text(file);
        int i=0;
        var fields=new List<(string,string)>();
        void Skip(){
            while(i<text.Length){
                if(char.IsWhiteSpace(text[i])){i++;continue;}
                if(text[i]!='/'||i+1>=text.Length||text[i+1]!='/')break;
                while(i<text.Length&&text[i]!='\n')i++;
            }
        }
        string Quoted(){
            Skip();
            if(i>=text.Length||text[i++]!='"')throw new InvalidDataException();
            var value=new System.Text.StringBuilder();
            while(i<text.Length){
                char c=text[i++];
                if(c=='"')return value.ToString();
                if(c=='\\'&&i<text.Length&&text[i] is '\\' or '"')c=text[i++];
                if(char.IsControl(c))throw new InvalidDataException();
                value.Append(c);
            }
            throw new InvalidDataException();
        }
        void Object(int depth,string parent){
            if(depth>32)throw new InvalidDataException();
            while(true){
                Skip();
                if(i==text.Length){if(depth==0)return;throw new InvalidDataException();}
                if(text[i]=='}'){if(depth==0)throw new InvalidDataException();i++;return;}
                string key=Quoted().ToLowerInvariant();
                Skip();
                if(i<text.Length&&text[i]=='{'){i++;Object(depth+1,key);continue;}
                string value=Quoted();
                if(depth==0||depth==1&&parent is "appstate" or "libraryfolders"||
                    depth==2&&int.TryParse(parent,out _)&&key=="path")fields.Add((key,value));
            }
        }
        Object(0,"");
        return fields;
    }
    static Dictionary<string,long> ReadSteamLocalConfigLastPlayed(string steamRoot,CancellationToken token){
        var result=new Dictionary<string,long>(StringComparer.Ordinal);
        string userData=Path.Combine(steamRoot,"userdata");
        if(!Local(userData))return result;
        long nowUnix=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        try{
            foreach(var accountDir in Directory.EnumerateDirectories(userData)){
                token.ThrowIfCancellationRequested();
                if(!Local(accountDir))continue;
                string cfgDir=Path.Combine(accountDir,"config");
                if(!Local(cfgDir))continue;
                string cfgPath=Path.Combine(cfgDir,"localconfig.vdf");
                if(!File.Exists(cfgPath))continue;
                try{
                    using var verified=FileGuard.OpenRegularRead(cfgPath,allowReplace:true,allowHardLinks:true);
                    if(verified.Stream.Length is 0 or >16*1024*1024)continue;
                    using var reader=new StreamReader(verified.Stream,System.Text.Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
                    string text=reader.ReadToEnd();
                    ParseSteamLocalConfigLastPlayed(text,nowUnix,result);
                }catch(Exception e) when(e is not OperationCanceledException){}
            }
        }catch(Exception e) when(e is not OperationCanceledException){}
        return result;
    }
    internal static void ParseSteamLocalConfigLastPlayed(string text,long nowUnix,Dictionary<string,long> dest){
        int i=0;
        var path=new List<string>(12);
        void Skip(){
            while(i<text.Length){
                if(char.IsWhiteSpace(text[i])){i++;continue;}
                if(text[i]!='/'||i+1>=text.Length||text[i+1]!='/')break;
                while(i<text.Length&&text[i]!='\n')i++;
            }
        }
        bool TryQuoted(out string value){
            value=null;
            Skip();
            if(i>=text.Length||text[i]!='"')return false;
            i++;
            var sb=new System.Text.StringBuilder();
            while(i<text.Length){
                char c=text[i++];
                if(c=='"'){value=sb.ToString();return true;}
                if(c=='\\'&&i<text.Length){
                    char esc=text[i++];
                    sb.Append(esc switch{'n'=>'\n','t'=>'\t','\\'=>'\\','"'=>'"',_=>esc});
                    continue;
                }
                sb.Append(c);
            }
            return false;
        }
        bool IsAppsContext(){
            if(path.Count<5)return false;
            string appId=path[^1];
            if(appId.Length==0||appId.Length>10)return false;
            for(int k=0;k<appId.Length;k++)if(appId[k]<'0'||appId[k]>'9')return false;
            return path[^2]=="apps"&&path[^3]=="steam"&&path[^4]=="valve"&&path[^5]=="software";
        }
        while(i<text.Length){
            Skip();
            if(i>=text.Length)break;
            if(text[i]=='}'){
                i++;
                if(path.Count>0)path.RemoveAt(path.Count-1);
                continue;
            }
            if(!TryQuoted(out string key))break;
            string low=key.ToLowerInvariant();
            Skip();
            if(i<text.Length&&text[i]=='{'){
                i++;
                if(path.Count>=32)break;
                path.Add(low);
                continue;
            }
            if(!TryQuoted(out string val))break;
            if(low=="lastplayed"&&IsAppsContext()&&
               long.TryParse(val,System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out long ts)&&
               ts>0&&ts<=nowUnix){
                string appId=path[^1];
                if(!dest.TryGetValue(appId,out long existing)||ts>existing)dest[appId]=ts;
            }
        }
    }
    internal void Steam(string root){
        if(!Local(root))return;
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase){root};
        var localPlayed=ReadSteamLocalConfigLastPlayed(root,token);
        var vdf=Path.Combine(root,"steamapps","libraryfolders.vdf");
        if(File.Exists(vdf))Read(()=>{foreach(var (key,value) in Fields(vdf))if(key=="path"||int.TryParse(key,out _)&&value.Contains(':'))roots.Add(value);});
        var pending=new List<PendingGame>();
        foreach(var folder in roots)Read(()=>{
            var apps=Path.Combine(folder,"steamapps");
            if(!Local(apps)||!steamRoots.Add(Path.GetFullPath(apps)))return;
            foreach(var file in Directory.EnumerateFiles(apps,"appmanifest_*.acf"))Read(()=>{
                var data=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var (k,v) in Fields(file))data[k]=v;
                string id=data["appid"],dir=data["installdir"];
                if(!Regex.IsMatch(id,@"\A[0-9]{1,10}\z")||Path.GetFileName(file)!="appmanifest_"+id+".acf"||
                    dir.Length==0||dir.IndexOfAny(Path.GetInvalidFileNameChars())>=0||dir.TrimEnd(' ','.')!=dir)throw new InvalidDataException();
                if(!long.TryParse(data.GetValueOrDefault("lastplayed"),System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out long last))last=0;
                if(localPlayed.TryGetValue(id,out long cfgLast)&&cfgLast>last)last=cfgLast;
                pending.Add(new("Steam",data["name"],Path.Combine(apps,"common",dir),apps,id,last));
            });
        });
        AddBatch(pending);
    }
    internal void Epic(string folder){
        if(!Local(folder))return;
        var pending=new List<PendingGame>();
        foreach(var file in Directory.EnumerateFiles(folder,"*.item"))Read(()=>{
            using var doc=JsonDocument.Parse(Text(file),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});
            var item=doc.RootElement;
            if(item.TryGetProperty("bIsIncompleteInstall",out var incomplete)&&incomplete.GetBoolean())return;
            var path=item.GetProperty("InstallLocation").GetString();
            if(!Local(path))return;
            var parent=Directory.GetParent(Path.TrimEndingDirectorySeparator(path));
            if(parent?.Parent!=null&&(parent.Name.Contains("Epic",StringComparison.OrdinalIgnoreCase)||
                parent.Name.Contains("Games",StringComparison.OrdinalIgnoreCase)))epicRoots.Add(parent.FullName);
            pending.Add(new("Epic",item.GetProperty("DisplayName").GetString(),path,null,item.TryGetProperty("AppName",out var key)?key.GetString():null,0));
        });
        AddBatch(pending);
    }
    internal object Scan(string[] folders){
        void ReadSteamPath(RegistryKey hive,string value){
            using var steam=hive.OpenSubKey(@"Software\Valve\Steam");
            Steam(steam?.GetValue(value) as string);
        }
        Read(()=>ReadSteamPath(Registry.CurrentUser,"SteamPath"));
        Read(()=>Steam(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")));
        Read(()=>Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),@"Epic\EpicGamesLauncher\Data\Manifests")));
        var extraPending=new List<PendingGame>();
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            Read(()=>ReadSteamPath(hive,"InstallPath"));
            foreach(var (label,key,path,title) in RegistryGames)Read(()=>{
                using var parent=hive.OpenSubKey(@"SOFTWARE\"+key);
                if(parent!=null)foreach(var k in parent.GetSubKeyNames())Read(()=>{
                    using var game=parent.OpenSubKey(k);
                    if(game!=null)extraPending.Add(new(label,game.GetValue(title) as string,game.GetValue(path) as string,null,null,0));
                });
            });
        }
        Read(()=>{
            foreach(var drive in DriveInfo.GetDrives())Read(()=>{
                if(drive.DriveType!=DriveType.Fixed)return;
                Xbox(Path.Combine(drive.Name,"XboxGames"));
                epicRoots.Add(Path.Combine(drive.Name,"Epic Games"));
            });
        });
        epicRoots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Epic Games"));
        foreach(var folder in folders)extraPending.Add(new("Custom",null,folder,null,null,0));
        AddBatch(extraPending);
        Detect();
        long gpu=0;
        foreach(var cache in GpuCaches)Read(()=>gpu+=Shader("GPU",cache));
        return new Dictionary<string,object>{["games"]=Games,["findings"]=Findings,["gpu"]=gpu,["skipped"]=skipped,["folders"]=folders};
    }
}