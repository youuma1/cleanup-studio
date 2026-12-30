using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal record Remnant(string Key,string Location);
    internal static Remnant Candidate(InstalledAppEntry app){
        static bool Valid(string s)=>s!=null&&Regex.IsMatch(s,@"\A[\p{L}\d][\p{L}\d _.-]{3,63}\z")&&
            s.TrimEnd(' ','.')==s&&!LeftoverScanner.IsGenericOrProtectedKey(s.ToLowerInvariant(),s);
        if(app.Scope!="HKCU"||!Valid(app.Publisher)||!Valid(app.DisplayName)||
            string.IsNullOrWhiteSpace(app.InstallLocation)||!FileGuard.IsAbsoluteDrivePath(app.InstallLocation)||
            app.InstallLocation.Any(c=>char.IsControl(c)||c=='"')||
            !Path.GetFileName(app.InstallLocation).Equals(app.DisplayName,StringComparison.OrdinalIgnoreCase))return null;
        return new(@"Software\"+app.Publisher+@"\"+app.DisplayName,app.InstallLocation);
    }
    internal static void BackupValue(Remnant r,string path,Func<bool> matches,Action remove){
        if(!matches())throw new InvalidOperationException();
        var body="Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\"+r.Key+"]\r\n\"InstallLocation\"=\""+r.Location.Replace("\\","\\\\")+"\"\r\n\r\n";
        var data=Encoding.Unicode.GetBytes("\uFEFF"+body);
        FileGuard.WriteNewExport(path,".reg",s=>s.Write(data));
        using var backup=FileGuard.OpenRegularRead(path);
        var actual=new byte[data.Length];
        backup.Stream.ReadExactly(actual);
        if(backup.Stream.Length!=actual.Length||!data.SequenceEqual(actual)||!matches())throw new IOException();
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
        var path=Path.Combine(folder,"restore-"+Guid.NewGuid().ToString("N")+".reg");
        if(!Ask(L.T("Back up and remove only this registry value?")+"\nHKCU\\"+r.Key+"\nInstallLocation = "+r.Location+" → ∅\n"+path))return;
        token.ThrowIfCancellationRequested();
        FileGuard.ValidateSettingsDirectory(folder);
        using var key=Registry.CurrentUser.OpenSubKey(r.Key,true);
        BackupValue(r,path,()=>Matches(key,r.Location),()=>key.DeleteValue("InstallLocation",true));
    }
}
