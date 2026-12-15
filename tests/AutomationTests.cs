using System;
using System.IO;
using System.Linq;
using CleanupStudio;

internal static class AutomationTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        var local=Directory.CreateDirectory(Path.Combine(sandbox,"automation")).FullName;
        var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        for(int i=34;i>0;i--)DiagnosticsService.SaveSpaceSnapshot(local,drive.Name,i,drive.TotalSize,DateTime.Today.AddDays(-i));
        var folder=Path.Combine(AppSettings.AppDataDirectory(local),"space");
        check(Cli.Run(["--snapshot"],local)==0&&Cli.Run(["--snapshot"],local)==0&&
            Directory.GetFiles(folder).Length==30&&DiagnosticsService.ReadSpaceSnapshots(local,drive.Name,drive.TotalSize,DateTime.Today).Samples.Count==30,
            "Headless snapshot retains thirty daily samples");
        using(var image=new System.Drawing.Bitmap(480,240)){
            foreach(var ext in new[]{"jpg","png"}){
                string path=Path.Combine(local,"photo."+ext);
                image.Save(path,ext=="jpg"?System.Drawing.Imaging.ImageFormat.Jpeg:System.Drawing.Imaging.ImageFormat.Png);
                var entry=FileGuard.Capture(path);
                check(PhotoPreview.Load(entry,false) is {width:240,height:120} thumb&&Convert.FromBase64String(thumb.pixels).Length==240*120*4&&
                    PhotoPreview.Load(entry,true)==null,"Preview and privacy "+ext);
                using(var f=File.OpenWrite(path))f.SetLength(entry.Length-4);
                check(PhotoPreview.Load(FileGuard.Capture(path),false)==null,"Truncated "+ext);
                File.WriteAllBytes(path,new byte[100]);
                check(PhotoPreview.Load(FileGuard.Capture(path),false)==null,"Invalid "+ext);
                using(var f=File.OpenWrite(path))f.SetLength(32*1024*1024+1);
                check(PhotoPreview.Load(FileGuard.Capture(path),false)==null,"Oversized "+ext);
            }
        }
        string preset=Path.Combine(local,"preset.json");
        var rules=new Exclusions(local,sandbox);
        rules.Save([Path.Combine(sandbox,"*.jpg"),Path.Combine(sandbox,"personal.txt")]);
        var prefs=AppSettings.Defaults();
        prefs.HidePhotos=true;prefs.Language="ru";prefs.ThemeMode="Dark";prefs.Privacy=true;
        rules.ExportPreset(preset,prefs);
        string json=File.ReadAllText(preset);
        check(!json.Contains("personal")&&!json.Contains("Privacy")&&!json.Contains('\\')&&json.Contains("*.jpg"),"Preset excludes paths and privacy");
        rules.Save([Path.Combine(sandbox,"*.png")]);
        var imported=rules.ImportPreset(preset,AppSettings.Defaults());
        check(imported.HidePhotos&&!imported.Privacy&&imported.Language=="ru"&&AppSettings.Load(local).ThemeMode=="Dark"&&
            new Exclusions(local,sandbox).Rules.Length==2,"Preset merges masks and persists UI");
        foreach(string invalid in new[]{"{",new string('x',131073),json.Replace("*.jpg","*.vhdx"),json.Replace("*.jpg","../a"),
            json.Replace("*.jpg","*.*"),json.Replace("Dark","bad"),json.Replace("{","{\"version\":1,"),json.Replace("{","{\"Privacy\":true,")}){
            File.WriteAllText(preset,invalid);
            reject(()=>rules.ImportPreset(preset,prefs),"Reject invalid preset");
        }
        check(new Exclusions(local,sandbox).Rules.Length==2,"Rejected imports preserve exclusions");
        var xml=TaskSchedulerClient.BuildTaskXml("studio.exe","Basic","Daily","09:00",true,true);
        check(xml.Contains("LeastPrivilege")&&xml.Contains("InteractiveToken")&&xml.Contains("--snapshot --portable")&&!xml.Contains("--clean"),"Watch is unprivileged and snapshot-only");
    }
}
