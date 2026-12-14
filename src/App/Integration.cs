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
    internal static int Run(string[] args){
        if(args is ["--version"]){Console.WriteLine("1.0.0");return 0;}
        if(args is ["--help"]){Console.WriteLine("cleanup-studio [--version | --help | --dry-run [--profile Basic|GamerMedia|Developer|All] | --diagnostics-json]");return 0;}
        bool dry=args.Contains("--dry-run"),silent=args.Contains("--silent");
        string profile="Basic";
        try{
            var root=AppSettings.IsPortable?Workflow.Local:Path.Combine(Workflow.Local,"CleanupStudio.Next");
            bool privacy=AppSettings.Load(File.Exists(AppSettings.SettingsJsonFile(root))?root:Workflow.Local).Privacy;
            void Print(object value){
                if(silent)return;
                string json=JsonSerializer.Serialize(value);
                Console.WriteLine(privacy?PrivacyPolicy.FilterJson(json):json);
            }
            if(args is ["--diagnostics-json"]){Print(new Telemetry().Sample());return 0;}
            if(!dry&&!args.Contains("--clean-caches"))return 2;
            for(int i=0;i<args.Length;i++){
                if(args[i] is "--dry-run" or "--silent" or "--clean-caches" or "--json")continue;
                if(args[i]!="--profile"||++i>=args.Length||!Profile(profile=args[i]))return 2;
            }
            var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var rules=new Exclusions(Workflow.Local,home);
            if(rules.State!=ExclusionStorageState.Ready)return 3;
            var engine=new CleanupCore(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),userProfile:home);
            var all=engine.Scan(rules.Matches,default,cachesOnly:true,retainedCategories:CleanupCatalog.Rules.Select(r=>r.Name).ToHashSet(),profileFilter:AppSettings.ParseCleanupProfile(profile)).ToArray();
            var plans=all.Where(Workflow.Eligible).ToArray();
            var incomplete=all.Where(p=>p.Errors>0||p.Limited||p.Busy||p.SkippedRoots.Length>0).Select(p=>new{p.Name,p.Errors,p.Limited,p.Busy,skippedRoots=p.SkippedRoots.Length}).ToArray();
            int partial=incomplete.Length;
            if(dry||plans.Length==0){Print(new {dryRun=dry,profile,partial,partialCategories=incomplete,bytes=plans.Sum(p=>p.Bytes),files=plans.Sum(p=>p.Items.Length)});return 0;}
            var r=engine.Clean(plans,default,liveRules:rules,quarantine:QuarantineStore.Default());
            Print(new {dryRun=false,quarantined=true,profile,partial,bytes=r.Categories.Sum(c=>c.Bytes),outcome=r.Outcome.ToString()});
            return r.Outcome==CleanupOutcome.Completed?0:1;
        }catch(Exception e){if(!silent)Console.Error.WriteLine(e.GetType().Name);return 1;}
    }
}
internal static class TaskSchedulerClient {
    internal static string BuildTaskXml(string exe,string profile,string frequency,string time,bool portable=false){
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
            E("Actions",E("Exec",E("Command",exe),E("Arguments","--clean-caches --silent --profile "+profile+(portable?" --portable":""))))).ToString();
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
        menu.Items.Add(Ru?"Открыть":"Open",null,(_,_)=>Activate());
        menu.Items.Add(Ru?"Быстрая очистка":"Quick clean",null,(_,_)=>{Activate();Notify("shortcut","scan");});
        menu.Items.Add(Ru?"Карантин":"Quarantine",null,(_,_)=>{Activate();Notify("shortcut","vault");});
        menu.Items.Add(Ru?"Выход":"Exit",null,(_,_)=>SendMessage(Handle,16,0,0));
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
            tray.ShowBalloonTip(5000,Program.Brand,Ru?"Мало места на системном диске":"Low system disk space",ToolTipIcon.Warning);
        }catch(Exception ex){System.Diagnostics.Trace.TraceWarning(ex.GetType().Name);}
    }
}