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
        var xml=TaskSchedulerClient.BuildTaskXml("studio.exe","Basic","Daily","09:00",true,true);
        check(xml.Contains("LeastPrivilege")&&xml.Contains("InteractiveToken")&&xml.Contains("--snapshot --portable")&&!xml.Contains("--clean"),"Watch is unprivileged and snapshot-only");
    }
}
