using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    static readonly string[] SharedPublishers=["Microsoft","Google","Adobe","JetBrains","Valve"];
    internal record Remnant(string Key,string Location);
    internal static Remnant Candidate(InstalledAppEntry app){
        static bool Valid(string s)=>s!=null&&Regex.IsMatch(s,@"\A[\p{L}\d][\p{L}\d _.-]{3,63}\z")&&
            s.TrimEnd(' ','.')==s&&!LeftoverScanner.IsGenericOrProtectedKey(s.ToLowerInvariant(),s);
        if(app.Scope!="HKCU"||!Valid(app.Publisher)||!Valid(app.DisplayName)||
            SharedPublishers.Any(v=>app.Publisher.StartsWith(v,StringComparison.OrdinalIgnoreCase))||
            string.IsNullOrWhiteSpace(app.InstallLocation)||!FileGuard.IsAbsoluteDrivePath(app.InstallLocation)||
            app.InstallLocation.Any(c=>char.IsControl(c)||c=='"')||
            !Path.GetFileName(app.InstallLocation).Equals(app.DisplayName,StringComparison.OrdinalIgnoreCase))return null;
        return new(@"Software\"+app.Publisher+@"\"+app.DisplayName,app.InstallLocation);
    }
    internal record RegBackup(DateTime Utc,string Sha);
    readonly HistoryFile<RegBackup> regHistory=new(AppSettings.AppDataDirectory(Workflow.Local),"registry-undo.json");
    internal static string HashReg(byte[] data)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    internal static Remnant ParseBackup(byte[] data,string sha){
        if(data.Length is <4 or >131072||data.Length%2!=0||HashReg(data)!=sha)throw new IOException();
        var lines=new UnicodeEncoding(false,true,true).GetString(data).Split("\r\n");
        const string prefix="[HKEY_CURRENT_USER\\";
        const string value="\"InstallLocation\"=\"";
        if(lines.Length!=6||lines[0]!="\uFEFFWindows Registry Editor Version 5.00"||lines[1]!=""||lines[4]!=""||lines[5]!=""||
            !lines[2].StartsWith(prefix,StringComparison.Ordinal)||!lines[2].EndsWith(']')||
            !lines[3].StartsWith(value,StringComparison.Ordinal)||!lines[3].EndsWith('"')||lines[3].Length<=value.Length)throw new FormatException();
        var key=lines[2][prefix.Length..^1];
        var parts=key.Split('\\');
        var escaped=lines[3][value.Length..^1];
        var location=escaped.Replace("\\\\","\\",StringComparison.Ordinal);
        if(parts.Length!=3||parts[0]!="Software"||location.Replace("\\","\\\\",StringComparison.Ordinal)!=escaped||
            Candidate(new(){Scope="HKCU",Publisher=parts[1],DisplayName=parts[2],InstallLocation=location})!=new Remnant(key,location))
            throw new FormatException();
        return new(key,location);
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
        if(!Ask($"{L.T("Restore")}\nHKCU\\{r.Key}\nInstallLocation · ∅ → {r.Location}"))throw new OperationCanceledException();
        token.ThrowIfCancellationRequested();
        using var key=Registry.CurrentUser.OpenSubKey(r.Key,true);
        if(key==null||key.ValueCount!=0||key.SubKeyCount!=0||ReadReg(row.Key,backup)!=r)return "conflict";
        key.SetValue("InstallLocation",r.Location,RegistryValueKind.String);
        if(key.GetValue("InstallLocation") is not string restored||restored!=r.Location)throw new IOException();
        log.Remove(row.Key);regHistory.Save(log);
        return "ok";
    }
    internal static void BackupValue(Remnant r,string path,Func<bool> matches,Action remove,Action<string> record=null){
        if(!matches())throw new InvalidOperationException();
        var body="Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\"+r.Key+"]\r\n\"InstallLocation\"=\""+r.Location.Replace("\\","\\\\")+"\"\r\n\r\n";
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
