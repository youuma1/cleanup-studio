using System.Threading;
using System.Security.Principal;
using System.Xml.Linq;
using System.Runtime.InteropServices;
using System.Drawing;
namespace CleanupStudio;
internal static class Instance {
    internal static EventWaitHandle Open(string key,out bool first)=>new(false,EventResetMode.AutoReset,
        @"Local\CleanupStudio.Next."+WindowsIdentity.GetCurrent().User.Value+"."+key,out first);
}
internal static class Cli {
    internal static bool Profile(string s)=>s is "Basic" or "GamerMedia" or "Developer" or "All";
    static void WriteOutput(string content,string outputPath,string expectedExt,bool silent){
        if(!string.IsNullOrEmpty(outputPath)){
            string full=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.GetFullPath(outputPath)));
            string parent=Path.GetDirectoryName(full);
            if(!FileGuard.IsAbsoluteDrivePath(full)||string.IsNullOrEmpty(parent))
                throw new IOException("Unsafe output path.");
            if(!string.IsNullOrEmpty(expectedExt)&&!string.Equals(Path.GetExtension(full),expectedExt,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Invalid output extension.");
            using var parentLease=FileGuard.HoldDirectory(parent,reportPathErrors:true);
            using var handle=FileGuard.CreateExclusiveNewFile(full);
            using var stream=new FileStream(handle,FileAccess.Write,4096);
            using var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(false));
            writer.Write(content);
            writer.Flush();
            stream.Flush(true);
            return;
        }
        if(!silent)Console.WriteLine(content);
    }
    internal static int Run(string[] args,string snapshotRoot=null){
        if(args is ["--version"]){Console.WriteLine(ReleaseChecker.CurrentVersion);return 0;}
        if(args is ["--help"]){
            Console.WriteLine("cleanup-studio [--version | --help | --snapshot | --scan-json [--profile Basic|GamerMedia|Developer|All] [--privacy] [--output <file.json>] [--silent] | --report --format json|html [--privacy] [--output <file>] [--silent] | --dry-run [--profile Basic|GamerMedia|Developer|All] [--json] [--silent] | --clean-caches [--profile Basic|GamerMedia|Developer|All] [--silent] | --diagnostics-json]");
            return 0;
        }
        bool dry=args.Contains("--dry-run"),silent=args.Contains("--silent");
        bool scanJson=args.Contains("--scan-json"),reportMode=args.Contains("--report");
        string profile="Basic";
        string format=null,outputPath=null;
        bool forcePrivacy=false;
        try{
            if(args is ["--snapshot"]){
                var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                DiagnosticsService.SaveSpaceSnapshot(snapshotRoot??Workflow.Local,drive.Name,drive.AvailableFreeSpace,drive.TotalSize,DateTime.Now);
                return 0;
            }
            var root=AppSettings.IsPortable?Workflow.Local:Path.Combine(Workflow.Local,"CleanupStudio.Next");
            bool privacy=AppSettings.Load(File.Exists(AppSettings.SettingsJsonFile(root))?root:Workflow.Local).Privacy;
            void Print(object value,string outFile=null){
                string json=JsonSerializer.Serialize(value);
                WriteOutput(json,outFile,".json",silent);
            }
            if(args is ["--diagnostics-json"]){Print(new Telemetry().Sample());return 0;}
            if(scanJson&&reportMode)return 2;
            if(reportMode){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--report" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--format"){if(++i>=args.Length)return 2;format=args[i];continue;}
                    if(args[i]=="--output"){if(++i>=args.Length)return 2;outputPath=args[i];continue;}
                    return 2;
                }
                if(format is not ("json" or "html"))return 2;
                privacy|=forcePrivacy;
                bool isJson=format=="json";
                var forecast=StorageForecast.ComputeForSystemDrive(Workflow.Local,privacy);
                string body=ReportExporter.Export(privacy,isJson,forecast,null);
                WriteOutput(body,outputPath,isJson?".json":".html",silent);
                return 0;
            }
            if(scanJson){
                for(int i=0;i<args.Length;i++){
                    if(args[i] is "--scan-json" or "--silent")continue;
                    if(args[i]=="--privacy"){forcePrivacy=true;continue;}
                    if(args[i]=="--profile"){if(++i>=args.Length||!Profile(profile=args[i]))return 2;continue;}
                    if(args[i]=="--output"){if(++i>=args.Length)return 2;outputPath=args[i];continue;}
                    return 2;
                }
                privacy|=forcePrivacy;
                var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var rules=new Exclusions(Workflow.Local,home);
                if(rules.State!=ExclusionStorageState.Ready)return 3;
                var engine=new CleanupCore(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),userProfile:home);
                var all=engine.Scan(rules.Matches,default,cachesOnly:true,retainedCategories:CleanupCatalog.Rules.Select(r=>r.Name).ToHashSet(),profileFilter:AppSettings.ParseCleanupProfile(profile)).ToArray();
                var incomplete=all.Where(p=>p.Errors>0||p.Limited||p.Busy||p.SkippedRoots.Length>0)
                    .Select(p=>new{id=p.Id,name=p.Name,errors=p.Errors,limited=p.Limited,busy=p.Busy,skippedRoots=p.SkippedRoots.Length}).ToArray();
                var categories=all.Select(p=>new{
                    id=p.Id,
                    name=p.Name,
                    bytes=p.Bytes,
                    files=p.Items.Length,
                    eligible=Workflow.Eligible(p),
                    status=p.Busy?"busy":(p.Errors>0||p.Limited||p.SkippedRoots.Length>0)?"partial":"ok"
                }).ToArray();
                Print(new{
                    schemaVersion=2,
                    mode="scan",
                    privacy,
                    profile,
                    partial=incomplete.Length,
                    partialCategories=incomplete,
                    totalBytes=all.Sum(p=>p.Bytes),
                    totalFiles=all.Sum(p=>p.Items.Length),
                    categories
                },outputPath);
                return 0;
            }
            if(!dry&&!args.Contains("--clean-caches"))return 2;
            for(int i=0;i<args.Length;i++){
                if(args[i] is "--dry-run" or "--silent" or "--clean-caches" or "--json")continue;
                if(args[i]!="--profile"||++i>=args.Length||!Profile(profile=args[i]))return 2;
            }
            var userHome=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var exclusions=new Exclusions(Workflow.Local,userHome);
            if(exclusions.State!=ExclusionStorageState.Ready)return 3;
            var cleanup=new CleanupCore(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),userProfile:userHome);
            var scanned=cleanup.Scan(exclusions.Matches,default,cachesOnly:true,retainedCategories:CleanupCatalog.Rules.Select(r=>r.Name).ToHashSet(),profileFilter:AppSettings.ParseCleanupProfile(profile)).ToArray();
            var plans=scanned.Where(Workflow.Eligible).ToArray();
            var partialList=scanned.Where(p=>p.Errors>0||p.Limited||p.Busy||p.SkippedRoots.Length>0).Select(p=>new{p.Name,p.Errors,p.Limited,p.Busy,skippedRoots=p.SkippedRoots.Length}).ToArray();
            int partial=partialList.Length;
            if(dry||plans.Length==0){Print(new {dryRun=dry,profile,partial,partialCategories=partialList,bytes=plans.Sum(p=>p.Bytes),files=plans.Sum(p=>p.Items.Length)});return 0;}
            var r=cleanup.Clean(plans,default,liveRules:exclusions,quarantine:QuarantineStore.Default());
            Print(new {dryRun=false,quarantined=true,profile,partial,bytes=r.Categories.Sum(c=>c.Bytes),outcome=r.Outcome.ToString()});
            return r.Outcome==CleanupOutcome.Completed?0:1;
        }catch(Exception e){if(!silent)Console.Error.WriteLine(e.GetType().Name);return 1;}
    }
}
internal static class TaskSchedulerClient {
    internal static string BuildTaskXml(string exe,string profile,string frequency,string time,bool portable=false,bool watch=false){
        if(!Cli.Profile(profile)||frequency is not ("Daily" or "Weekly")||
           !TimeOnly.TryParseExact(time,"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _))throw new FormatException();
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string key,params object[] values)=>new(ns+key,values);
        var day=DateTime.Today;
        if(frequency=="Weekly")day=day.AddDays((8-(int)day.DayOfWeek)%7);
        var trigger=frequency=="Daily"?E("ScheduleByDay",E("DaysInterval",1)):E("ScheduleByWeek",E("WeeksInterval",1),E("DaysOfWeek",E("Monday")));
        return E("Task",new XAttribute("version","1.2"),
            E("Triggers",E("CalendarTrigger",E("StartBoundary",day.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)+"T"+time+":00"),trigger)),
            E("Principals",E("Principal",E("UserId",WindowsIdentity.GetCurrent().User.Value),E("LogonType","InteractiveToken"),E("RunLevel","LeastPrivilege"))),
            E("Settings",E("DisallowStartIfOnBatteries",true),E("StartWhenAvailable",true)),
            E("Actions",E("Exec",E("Command",exe),E("Arguments",(watch?"--snapshot":"--clean-caches --silent --profile "+profile)+(portable?" --portable":""))))).ToString();
    }
    internal static string LastSample(){
        try{
            var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            var sample=DiagnosticsService.ReadSpaceSnapshots(Workflow.Local,drive.Name,drive.TotalSize,DateTime.Today).Samples.FirstOrDefault();
            if(sample==null)return null;
            var path=Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"space",DiagnosticsService.SpaceFileName(sample.Date,drive.Name));
            using var file=FileGuard.OpenRegularRead(path);
            return File.GetLastWriteTime(file.Stream.SafeFileHandle).ToString("yyyy-MM-dd HH:mm");
        }catch{return null;}
    }
    internal static string Watch(string action=null){
        try{
            dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
            service.Connect();
            dynamic folder=service.GetFolder(@"\");
            string name="CleanupStudio.SpaceWatch."+WindowsIdentity.GetCurrent().User.Value;
            if(action=="watch.enable")
                folder.RegisterTask(name,BuildTaskXml(Environment.ProcessPath,"Basic","Daily","09:00",AppSettings.IsPortable,true),2,null,null,3,null);
            dynamic task;
            try{task=folder.GetTask(name);}
            catch(Exception e) when(e.HResult==unchecked((int)0x80070002)){return "Off";}
            dynamic actions=task.Definition.Actions;
            if(actions.Count!=1 || !String.Equals((string)actions[1].Path,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) ||
                actions[1].Arguments!="--snapshot"+(AppSettings.IsPortable?" --portable":""))throw new InvalidOperationException();
            if(action=="watch.remove"){folder.DeleteTask(name,0);return "Off";}
            return task.Enabled?"Enabled":"Disabled";
        }catch when(action==null){return "Unavailable";}
    }
    internal static void Apply(string profile,string frequency,string time){
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
        service.Connect();
        dynamic folder=service.GetFolder(@"\");
        string name="CleanupStudio.Next."+WindowsIdentity.GetCurrent().User.Value;
        if(frequency=="Off")folder.DeleteTask(name,0);
        else folder.RegisterTask(name,BuildTaskXml(Environment.ProcessPath,profile,frequency,time,AppSettings.IsPortable),6,null,null,3,null);
    }
}
internal sealed partial class Shell {
    string WebFolder(){
        var path=Path.Combine(Storage,"WebView");
        FileGuard.CreateSettingsDirectory(path);
        FileGuard.ValidateSettingsDirectory(path);
        return path;
    }
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);
    internal void Activate(){
        if(closing)return;
        ShowWindow(Handle,minimized?9:5);
        SetForegroundWindow(Handle);
    }
    NotifyIcon tray;
    readonly System.Windows.Forms.Timer diskTimer=new(){Interval=3600000};
    internal static void DisposeTray(ref NotifyIcon icon){
        var old=icon;
        icon=null;
        old?.ContextMenuStrip?.Dispose();
        old?.Dispose();
    }
    void ConfigureTray(){
        DisposeTray(ref tray);
        if(!prefs.MinimizeToTray)return;
        var menu=new ContextMenuStrip();
        menu.Items.Add(L.T("Open"),null,(_,_)=>Activate());
        menu.Items.Add(L.T("Quick clean"),null,(_,_)=>{Activate();Notify("shortcut","scan");});
        menu.Items.Add(L.T("Quarantine"),null,(_,_)=>{Activate();Notify("shortcut","vault");});
        menu.Items.Add(L.T("Exit"),null,(_,_)=>SendMessage(Handle,16,0,0));
        tray=new(){Text=Program.Brand,Icon=SystemIcons.Application,ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Activate();
    }
    void CheckDisk(){
        try{
            var d=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            DiagnosticsService.SaveSpaceSnapshot(Workflow.Local,d.Name,d.AvailableFreeSpace,d.TotalSize,DateTime.Now);
            var now=DateTime.UtcNow;
            if(tray==null||100d*d.AvailableFreeSpace/d.TotalSize>=prefs.LowDiskThresholdPercent||
                DateTimeOffset.TryParse(prefs.LastLowDiskNoticeDate,out var last)&&now-last<TimeSpan.FromDays(1))return;
            prefs.LastLowDiskNoticeDate=now.ToString("O");
            AppSettings.Save(root,prefs);
            tray.ShowBalloonTip(5000,Program.Brand,L.T("Low system disk space"),ToolTipIcon.Warning);
        }catch(Exception ex){System.Diagnostics.Trace.TraceWarning(ex.GetType().Name);}
    }
}
