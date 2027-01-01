using Microsoft.Win32;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    static readonly string[] SharedPublishers=[
        "Microsoft","Google","Adobe","JetBrains","Valve","Apple","Oracle","NVIDIA","AMD","Intel",
        "Realtek","Autodesk","Mozilla","Epic Games","Steam","Docker","Logitech","Corsair","Razer",
        "SteelSeries","Electronic Arts","Ubisoft","Dropbox","GitHub","Anthropic","OpenAI","Atlassian",
        "VMware","Cisco","Dell","HP","Lenovo","ASUS","Acer"
    ];
    static readonly HashSet<string> RunShellInterpreters=new(StringComparer.OrdinalIgnoreCase){
        "cmd.exe","powershell.exe","pwsh.exe","wscript.exe","cscript.exe","mshta.exe","rundll32.exe","regsvr32.exe","msiexec.exe","explorer.exe"
    };
    const string AppPathsKeyPrefix=@"Software\Microsoft\Windows\CurrentVersion\App Paths\";
    const string HkcuRunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";

    internal record Remnant(string Key,string Location,string ValueName="InstallLocation",string Kind="install");

    static bool HasProtectedPublisherOrSegment(string text){
        if(string.IsNullOrWhiteSpace(text))return true;
        if(SharedPublishers.Any(v=>text.Contains(v,StringComparison.OrdinalIgnoreCase)))return true;
        foreach(var seg in text.Split('\\','/',StringSplitOptions.RemoveEmptyEntries)){
            if(seg.Length==2&&seg[1]==':')continue;
            if(LeftoverScanner.IsProtected(seg))return true;
        }
        return false;
    }

    internal static Remnant Candidate(InstalledAppEntry app){
        static bool Valid(string s)=>s!=null&&Regex.IsMatch(s,@"\A[\p{L}\d][\p{L}\d _.-]{3,63}\z")&&
            s.TrimEnd(' ','.')==s&&!LeftoverScanner.IsGenericOrProtectedKey(s.ToLowerInvariant(),s);
        if(app.Scope!="HKCU"||!Valid(app.Publisher)||!Valid(app.DisplayName)||
            SharedPublishers.Any(v=>app.Publisher.StartsWith(v,StringComparison.OrdinalIgnoreCase))||
            string.IsNullOrWhiteSpace(app.InstallLocation)||!FileGuard.IsAbsoluteDrivePath(app.InstallLocation)||
            app.InstallLocation.Any(c=>char.IsControl(c)||c=='"')||
            !Path.GetFileName(app.InstallLocation).Equals(app.DisplayName,StringComparison.OrdinalIgnoreCase))return null;
        return new(@"Software\"+app.Publisher+@"\"+app.DisplayName,app.InstallLocation,"InstallLocation","install");
    }

    internal static Remnant EvaluateAppPath(string exeKeyName,string rawValue,ICollection<string> installedNames,
        Func<string,bool> fileExists,Func<string,bool> driveReady){
        if(string.IsNullOrWhiteSpace(exeKeyName)||!Regex.IsMatch(exeKeyName,@"\A[\p{L}\d][\p{L}\d _.-]{1,60}\.exe\z",RegexOptions.IgnoreCase))return null;
        if(string.IsNullOrWhiteSpace(rawValue)||rawValue.Any(c=>char.IsControl(c)||c=='"'))return null;
        string trimmed=rawValue.Trim();
        if(!FileGuard.IsAbsoluteDrivePath(trimmed)||!trimmed.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return null;
        if(HasProtectedPublisherOrSegment(exeKeyName)||HasProtectedPublisherOrSegment(trimmed))return null;
        string stem=Path.GetFileNameWithoutExtension(exeKeyName).ToLowerInvariant();
        if(installedNames!=null&&installedNames.Any(n=>n.Length>=3&&(n.Contains(stem,StringComparison.OrdinalIgnoreCase)||stem.Contains(n,StringComparison.OrdinalIgnoreCase))))return null;
        if(!driveReady(trimmed)||fileExists(trimmed))return null;
        return new(AppPathsKeyPrefix+exeKeyName,trimmed,"","apppath");
    }

    internal static Remnant EvaluateDeadRun(string valueName,string rawCommand,ICollection<string> installedNames,
        Func<string,bool> fileExists,Func<string,bool> driveReady){
        if(string.IsNullOrWhiteSpace(valueName)||!Regex.IsMatch(valueName,@"\A[\p{L}\d][\p{L}\d _.()-]{1,63}\z"))return null;
        if(string.IsNullOrWhiteSpace(rawCommand)||rawCommand.Any(char.IsControl))return null;
        string exe=StartupManager.ExtractExecutablePath(rawCommand);
        if(string.IsNullOrWhiteSpace(exe)||!FileGuard.IsAbsoluteDrivePath(exe))return null;
        string fileName=Path.GetFileName(exe);
        if(string.IsNullOrEmpty(fileName)||RunShellInterpreters.Contains(fileName))return null;
        if(HasProtectedPublisherOrSegment(valueName)||HasProtectedPublisherOrSegment(exe))return null;
        string stem=Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
        if(installedNames!=null&&installedNames.Any(n=>n.Length>=3&&(n.Contains(stem,StringComparison.OrdinalIgnoreCase)||stem.Contains(n,StringComparison.OrdinalIgnoreCase))))return null;
        if(!driveReady(exe)||fileExists(exe))return null;
        return new(HkcuRunKey,rawCommand,valueName,"run");
    }

    internal static Remnant[] ScanHkcuRemnants(CancellationToken token){
        var list=new List<Remnant>();
        var installed=InstalledAppsManager.LoadAll(token)
            .SelectMany(a=>new[]{a.DisplayName,a.Publisher})
            .Where(s=>!string.IsNullOrWhiteSpace(s))
            .Select(s=>new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray()))
            .Where(s=>s.Length>=3)
            .ToHashSet(StringComparer.Ordinal);
        try{
            using var appPaths=Registry.CurrentUser.OpenSubKey(AppPathsKeyPrefix.TrimEnd('\\'),false);
            if(appPaths!=null){
                foreach(var sub in appPaths.GetSubKeyNames()){
                    token.ThrowIfCancellationRequested();
                    using var k=appPaths.OpenSubKey(sub,false);
                    if(k?.GetValue("",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string val||
                       k.GetValueKind("")!=RegistryValueKind.String)continue;
                    var cand=EvaluateAppPath(sub,val,installed,File.Exists,LeftoverScanner.IsFixedReadyDrive);
                    if(cand!=null)list.Add(cand);
                }
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        try{
            using var run=Registry.CurrentUser.OpenSubKey(HkcuRunKey,false);
            if(run!=null){
                foreach(var name in run.GetValueNames()){
                    token.ThrowIfCancellationRequested();
                    if(string.IsNullOrEmpty(name))continue;
                    if(run.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string cmd||
                       run.GetValueKind(name)!=RegistryValueKind.String)continue;
                    var cand=EvaluateDeadRun(name,cmd,installed,File.Exists,LeftoverScanner.IsFixedReadyDrive);
                    if(cand!=null)list.Add(cand);
                }
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return list.ToArray();
    }

    internal record RegBackup(DateTime Utc,string Sha);
    readonly HistoryFile<RegBackup> regHistory=new(AppSettings.AppDataDirectory(Workflow.Local),"registry-undo.json");
    internal static string HashReg(byte[] data)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    static string EscapeReg(string s)=>s.Replace("\\","\\\\",StringComparison.Ordinal).Replace("\"","\\\"",StringComparison.Ordinal);
    static bool TryUnescapeReg(string escaped,out string plain){
        var sb=new StringBuilder(escaped.Length);
        for(int i=0;i<escaped.Length;i++){
            if(escaped[i]=='\\'){
                if(i+1>=escaped.Length){plain=null;return false;}
                char next=escaped[++i];
                if(next is not ('\\' or '"')){plain=null;return false;}
                sb.Append(next);
            }else sb.Append(escaped[i]);
        }
        plain=sb.ToString();
        return EscapeReg(plain)==escaped;
    }

    internal static Remnant ParseBackup(byte[] data,string sha){
        if(data.Length is <4 or >131072||data.Length%2!=0||HashReg(data)!=sha)throw new IOException();
        var lines=new UnicodeEncoding(false,true,true).GetString(data).Split("\r\n");
        const string prefix="[HKEY_CURRENT_USER\\";
        if(lines.Length!=6||lines[0]!="\uFEFFWindows Registry Editor Version 5.00"||lines[1]!=""||lines[4]!=""||lines[5]!=""||
            !lines[2].StartsWith(prefix,StringComparison.Ordinal)||!lines[2].EndsWith(']'))throw new FormatException();
        var key=lines[2][prefix.Length..^1];
        var valLine=lines[3];

        const string associationSuffix=@"\shell\open\command";
        if(key.EndsWith(associationSuffix,StringComparison.OrdinalIgnoreCase)&&
           LeftoverScanner.IsAssociationCommandKey(key[..^associationSuffix.Length])){
            if(!valLine.StartsWith("@=\"",StringComparison.Ordinal)||!valLine.EndsWith('"')||
                !TryUnescapeReg(valLine[3..^1],out var command)||!LeftoverScanner.IsSafeAssociationCommand(command,out _))
                throw new FormatException();
            return new Remnant(key,command,"","association");
        }

        if(key.StartsWith(LeftoverScanner.ShellNewPrefix,StringComparison.Ordinal)&&key.EndsWith(LeftoverScanner.ShellNewSuffix,StringComparison.Ordinal)){
            var ext=key[LeftoverScanner.ShellNewPrefix.Length..^LeftoverScanner.ShellNewSuffix.Length];
            if(!LeftoverScanner.ShellNewValueAllowed(ext,false,1,0,true))throw new FormatException();
            int split=valLine.IndexOf("\"=",StringComparison.Ordinal);
            if(!valLine.StartsWith('"')||split<2)throw new FormatException();
            string kind=valLine[1..split],encoded=valLine[(split+2)..],plain;
            if(kind=="Data"){
                if(!encoded.StartsWith("hex:",StringComparison.Ordinal)||encoded[4..].Split(',').Any(x=>x.Length!=2))throw new FormatException();
                plain=encoded[4..].Replace(",","",StringComparison.Ordinal).ToUpperInvariant();
            }else if(encoded.Length<2||encoded[0]!='"'||encoded[^1]!='"'||!TryUnescapeReg(encoded[1..^1],out plain))throw new FormatException();
            if(!LeftoverScanner.SafeShellValue(kind,plain))throw new FormatException();
            return new Remnant(key,plain,kind,"shellnew");
        }

        // Case 1: App Paths default value: @="C:\\..."
        if(key.StartsWith(AppPathsKeyPrefix,StringComparison.Ordinal)){
            if(!valLine.StartsWith("@=\"",StringComparison.Ordinal)||!valLine.EndsWith('"')||valLine.Length<=4)throw new FormatException();
            string exeName=key[AppPathsKeyPrefix.Length..];
            if(exeName.Contains('\\')||!TryUnescapeReg(valLine[3..^1],out var loc))throw new FormatException();
            var check=EvaluateAppPath(exeName,loc,null,_=>false,_=>true);
            if(check!=new Remnant(key,loc,"","apppath"))throw new FormatException();
            return check;
        }

        // Case 2: HKCU Run value: "Name"="..."
        if(key==HkcuRunKey){
            int sep=valLine.IndexOf("\"=\"",1,StringComparison.Ordinal);
            if(!valLine.StartsWith('"')||!valLine.EndsWith('"')||sep<=1||sep+3>=valLine.Length-1)throw new FormatException();
            if(!TryUnescapeReg(valLine[1..sep],out var vName)||!TryUnescapeReg(valLine[(sep+3)..^1],out var cmd))throw new FormatException();
            var check=EvaluateDeadRun(vName,cmd,null,_=>false,_=>true);
            if(check!=new Remnant(key,cmd,vName,"run"))throw new FormatException();
            return check;
        }

        // Case 3: HKCU\Software\<Publisher>\<DisplayName> InstallLocation
        const string value="\"InstallLocation\"=\"";
        if(!valLine.StartsWith(value,StringComparison.Ordinal)||!valLine.EndsWith('"')||valLine.Length<=value.Length)throw new FormatException();
        var parts=key.Split('\\');
        if(parts.Length!=3||parts[0]!="Software"||!TryUnescapeReg(valLine[value.Length..^1],out var location)||location.Length>2048||
            Candidate(new(){Scope="HKCU",Publisher=parts[1],DisplayName=parts[2],InstallLocation=location})!=new Remnant(key,location,"InstallLocation","install"))
            throw new FormatException();
        return new(key,location,"InstallLocation","install");
    }

    static Remnant ReadReg(string id,RegBackup backup){
        if(!Guid.TryParseExact(id,"N",out _))throw new FormatException();
        using var file=FileGuard.OpenRegularRead(Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"restore-"+id+".reg"));
        if(file.Stream.Length>131072)throw new IOException();
        var bytes=new byte[file.Stream.Length];
        file.Stream.ReadExactly(bytes);
        return ParseBackup(bytes,backup.Sha);
    }

    string RestoreReg(UndoRow row,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var log=regHistory.Load();
        if(!log.TryGetValue(row.Key,out var backup)||backup.Utc!=row.Utc)return "missing";
        var r=ReadReg(row.Key,backup);
        string label=string.IsNullOrEmpty(r.ValueName)?"(Default)":r.ValueName;
        if(!Ask($"{L.T("Restore")}\nHKCU\\{r.Key}\n{label} · ∅ → {r.Location}"))throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        using var key=r.Kind=="apppath"
            ?Registry.CurrentUser.CreateSubKey(r.Key,true)
            :Registry.CurrentUser.OpenSubKey(r.Key,true);
        if(key==null||ReadReg(row.Key,backup)!=r||r.Kind=="association"&&(key.SubKeyCount!=0||key.ValueCount!=0))return "conflict";
        if(r.Kind=="shellnew"){
            var ext=r.Key[LeftoverScanner.ShellNewPrefix.Length..^LeftoverScanner.ShellNewSuffix.Length];
            if(key.ValueCount!=0||key.SubKeyCount!=0||LeftoverScanner.ShellNewMachineRegistered(ext))return "conflict";
        }
        if(r.Kind=="install"){
            if(key.ValueCount!=0||key.SubKeyCount!=0)return "conflict";
        }else{
            if(key.GetValue(r.ValueName)!=null)return "conflict";
        }
        if(r is {Kind:"shellnew",ValueName:"Data"}){
            var bytes=Convert.FromHexString(r.Location);
            key.SetValue(r.ValueName,bytes,RegistryValueKind.Binary);
            if(key.GetValue(r.ValueName) is not byte[] saved||!bytes.SequenceEqual(saved))throw new IOException();
        }else{
            key.SetValue(r.ValueName,r.Location,RegistryValueKind.String);
            if(key.GetValue(r.ValueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string restored||restored!=r.Location)throw new IOException();
        }
        log.Remove(row.Key);regHistory.Save(log);
        return "ok";
    }

    internal static void BackupValue(Remnant r,string path,Func<bool> matches,Action remove,Action<string> record=null){
        if(!matches())throw new InvalidOperationException();
        string valLine=r is {Kind:"shellnew",ValueName:"Data"}
            ?"\"Data\"=hex:"+string.Join(",",Convert.FromHexString(r.Location).Select(b=>b.ToString("x2",System.Globalization.CultureInfo.InvariantCulture)))
            :string.IsNullOrEmpty(r.ValueName)
            ?"@=\""+EscapeReg(r.Location)+"\""
            :"\""+EscapeReg(r.ValueName)+"\"=\""+EscapeReg(r.Location)+"\"";
        var body="Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\"+r.Key+"]\r\n"+valLine+"\r\n\r\n";
        var data=Encoding.Unicode.GetBytes("\uFEFF"+body);
        FileGuard.WriteNewExport(path,".reg",s=>s.Write(data));
        using var backup=FileGuard.OpenRegularRead(path);
        var actual=new byte[data.Length];
        backup.Stream.ReadExactly(actual);
        var sha=HashReg(data);
        if(backup.Stream.Length!=actual.Length||!data.SequenceEqual(actual)||ParseBackup(actual,sha)!=r||!matches())throw new IOException();
        record?.Invoke(sha);
        if(!matches())throw new InvalidOperationException();
        remove();
    }

    bool BackupAndRemoveHkcuRemnant(Remnant r,CancellationToken token){
        static bool Matches(RegistryKey key,Remnant rem)=>key!=null&&
            key.GetValue(rem.ValueName,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string s&&s==rem.Location&&
            key.GetValueKind(rem.ValueName)==RegistryValueKind.String&&
            (rem.Kind!="install"||(key.SubKeyCount==0&&key.ValueCount==1));
        var folder=AppSettings.AppDataDirectory(Workflow.Local);
        var id=Guid.NewGuid().ToString("N");
        var path=Path.Combine(folder,"restore-"+id+".reg");
        token.ThrowIfCancellationRequested();
        FileGuard.ValidateSettingsDirectory(folder);
        using var key=Registry.CurrentUser.OpenSubKey(r.Key,true);
        bool StillMatches()=>r.Kind=="shellnew"
            ?LeftoverScanner.ReadShellValue(key,r.Key[LeftoverScanner.ShellNewPrefix.Length..^LeftoverScanner.ShellNewSuffix.Length])==(r.ValueName,r.Location)
            :Matches(key,r);
        if(!StillMatches())return false;
        BackupValue(r,path,StillMatches,()=>key.DeleteValue(r.ValueName,true),sha=>{
            var log=regHistory.Load();
            log.Add(id,new(DateTime.UtcNow,sha));
            regHistory.Save(log);
        });
        auditLog.Append(r.Kind=="shellnew"?"shellnew":"registry",1,0,"ok",true,undoKey:AuditLogStore.Link("reg",id));
        return true;
    }

    async Task ReviewRemnant(InstalledAppEntry app,CancellationToken token){
        if(prefs.Privacy||Candidate(app) is not {} r)return;
        if(await Task.Run(()=>InstalledAppsManager.LoadAll(token).Any(x=>string.Equals(x.DisplayName,app.DisplayName,StringComparison.OrdinalIgnoreCase)||
            string.Equals(x.InstallLocation,r.Location,StringComparison.OrdinalIgnoreCase)),token))return;
        static bool Matches(RegistryKey key,string location)=>key!=null&&key.SubKeyCount==0&&key.ValueCount==1&&
            key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is string s&&s==location&&
            key.GetValueKind("InstallLocation")==RegistryValueKind.String;
        using(var preview=Registry.CurrentUser.OpenSubKey(r.Key,false))
            if(!Matches(preview,r.Location))return;
        var folder=AppSettings.AppDataDirectory(Workflow.Local);
        var id=Guid.NewGuid().ToString("N");
        var path=Path.Combine(folder,"restore-"+id+".reg");
        if(!Ask(L.T("Back up and remove only this registry value?")+"\nHKCU\\"+r.Key+"\nInstallLocation = "+r.Location+" → ∅\n"+path))return;
        token.ThrowIfCancellationRequested();
        FileGuard.ValidateSettingsDirectory(folder);
        using var key=Registry.CurrentUser.OpenSubKey(r.Key,true);
        BackupValue(r,path,()=>Matches(key,r.Location),()=>key.DeleteValue("InstallLocation",true),sha=>{
            var log=regHistory.Load();
            log.Add(id,new(DateTime.UtcNow,sha));
            regHistory.Save(log);
        });
    }
}
