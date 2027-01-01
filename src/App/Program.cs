global using System;
global using System.IO;
global using System.Linq;
global using System.Text.Json;
global using System.Threading.Tasks;
global using System.Windows.Forms;
global using Microsoft.Web.WebView2.Core;
using System.Text;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

using JObj = System.Collections.Generic.Dictionary<string, object>;
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace CleanupStudio;

internal static class Program {
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    internal const string AppUserModelId="youuma1.CleanupStudio";
    internal static readonly string BuildVersion=(System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Program).Assembly)?.InformationalVersion??"0.0.0").Split('+')[0];
    internal const string Brand="Cleanup Studio";
    internal static bool Timing;
    internal static double Init;
    static readonly DateTime Started=StartUtc();
    static DateTime StartUtc(){using var process=Process.GetCurrentProcess();return process.StartTime.ToUniversalTime();}
    internal static double Age=>(DateTime.UtcNow-Started).TotalMilliseconds;
    internal static int? Preflight(string[] args,Func<bool> isElevated) {
        // Only exact, side-effect-free requests may bypass the UI guard.
        if(args is ["--version"] or ["--help"]||args.FirstOrDefault()=="--sig-check")return Cli.Run(args);
        if(args.Length==3&&args[0]=="--system-action"&&SystemUpdates.IsValidAction(args[1],args[2]))
            return SystemUpdates.RunAction(args,isElevated);
        Init=Age; Timing=args is ["--timing"] or ["--visible-timing"];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if(args.FirstOrDefault()=="--startup-approved")return StartupApproval.Run(args);
        // An unknown token cannot authorize creation of a renderer either.
        try {return isElevated()?5:null;}
        catch(Exception){return 5;}
    }

    internal static bool ShouldShowElevatedNotice(string[] args,bool interactive,string userName)=>
        interactive&&
        !string.Equals(userName,"WDAGUtilityAccount",StringComparison.OrdinalIgnoreCase)&&
        (args==null||args.Length==0||args.All(a=>string.Equals(a,"--portable",StringComparison.Ordinal)));

    [STAThread]
    static int Main(string[] args) {
        if(Preflight(args,SystemStorageAnalyzer.CheckElevation) is int exit) {
            if(exit==5&&ShouldShowElevatedNotice(args,Environment.UserInteractive,Environment.UserName)) {
                try {
                    L.Use("auto");
                    Prompt.Show(
                        L.T("Cleanup Studio intentionally does not run as Administrator for security (WebView2 isolation and system protection). Please launch it normally without \"Run as administrator\"."));
                } catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            }
            return exit;
        }
        if(args.FirstOrDefault()=="--apply-update")return UpdateSwap.Run(args);
        if(args.FirstOrDefault()=="--cleanup-update")return UpdateSwap.CleanupHelper(args);
        if(args.Contains("--audit-export")){
            // Resolve portable storage without creating Data or running a write probe.
            if(args.Contains("--portable")||File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.marker")))
                AppSettings.ConfigurePortable(Path.Combine(AppContext.BaseDirectory,"Data"),Workflow.Local);
            return Cli.Run(args.Where(a=>a!="--portable").ToArray());
        }
        AppSettings.TryActivatePortable(AppContext.BaseDirectory,args.Contains("--portable"),Workflow.Local,out _);
        args=args.Where(a=>a!="--portable").ToArray();
        string rolledBackUpdateId=null;
        if(args is ["--update-rolled-back",var rbId] && Guid.TryParseExact(rbId,"N",out _)){
            rolledBackUpdateId=rbId;
            args=[];
        }
        Timing=args is ["--timing"] or ["--visible-timing"];
        if(!Timing&&args.Length>0 && args is not ["--probe"])return Cli.Run(args);
        using var signal=Instance.Open(Timing||args.Length>0?Guid.NewGuid().ToString():"Main",out bool first);
        if(!first){signal.Set();return 0;}
        try{_=SetCurrentProcessExplicitAppUserModelID(AppUserModelId);}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try {
            var shell=new Shell(args is ["--probe"] or ["--timing"],rolledBackUpdateId:rolledBackUpdateId);
            using var poll=new System.Windows.Forms.Timer{Interval=300};
            poll.Tick+=(_,_)=>{if(signal.WaitOne(0))shell.Activate();};
            poll.Start();
            shell.Start();
            Application.Run();
            GC.KeepAlive(shell);
            return 0;
        }catch(Exception){
            Prompt.Show(Brand);
            return 1;
        }
    }
}

internal sealed partial class Shell:NativeWindow {
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd,int key,ref int value,int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint hwnd,int key,out int value,int size);
    [DllImport("user32")] static extern bool GetClientRect(nint hwnd,out Rectangle rect);
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd,out Rectangle rect);
    [DllImport("user32")] static extern bool ShowWindow(nint hwnd,int how);
    [DllImport("user32")] static extern nint SendMessage(nint hwnd,int msg,nint w,nint l);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,int flags);
    [DllImport("user32")] static extern uint GetDpiForSystem();
    [DllImport("user32")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32")] static extern int GetSystemMetricsForDpi(int index,uint dpi);
    [DllImport("user32",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint LoadImageW(nint hInst,nint name,uint type,int cx,int cy,uint flags);
    [DllImport("user32",SetLastError=true)] static extern bool DestroyIcon(nint hIcon);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern nint GetModuleHandleW(string moduleName);
    nint bigIcon,smallIcon;
    void ApplyWindowIcon(){
        uint dpi=GetDpiForWindow(Handle);
        if(dpi==0)dpi=GetDpiForSystem();
        int big=GetSystemMetricsForDpi(11,dpi);
        int small=GetSystemMetricsForDpi(49,dpi);
        if(big<=0)big=32;
        if(small<=0)small=16;
        nint mod=GetModuleHandleW(null);
        // Roslyn embeds <ApplicationIcon> under resource ID 32512 (IDI_APPLICATION).
        nint nextBig=LoadImageW(mod,(nint)32512,1,big,big,0);
        nint nextSmall=LoadImageW(mod,(nint)32512,1,small,small,0);
        if(nextBig!=0){
            SendMessage(Handle,0x0080,1,nextBig);
            if(bigIcon!=0)DestroyIcon(bigIcon);
            bigIcon=nextBig;
        }
        if(nextSmall!=0){
            SendMessage(Handle,0x0080,0,nextSmall);
            if(smallIcon!=0)DestroyIcon(smallIcon);
            smallIcon=nextSmall;
        }
    }
    void DisposeWindowIcons(){
        if(bigIcon!=0){DestroyIcon(bigIcon);bigIcon=0;}
        if(smallIcon!=0){DestroyIcon(smallIcon);smallIcon=0;}
    }

    [DllImport("dwmapi")] static extern int DwmExtendFrameIntoClientArea(nint hwnd,ref Rectangle margins);
    readonly bool backdrop;
    readonly Workflow workflow=new();
    readonly Telemetry telemetry=new();
    readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    readonly string root=AppSettings.IsPortable?Workflow.Local:Path.Combine(Workflow.Local,"CleanupStudio.Next");
    string Storage=>probe?root:AppSettings.PortableDataRoot??root;
    AppSettings.SettingsData prefs;
    readonly bool probe;
    bool minimized,ready,sampling,closing,initialized;
    CoreWebView2Controller controller;
    CoreWebView2 web;
    CancellationTokenSource startTimeout;
    void CancelStartTimeout(){
        var cts=Interlocked.Exchange(ref startTimeout,null);
        if(cts==null)return;
        try{cts.Cancel();}catch(ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        cts.Dispose();
    }
    static bool Ru=>L.Code=="ru";
    readonly string snapshotLocal;
    readonly string rolledBackUpdateId;
    internal Shell(bool probe,string snapshotRoot=null,string rolledBackUpdateId=null) {
        snapshotLocal=snapshotRoot??Workflow.Local;
        if(probe&&snapshotRoot!=null)root=snapshotRoot;
        this.rolledBackUpdateId=rolledBackUpdateId;
        space=new(Workflow.Local,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),()=>Environment.TickCount64,snapshotRoot:snapshotLocal);
        this.probe=probe;
        FileGuard.CreateSettingsDirectory(Storage);
        FileGuard.ValidateSettingsDirectory(Storage);
        prefs=AppSettings.Load(probe&&snapshotRoot!=null?root:File.Exists(AppSettings.SettingsJsonFile(root))?root:Workflow.Local);

        
        var area=(Screen.PrimaryScreen??Screen.AllScreens[0]).WorkingArea;
        int w=Math.Min(area.Width,(int)(1100*GetDpiForSystem()/96));
        int h=Math.Min(area.Height,(int)(770*GetDpiForSystem()/96));
        CreateHandle(new CreateParams{Caption=Program.Brand+"   ·   v"+Program.BuildVersion,Style=0x02CF0000,
            X=area.Left+(area.Width-w)/2,Y=area.Top+(area.Height-h)/2,Width=w,Height=h});
        ApplyWindowIcon();
        int mica=2;
        var margins=new Rectangle(-1,-1,-1,-1);
        backdrop=DwmSetWindowAttribute(Handle,38,ref mica,4)==0 && DwmExtendFrameIntoClientArea(Handle,ref margins)==0;
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR",Background.ToArgb().ToString("X8",System.Globalization.CultureInfo.InvariantCulture));
        Theme();
        timer.Tick+=async (_,_)=>await Sample();
    }
    double shown,envCreated,created,mounted,html,script,content;
    bool Dark=>prefs.ThemeMode is "Dark" or "Midnight" or "Graphite" or "AMOLED"||prefs.ThemeMode=="System"&&
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
    Color Background=>prefs.ThemeMode switch {
        "Midnight"=>Color.FromArgb(13,16,38),"Graphite"=>Color.FromArgb(24,25,27),"AMOLED"=>Color.Black,
        _=>Dark?Color.FromArgb(14,18,24):Color.FromArgb(245,248,250)
    };
    [DllImport("user32")] static extern bool InvalidateRect(nint hwnd,nint rect,bool erase);
    void Theme() {
        int dark=Dark?1:0;
        _=DwmSetWindowAttribute(Handle,20,ref dark,4);
        int border=dark==1?0x463930:0xe6dbd2,caption=ColorTranslator.ToWin32(Background);
        _=DwmSetWindowAttribute(Handle,34,ref border,4);
        _=DwmSetWindowAttribute(Handle,35,ref caption,4);
        if(controller!=null)controller.DefaultBackgroundColor=Background;
        InvalidateRect(Handle,0,true);
    }
    internal async void Start() {
        // Keep DWM and the WebView hidden until Svelte has applied the selected theme.
        shown=Program.Age;
        await Task.Yield();
        try {
            var env=webEnv??await CoreWebView2Environment.CreateAsync(null,WebFolder());
            webEnv=env;
            envCreated=Program.Age;
            if(closing)return;
            var creation=env.CreateCoreWebView2ControllerAsync(Handle);
            // Load translations and prepare the initial RPC payload while Chromium starts.
            L.Use(prefs.Language);
            initialPreferences=JsonSerializer.SerializeToElement(Preferences());
            controller=await creation;
            if(closing){controller.Close();return;}
            created=Program.Age;
            controller.IsVisible=false;
            Theme();
            Resize();
            web=controller.CoreWebView2;
            Configure(env);
            await LoadDashboard(web);
        } catch(Exception e){
            if(Program.Timing){Console.WriteLine(e.GetType().Name);DestroyHandle();return;}
            if(closing)return;
            Prompt.Show(L.T("Check the WebView2 Runtime."));
            DestroyHandle();
        }
    }
    async Task LoadDashboard(CoreWebView2 view){
        CancelStartTimeout();
        var timeout=new CancellationTokenSource();
        Volatile.Write(ref startTimeout,timeout);
        awaitingDashboardContent=true;
        try{
            view.Navigate(Rpc.Page);
            await Task.Delay(15000,timeout.Token);
        }catch(OperationCanceledException) when(timeout.IsCancellationRequested){
            return;
        }finally{
            if(Interlocked.CompareExchange(ref startTimeout,null,timeout)==timeout)timeout.Dispose();
        }
        if(web==view&&!ready&&!closing)throw new TimeoutException("Dashboard");
    }
    void Resize(){
        if(controller!=null && GetClientRect(Handle,out var bounds))controller.Bounds=bounds;
    }
    protected override void WndProc(ref Message m) {
        switch(m.Msg){
            case 0x1a:case 0x31a:case 0x320:
                if(Handle!=0&&prefs!=null){Theme();if(ready)Notify("theme",Dark);}
                break;
            case 0x14: // GDI black has zero alpha on the extended DWM frame.
                if(GetClientRect(m.HWnd,out var client)){
                    using var dc=Graphics.FromHdc(m.WParam);
                    dc.Clear(Background);
                    if(!ready){
                        using var brush=new SolidBrush(Dark?Color.FromArgb(33,40,49):Color.FromArgb(225,232,239));
                        dc.FillRectangle(brush,16,20,164,client.Height-40);
                        for(int i=0;i<3;i++)dc.FillRectangle(brush,206,24+i*124,client.Width-238,104);
                    }
                }
                m.Result=1;return;
            case 0x24:
                base.WndProc(ref m);
                int dpi=(int)GetDpiForWindow(m.HWnd);
                if(LiveTest!=null){
                    Marshal.WriteInt32(m.LParam,32,4096);
                    Marshal.WriteInt32(m.LParam,36,2400);
                }
                Marshal.WriteInt32(m.LParam,24,Math.Min(620*dpi/96,Screen.FromHandle(m.HWnd).WorkingArea.Width));
                Marshal.WriteInt32(m.LParam,28,Math.Min(400*dpi/96,Screen.FromHandle(m.HWnd).WorkingArea.Height));
                return;
            case 0x2e0:
                var r=Marshal.PtrToStructure<Rectangle>(m.LParam);
                SetWindowPos(m.HWnd,0,r.X,r.Y,r.Width-r.X,r.Height-r.Y,0x14);
                ApplyWindowIcon();
                controller?.NotifyParentWindowPositionChanged();Resize();if(ready)Notify("dpi",true);
                break;
            case 3:controller?.NotifyParentWindowPositionChanged();break;
            case 5:
                minimized=m.WParam==1;
                if(minimized&&tray!=null)ShowWindow(Handle,0);
                timer.Enabled=ready && !minimized;
                if(controller!=null)controller.IsVisible=ready&&!minimized;
                if(!minimized)Resize();
                break;
            case 7:controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);break;
            case 16:
                if(workflow.Busy||space.Busy||toolBusy){toolCancel?.Cancel();workflow.Cancel();space.Cancel();closing=true;return;}
                break;
            case 2:
                closing=true;CancelStartTimeout();activity?.Dispose();DisposeTray(ref tray);DisposeWindowIcons();diskTimer.Dispose();timer.Dispose();workflow.Dispose();space.Dispose();controller?.Close();Application.ExitThread();break;
        }
        base.WndProc(ref m);
    }
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    internal Func<CoreWebView2,Task> LiveTest;
    async Task CheckRecoveryCopy(CoreWebView2 owner){
        // The updater monitors initial launch for six seconds before removing its marker.
        await Task.Delay(9000);
        if(closing||owner!=web)return;
        try{
            string appDir=Path.GetDirectoryName(Environment.ProcessPath);
            bool hasRecovery=await Task.Run(()=>{
                UpdateSwap.PruneStaleArtifacts(appDir,Path.GetTempPath(),TimeSpan.FromHours(24));
                return UpdateSwap.HasRecoveryCopy(appDir);
            });
            if(hasRecovery&&!closing&&owner==web)Notify("updates.recovery",true);
        }catch(Exception e){Debug.WriteLine(e.GetType().Name);}
    }
    async void Reveal(){
        if(ready || closing)return;
        CancelStartTimeout();
        ready=true;
        if(!probe){controller.IsVisible=!minimized;ShowWindow(Handle,5);}
        if(Program.Timing){
            double readyAt=Program.Age;
            bool visible=false;
            if(!probe){
                controller.IsVisible=true;
                try{
                    await web.ExecuteScriptAsync("document.body.offsetHeight");
                    await Task.Delay(50);
                    visible=DwmFlush()==0&&IsWindowVisible(Handle)&&controller.IsVisible&&!minimized;
                }catch(Exception ex) when(ex is COMException or InvalidOperationException or ObjectDisposedException){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            }
            Console.WriteLine(JsonSerializer.Serialize(new JObj{["visible"]=visible,
            ["readyAt"]=readyAt,
            ["init"]=Program.Init,
            ["shell"]=shown-Program.Init,
            ["webview"]=created-shown,
            ["webviewEnv"]=envCreated-shown,
            ["webviewController"]=created-envCreated,
            ["html"]=html-created,
            ["content"]=content-created,
            ["script"]=script-created,
            ["document"]=mounted-created,
            ["mount"]=readyAt-mounted,
            ["total"]=Program.Age}));
            SynchronizationContext.Current?.Post(_=>DestroyHandle(),null);return;
        }
        controller.IsVisible=!minimized;
        if(probe)
        ShowWindow(Handle,5);
        timer.Start();
        _=Sample();
        if(!probe&&LiveTest==null)_=CheckRecoveryCopy(web);
        if(initialized)return;
        initialized=true;
        if(!probe){
            if(LiveTest==null)_=StartupUpdate();
            ConfigureTray();diskTimer.Tick+=(_,_)=>CheckDisk();diskTimer.Start();CheckDisk();
            if(!string.IsNullOrEmpty(rolledBackUpdateId)){
                string rb=rolledBackUpdateId;
                SynchronizationContext.Current?.Post(_=>{
                    if(!closing&&Handle!=0)
                        Prompt.Show(L.T("Update failed to start and was rolled back to the previous version.")+"\nupdate-"+rb+".txt",
                            this,dark:Dark);
                },null);
            }
            if(LiveTest!=null){try{await LiveTest(web);}finally{DestroyHandle();}}
            return;
        }
        if(LiveTest!=null){try{await LiveTest(web);}finally{DestroyHandle();}return;}
        double ms=(DateTime.UtcNow-Process.GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds;
        int hr=DwmGetWindowAttribute(Handle,38,out int mica,4);
        GetWindowRect(Handle,out var r);
        int Hit(int x,int y)=>(int)SendMessage(Handle,0x84,0,(y<<16)|(x&65535));
        var hits=new System.Collections.Generic.HashSet<int>();
        for(int y=r.Y;y<r.Y+80;y+=4)
            for(int x=r.Width-300;x<r.Width;x+=6)hits.Add(Hit(x,y));
        for(int x=r.X;x<r.X+15;x++)hits.Add(Hit(x,(r.Y+r.Height)/2));
        _=ProbeAsync(new JObj{["ms"]=ms,["hr"]=hr,["mica"]=mica,["hits"]=hits});
    }
    async Task Sample(){
        if(sampling || minimized || closing)return;
        samples++;sampling=true;
        try {
            var sample=await Task.Run(telemetry.Sample);
            if(!minimized)Notify("metrics",sample);
        } catch(Exception){Notify("metrics",null);}
        finally{sampling=false;}
    }
}
