using Microsoft.Win32;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
namespace CleanupStudio;

internal sealed record Game(string source,string name,string path,long bytes,long workshop,long shaders,DateTimeOffset? played,bool partial){
    public Guid id {get;}=Guid.NewGuid();
}
internal sealed class GameLibrary(CancellationToken token=default){
    internal readonly List<Game> Games=[];
    readonly HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
    internal int skipped;
    internal static bool Local(string path)=>!string.IsNullOrWhiteSpace(path)&&Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]")&&
        !path[2..].Contains(':')&&new DriveInfo(path[..3]).DriveType==DriveType.Fixed&&FileGuard.SafeDirectory(path);
    void Read(Action read){
        token.ThrowIfCancellationRequested();
        try{read();}catch(Exception e) when(e is not OperationCanceledException){skipped++;}
    }
    static string Text(string file){
        var info=new FileInfo(file);
        if(!Local(info.DirectoryName)||info.Length is 0 or >4194304||info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        return File.ReadAllText(file);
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
    internal static bool Utility(string name,string id)=>id is "228980" or "431960" ||
        new[]{"Steamworks Common Redistributables","Wallpaper Engine","Steam Linux Runtime","Proton","Discord","SteamVR","Steam Controller Configs"}
            .Any(prefix=>name?.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)==true);
    void Add(string source,string name,string path,string apps=null,string id=null,long last=0){
        if(!Local(path))return;
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(source!="Custom"&&Utility(name,id))return;
        if(path.Length<=3||!seen.Add(path))return;
        int errors=skipped;
        long bytes=Size(path);
        long workshop=apps==null?0:Size(Path.Combine(apps,"workshop","content",id));
        long shaders=apps==null?0:Size(Path.Combine(apps,"shadercache",id));
        Games.Add(new(source,string.IsNullOrWhiteSpace(name)?Path.GetFileName(path):name,path,bytes,workshop,shaders,
            last>0&&last<=DateTimeOffset.UtcNow.ToUnixTimeSeconds()?DateTimeOffset.FromUnixTimeSeconds(last):null,errors!=skipped));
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
            if(!Local(apps))return;
            foreach(var file in Directory.EnumerateFiles(apps,"appmanifest_*.acf"))Read(()=>{
                var data=Fields(file).ToDictionary(x=>x.key,x=>x.value);
                string id=data["appid"],dir=data["installdir"];
                if(!Regex.IsMatch(id,@"\A[0-9]{1,10}\z")||Path.GetFileName(file)!="appmanifest_"+id+".acf"||
                    dir.Length==0||dir.IndexOfAny(Path.GetInvalidFileNameChars())>=0||dir.TrimEnd(' ','.')!=dir)throw new InvalidDataException();
                long.TryParse(data.GetValueOrDefault("lastplayed"),out long last);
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
            Add("Epic",item.GetProperty("DisplayName").GetString(),item.GetProperty("InstallLocation").GetString());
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
                foreach(var k in parent?.GetSubKeyNames()??[])Read(()=>{
                    using var game=parent.OpenSubKey(k);
                    Add(label,game.GetValue(title) as string,game.GetValue(path) as string);
                });
            });
        }
        foreach(var drive in DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed))Read(()=>{
            var xbox=Path.Combine(drive.Name,"XboxGames");
            if(Local(xbox))foreach(var path in Directory.EnumerateDirectories(xbox))
                if(File.Exists(Path.Combine(path,@"Content\MicrosoftGame.config")))Read(()=>Add("Xbox",null,path));
        });
        foreach(var folder in folders)Read(()=>Add("Custom",null,folder));
        long gpu=0;
        foreach(var cache in new[]{"D3DSCache",@"NVIDIA\DXCache",@"NVIDIA\GLCache",@"AMD\DxCache",@"AMD\GLCache"})Read(()=>gpu+=Size(Path.Combine(Workflow.Local,cache)));
        return new {games=Games,gpu,skipped,folders};
    }
}