using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Win32;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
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
        var expected=download?FileGuard.Capture(path,true):null;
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
            Children(Path.Combine(apps,"workshop","content"),p=>{
                if(AppId(p)&&!installed.Contains(Path.GetFileName(p)))Inspect("Steam","Orphaned Workshop",p);
                else if(!Games.Any(g=>g.path.StartsWith(Path.Combine(apps,"common")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                    &&copies.GetValueOrDefault("Steam:"+Path.GetFileName(p))?.Contains(g)==true))Inspect("Steam","Steam Workshop",p);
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
            if(!entry.Directory){
                using var check=File.Open(entry.Path,FileMode.Open,FileAccess.Read,FileShare.None);
            }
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
    long Size(string path){
        if(!Directory.Exists(path))return 0;
        if(!Local(path)){skipped++;return 0;}
        long total=0;
        var stack=new Stack<DirectoryInfo>();
        stack.Push(new(path));
        while(stack.TryPop(out var dir))Read(()=>{
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            foreach(var entry in dir.EnumerateFileSystemInfos()){
                token.ThrowIfCancellationRequested();
                if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                if(entry is DirectoryInfo sub)stack.Push(sub);
                else total+=((FileInfo)entry).Length;
            }
        });
        return total;
    }
    static readonly (string label,string key,string path,string title)[] RegistryGames=[("GOG",@"GOG.com\Games","path","gameName"),("Ubisoft",@"Ubisoft\Launcher\Installs","InstallDir","DisplayName"),("EA",@"EA Games","Install Dir","DisplayName")];
    static readonly string[] UtilityPrefixes=["Steamworks Common Redistributables","Wallpaper Engine","Steam Linux Runtime","Proton","Discord","SteamVR","Steam Controller Configs"];
    internal static bool Utility(string name,string id)=>id is "228980" or "431960" ||
        UtilityPrefixes.Any(prefix=>name?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    void Add(string source,string name,string path,string apps=null,string id=null,long last=0){
        if(!Local(path))return;
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(path.Length<=3||!seen.Add(path))return;
        if(apps!=null)installed.Add(id);
        if(source!="Custom"&&Utility(name,id))return;
        int errors=skipped;
        long bytes=Size(path);
        long workshop=apps==null?0:Size(Path.Combine(apps,"workshop","content",id));
        long shaders=apps==null?0:Shader(source,Path.Combine(apps,"shadercache",id));
        Games.Add(new(source,string.IsNullOrWhiteSpace(name)?Path.GetFileName(path):name,path,bytes,workshop,shaders,
            last>0&&last<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()?DateTimeOffset.FromUnixTimeSeconds(last):null,errors!=skipped));
        if(source!="Custom"){
            var key=source+":"+(id??Games[^1].name);
            if(!copies.TryGetValue(key,out var group))copies[key]=group=[];
            group.Add(Games[^1]);
        }
    }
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
    internal void Steam(string root){
        if(!Local(root))return;
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase){root};
        var vdf=Path.Combine(root,"steamapps","libraryfolders.vdf");
        if(File.Exists(vdf))Read(()=>{foreach(var (key,value) in Fields(vdf))if(key=="path"||int.TryParse(key,out _)&&value.Contains(':'))roots.Add(value);});
        foreach(var folder in roots)Read(()=>{
            var apps=Path.Combine(folder,"steamapps");
            if(!Local(apps)||!steamRoots.Add(Path.GetFullPath(apps)))return;
            foreach(var file in Directory.EnumerateFiles(apps,"appmanifest_*.acf"))Read(()=>{
                var data=Fields(file).ToDictionary(x=>x.key,x=>x.value);
                string id=data["appid"],dir=data["installdir"];
                if(!Regex.IsMatch(id,@"\A[0-9]{1,10}\z")||Path.GetFileName(file)!="appmanifest_"+id+".acf"||
                    dir.Length==0||dir.IndexOfAny(Path.GetInvalidFileNameChars())>=0||dir.TrimEnd(' ','.')!=dir)throw new InvalidDataException();
                if(!long.TryParse(data.GetValueOrDefault("lastplayed"),System.Globalization.NumberStyles.Integer,System.Globalization.CultureInfo.InvariantCulture,out long last))last=0;
                Add("Steam",data["name"],Path.Combine(apps,"common",dir),apps,id,last);
            });
        });
    }
    internal void Epic(string folder){
        if(!Local(folder))return;
        foreach(var file in Directory.EnumerateFiles(folder,"*.item"))Read(()=>{
            using var doc=JsonDocument.Parse(Text(file),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=32});
            var item=doc.RootElement;
            if(item.TryGetProperty("bIsIncompleteInstall",out var incomplete)&&incomplete.GetBoolean())return;
            var path=item.GetProperty("InstallLocation").GetString();
            if(!Local(path))return;
            var parent=Directory.GetParent(Path.TrimEndingDirectorySeparator(path));
            if(parent?.Parent!=null&&(parent.Name.Contains("Epic",StringComparison.OrdinalIgnoreCase)||
                parent.Name.Contains("Games",StringComparison.OrdinalIgnoreCase)))epicRoots.Add(parent.FullName);
            Add("Epic",item.GetProperty("DisplayName").GetString(),path,id:item.TryGetProperty("AppName",out var key)?key.GetString():null);
        });
    }
    internal object Scan(string[] folders){
        Read(()=>Steam(Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string));
        Read(()=>Steam(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam")));
        Read(()=>Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),@"Epic\EpicGamesLauncher\Data\Manifests")));
        foreach(var view in new[]{RegistryView.Registry32,RegistryView.Registry64}){
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view);
            Read(()=>Steam(hive.OpenSubKey(@"SOFTWARE\Valve\Steam")?.GetValue("InstallPath") as string));
            foreach(var (label,key,path,title) in new[]{("GOG",@"GOG.com\Games","path","gameName"),("Ubisoft",@"Ubisoft\Launcher\Installs","InstallDir","DisplayName"),("EA",@"EA Games","Install Dir","DisplayName")})Read(()=>{
                using var parent=hive.OpenSubKey(@"SOFTWARE\"+key);
                if(parent!=null)foreach(var k in parent.GetSubKeyNames())Read(()=>{
                    using var game=parent.OpenSubKey(k);
                    if(game!=null)Add(label,game.GetValue(title) as string,game.GetValue(path) as string);
                });
            });
        }
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))Read(()=>{
            Xbox(Path.Combine(drive.Name,"XboxGames"));
            epicRoots.Add(Path.Combine(drive.Name,"Epic Games"));
        });
        epicRoots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Epic Games"));
        foreach(var folder in folders)Read(()=>Add("Custom",null,folder));
        Detect();
        long gpu=0;
        foreach(var cache in GpuCaches)Read(()=>gpu+=Shader("GPU",cache));
        return new {games=Games,findings=Findings,gpu,skipped,folders};
    }
}