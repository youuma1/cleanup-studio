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
        var xml=TaskSchedulerClient.BuildTaskXml("studio.exe","Basic","Daily","09:00",true,true);
        check(xml.Contains("LeastPrivilege")&&xml.Contains("InteractiveToken")&&xml.Contains("--snapshot --portable")&&!xml.Contains("--clean"),"Watch is unprivileged and snapshot-only");
    }
}
