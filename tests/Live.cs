using CleanupStudio;
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal static class Live {
    [DllImport("user32")] static extern bool SetWindowPos(nint h,nint order,int x,int y,int w,int height,int flags);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Rectangle bounds);
    [DllImport("user32")] static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    internal static void Review(bool vaultOnly=false){
        string output=Path.GetFullPath(vaultOnly?"artifacts/vault-review":"artifacts/ui-review");
        Directory.CreateDirectory(output);
        string data=Path.Combine(output,vaultOnly?Guid.NewGuid().ToString("N"):"profile");
        FileGuard.CreateSettingsDirectory(data);
        FileGuard.ValidateSettingsDirectory(data);
        AppSettings.ConfigurePortable(data);
        if(vaultOnly){
            if(QuarantineStore.DefaultRoot!=Path.Combine(data,"Quarantine")||AppSettings.AppDataDirectory(Workflow.Local)!=data)
                throw new Exception("Vault isolation failed");
            var store=QuarantineStore.Default();
            foreach(string name in new[]{"verified.bin","occupied.bin","changed.bin"}){
                string source=Path.Combine(data,name);
                File.WriteAllText(source,"synthetic");
                var record=store.QuarantineFile(source,QuarantineKind.Downloads,default);
                if(name=="occupied.bin")File.WriteAllText(source,"do not overwrite");
                if(name=="changed.bin")File.WriteAllText(Path.Combine(store.ItemsDirectory,record.Id),"different");
            }
        }
        AppSettings.Save(Workflow.Local,new AppSettings.SettingsData{Privacy=true,Language="ru",ThemeMode="System"});
        Exception failure=null;
        bool complete=false;
        var thread=new Thread(()=>{
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            var shell=new Shell(false,data);
            shell.LiveTest=async web=>{
                try{
                    async Task Wait(string condition){
                        for(int i=0;i<300;i++){
                            if(await web.ExecuteScriptAsync("!!("+condition+")")=="true")return;
                            await Task.Delay(100);
                        }
                        string info=await web.ExecuteScriptAsync("JSON.stringify({h1:document.querySelector('h1')?.innerText,alert:document.querySelector('[role=alert]')?.innerText,cb:document.querySelectorAll('fieldset label input[type=checkbox]').length,vault:document.querySelector('.vault')?.innerText})");
                        throw new Exception("Timeout "+condition+" "+info);
                    }
                    async Task Snap(string name){
                        await Task.Delay(320);
                        var state=await web.ExecuteScriptAsync("[innerWidth,innerHeight,document.documentElement.scrollWidth,document.documentElement.dataset.theme,document.querySelector('h1')?.innerText]");
                        Console.WriteLine(name+" "+state);
                        using var outputFile=File.Create(Path.Combine(output,name+".png"));
                        await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,outputFile);
                        await Wait("document.documentElement.scrollWidth<=innerWidth");
                    }
                    if(vaultOnly){
                        await Wait("document.querySelector('.vault:not(:disabled) b')?.textContent==='3'");
                        await web.ExecuteScriptAsync("document.querySelector('.vault').click()");
                        await Wait("document.querySelectorAll('fieldset label input[type=checkbox]').length===3");
                        await web.ExecuteScriptAsync("document.querySelectorAll('fieldset label input[type=checkbox]').forEach(x=>x.click())");
                        await Wait("document.querySelector('.verify:not(:disabled)')");
                        await web.ExecuteScriptAsync("document.querySelector('.verify').click()");
                        await Wait("document.querySelectorAll('[data-integrity]').length===3");
                        string states=await web.ExecuteScriptAsync("Array.from(document.querySelectorAll('[data-integrity]'),x=>x.dataset.integrity).sort().join(',')");
                        if(states!="\"occupied,unverified,verified\"")throw new Exception(states);
                        if(await web.ExecuteScriptAsync("document.body.innerText.includes('.bin')")!="false")throw new Exception("Path disclosure");
                        await Snap("vault");
                        if(QuarantineStore.Default().ListEntries(true).Length!=3)throw new Exception("Preview modified vault");
                        Console.WriteLine("PASS native WebView2 vault "+states);
                        complete=true;
                        return;
                    }
                    await Wait("document.querySelector('.amount')");
                    await Snap("home");
                    foreach(var (panel,index,selector) in new[]{("disk",2,".drives"),("ai",3,".summary-grid"),("games",10,"[data-summary]"),("dev",5,".intro"),("games-return",10,"[data-summary]"),("dup",4,".drop"),("unlock",6,".drop"),("apps",7,".searchbar"),("tweaks",9,"fieldset"),("cleanup",1,".action")}){
                        await Wait("!document.querySelector('header .trigger').disabled");
                        string parent=index switch {10=>"Dev Space",4=>"Cleanup",6=>"Apps",_=>null};
                        if(parent!=null){
                            await web.ExecuteScriptAsync($"document.querySelector('header nav button[title=\"{parent}\"]').click()");
                            await Wait("document.querySelector('.subnav button:not(:disabled)')");
                        }
                        string target=index switch {2=>"Disk Space",3=>"AI Radar",10=>"Games",5=>"Dev Space",4=>"Duplicates",6=>"Unlocker",7=>"Apps",9=>"Tweaks",_=>"Cleanup"};
                        await web.ExecuteScriptAsync($"document.querySelector('header nav button[title=\"{target}\"]').click()");
                        await Wait($"document.querySelector('{selector}')");
                        await Snap(panel);
                        if(panel=="games")await web.ExecuteScriptAsync("(()=>{const q=document.querySelector('.game-search input');q.value='probe';q.dispatchEvent(new Event('input',{bubbles:true}))})()");
                        if(panel=="games-return")await Wait("document.querySelector('.game-search input')?.value==='probe'");
                    }
                    foreach(var (panel,index,selector) in new[]{("downloads",1,".sweep-filters"),("reserves",2,"[data-storage]")}){
                        await Wait("!document.querySelector('header .trigger').disabled");
                        await web.ExecuteScriptAsync($"document.querySelectorAll('.heading button')[{index}].click()");
                        await Wait($"document.querySelector('{selector}')&&!document.querySelector('header .trigger').disabled");
                        await Snap(panel);
                    }
                    await web.ExecuteScriptAsync("document.querySelector('header > button:last-child').click()");
                    await Wait("document.querySelector('.rules')");
                    await Snap("settings");
                    await web.ExecuteScriptAsync("document.querySelector('[data-theme-option=Light]').click()");
                    await Wait("document.documentElement.dataset.theme==='Light'");
                    await Snap("settings-light");
                    await web.ExecuteScriptAsync("document.querySelector('header .trigger').click()");
                    await Wait("document.querySelector('dialog[open]')");
                    await Snap("commands");
                    complete=true;
                }catch(Exception e){failure=e;}
            };
            shell.Start();
            Application.Run();
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(150000)||!complete)throw new Exception("UI review failed",failure);
    }

    static async Task CrashPage(CoreWebView2 view){
        try{await view.CallDevToolsProtocolMethodAsync("Page.crash","{}");}
        // The channel may disappear before the crash command returns a reply.
        catch(Exception e) when(e is COMException or InvalidOperationException or ArgumentException {HResult:unchecked((int)0x80070057)}){}
    }

    static async Task CrashRenderer(Shell shell,CoreWebView2 web,string profile){
        if(!string.Equals(Path.GetFullPath(web.Environment.UserDataFolder),Path.Combine(profile,"WebView"),StringComparison.OrdinalIgnoreCase))
            throw new Exception("Renderer profile must be isolated");
        var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        var slot=typeof(Shell).GetField("toolCancel",flags);
        var browser=typeof(Shell).GetField("web",flags);
        var ready=typeof(Shell).GetField("ready",flags);
        if(slot.GetValue(shell)!=null)throw new Exception("Unexpected operation");
        using var cancel=new CancellationTokenSource();
        var job=Task.Delay(Timeout.Infinite,cancel.Token);
        slot.SetValue(shell,cancel);
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        int before=process.HandleCount;
        int recoveries=shell.RendererRecoveries;
        var window=shell.Handle;
        try{
            // The DevTools session targets only this page in the private test profile.
            var crash=CrashPage(web);
            for(int i=0;i<400;i++){
                await Task.Delay(50);
                if(crash.IsFaulted)await crash;
                if(shell.RendererRecoveries>recoveries&&browser.GetValue(shell) is CoreWebView2 next && (bool)ready.GetValue(shell)){
                    if(window==0||window!=shell.Handle||next!=web||!job.IsCanceled||next.Source!=Rpc.Page||
                       await next.ExecuteScriptAsync("document.querySelectorAll('button').length>0")!="true")
                        throw new Exception("Renderer recovery incomplete");
                    process.Refresh();
                    Console.WriteLine($"PASS isolated WebView2 renderer crash, cancellation and remount, handles {before}->{process.HandleCount}");
                    return;
                }
            }
            throw new TimeoutException("Page.crash");
        }finally{slot.SetValue(shell,null);cancel.Cancel();}
    }

    internal static void SoakRenderer(string sandbox,int cycles=15){
        Exception failure=null;
        bool complete=false;
        var thread=new Thread(()=>{
            System.Diagnostics.Process browserProcess=null;
            try{
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var profile=Path.Combine(sandbox,"soak-data");
                var shell=new Shell(true,profile){MaxRestarts=cycles};
                shell.LiveTest=async web=>{
                    try{
                        var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                        var slot=typeof(Shell).GetField("toolCancel",flags);
                        var browser=typeof(Shell).GetField("web",flags);
                        var readyField=typeof(Shell).GetField("ready",flags);
                        using var process=System.Diagnostics.Process.GetCurrentProcess();
                        var window=shell.Handle;
                        var current=web;
                        if(!string.Equals(Path.GetFullPath(current.Environment.UserDataFolder),Path.Combine(profile,"WebView"),StringComparison.OrdinalIgnoreCase))
                            throw new Exception("Renderer profile must be isolated");
                        browserProcess=System.Diagnostics.Process.GetProcessById((int)current.BrowserProcessId);
                        _=browserProcess.SafeHandle;
                        GC.Collect();GC.WaitForPendingFinalizers();
                        process.Refresh();
                        int startHandles=process.HandleCount;
                        long startMem=GC.GetTotalMemory(true);
                        Console.WriteLine($"SOAK start handles={startHandles} ws={process.WorkingSet64} gc={startMem}");
                        int cycle5Handles=0;
                        long cycle5Gc=0;
                        long cycle5Loh=0;
                        for(int c=1;c<=cycles;c++){
                            if(!string.Equals(Path.GetFullPath(current.Environment.UserDataFolder),Path.Combine(profile,"WebView"),StringComparison.OrdinalIgnoreCase))
                                throw new Exception("Renderer profile must be isolated");
                            using var cancel=new CancellationTokenSource();
                            var job=Task.Delay(Timeout.Infinite,cancel.Token);
                            slot.SetValue(shell,cancel);
                            CoreWebView2 recovered=null;
                            int recoveries=shell.RendererRecoveries;
                            try{
                                var crash=CrashPage(current);
                                for(int i=0;i<400;i++){
                                    await Task.Delay(50);
                                    if(crash.IsFaulted)await crash;
                                    if(shell.RendererRecoveries>recoveries&&browser.GetValue(shell) is CoreWebView2 next && (bool)readyField.GetValue(shell)){
                                        if(window==0||window!=shell.Handle||next!=current||!job.IsCanceled||next.Source!=Rpc.Page||
                                           await next.ExecuteScriptAsync("document.querySelectorAll('button').length>0")!="true")
                                            throw new Exception($"Renderer recovery incomplete at cycle {c}");
                                        recovered=next;
                                        break;
                                    }
                                }
                                if(recovered==null)throw new TimeoutException($"Page.crash cycle {c}");
                                current=recovered;
                            }finally{slot.SetValue(shell,null);cancel.Cancel();}
                            GC.Collect();GC.WaitForPendingFinalizers();
                            process.Refresh();
                            long mem=GC.GetTotalMemory(true);
                            long loh=GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes;
                            if(c==5){cycle5Handles=process.HandleCount;cycle5Gc=mem;cycle5Loh=loh;}
                            if(c==5||c%15==0||c==cycles)
                                Console.WriteLine($"SOAK cycle={c} handles={process.HandleCount} ws={process.WorkingSet64} gc={mem} loh={loh} gcDelta={mem-cycle5Gc}");
                        }
                        GC.Collect();GC.WaitForPendingFinalizers();
                        process.Refresh();
                        int deltaAfterWarmup=process.HandleCount-cycle5Handles;
                        long gcDelta=GC.GetTotalMemory(true)-cycle5Gc;
                        long endLoh=GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes;
                        Console.WriteLine($"SOAK summary cycles={cycles} start={startHandles} cycle5={cycle5Handles} end={process.HandleCount} deltaAfterWarmup={deltaAfterWarmup} gcDelta={gcDelta} cycle5Loh={cycle5Loh} endLoh={endLoh} lohDelta={endLoh-cycle5Loh}");
                        if(deltaAfterWarmup>35)throw new Exception($"WebView2 handle growth after warmup exceeded bound: +{deltaAfterWarmup}");
                        if(gcDelta>=2*1024*1024)throw new Exception($"Managed memory growth after warmup exceeded bound: +{gcDelta}");
                        Console.WriteLine($"PASS WebView2 renderer soak {cycles} cycles");
                        complete=true;
                    }catch(Exception ex){failure=ex;}
                };
                shell.Start();
                Application.Run();
                if(shell.Handle!=0)throw new Exception("Test window survived shutdown");
            }catch(Exception ex){failure=ex;complete=false;}
            finally{
                if(browserProcess!=null){
                    try{
                        if(!browserProcess.WaitForExit(30000)&&failure==null){
                            failure=new TimeoutException("Isolated WebView2 browser did not exit after renderer soak.");
                            complete=false;
                        }
                    }catch(Exception ex){failure??=ex;complete=false;}
                    finally{browserProcess.Dispose();}
                }
            }
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(600000)||!complete)throw new Exception("WebView2 soak incomplete",failure);
    }

    internal static void Run(string sandbox,bool crashOnly=false){
        Exception failure=null;
        bool complete=false;
        var thread=new Thread(()=>{
            System.Diagnostics.Process browserProcess=null;
            try{
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var shell=new Shell(true,Path.Combine(sandbox,"live-data"));
                shell.LiveTest=async web=>{
                    try{
                        browserProcess=System.Diagnostics.Process.GetProcessById((int)web.BrowserProcessId);
                        if(!crashOnly){
                            shell.LiveDiskSlice=await MeasureSlice(sandbox);
                            await Verify(shell.Handle,web);
                        }
                        await CrashRenderer(shell,web,Path.Combine(sandbox,"live-data"));
                        complete=true;
                    }
                    catch(Exception ex){failure=ex;}
                };
                shell.Start();
                Application.Run();
                if(shell.Handle!=0)throw new Exception("Test window survived shutdown");
                if(browserProcess!=null&&!browserProcess.WaitForExit(30000))throw new TimeoutException("Test WebView2 browser did not exit.");
            }catch(Exception ex){failure=ex;complete=false;}
            finally{browserProcess?.Dispose();}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if(!thread.Join(600000)||!complete)throw new Exception("WebView2 QA incomplete",failure);
    }
    // Feed the real bounded DTO through the normal serializer, WebView2 host and Svelte view.
    static async Task<object> MeasureSlice(string sandbox){
        var root=Directory.CreateDirectory(Path.Combine(sandbox,"slice-data")).FullName;
        var local=Directory.CreateDirectory(Path.Combine(sandbox,"slice-profile")).FullName;
        for(int i=0;i<100;i++){
            string folder=Directory.CreateDirectory(Path.Combine(root,"project-"+(i%50))).FullName;
            File.WriteAllBytes(Path.Combine(folder,"sample-"+i+".dat"),new byte[i+1]);
        }
        using var workflow=new SpaceWorkflow(local,sandbox,()=>0,()=>root,()=>[]);
        var req=Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":1,"method":"disk.analyze","params":{"system":true}}""");
        var slice=await workflow.Dispatch(req,()=>throw new Exception(),(_,_)=>false);
        for(int i=0;i<3;i++){
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            int bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(slice).Length;
            Console.WriteLine($"Disk DTO {bytes} bytes, JSON {elapsed.Elapsed.TotalMilliseconds:F3} ms");
        }
        return slice;
    }
    static async Task Verify(nint h,CoreWebView2 web){
        bool active=true;
        for(int i=0;i<32;i++){
            var bar=new TaskbarProgress(h);
            using(bar){bar.Report("1/2");active&=bar.Active;}
            bar.Dispose();
            if(bar.Active)throw new Exception("COM release");
        }
        Console.WriteLine("Taskbar active "+active);
        var lang=await web.ExecuteScriptAsync("document.documentElement.lang");
        await web.ExecuteScriptAsync("window.testLanguage(document.documentElement.lang==='ru'?'en':'ru')");
        await Task.Delay(250);
        var current=await web.ExecuteScriptAsync("document.documentElement.lang");
        if(current==lang)throw new Exception("language switch");
        foreach(var (w,height) in new[]{(1280,720),(1920,1080),(2560,1440),(910,512),(3440,1440),(3840,2160)}){
            if(!SetWindowPos(h,0,0,0,w,height,0x14)||!GetWindowRect(h,out var r)||r.Width-r.X!=w||r.Height-r.Y!=height)
                throw new Exception($"Window size {w}");
            foreach(var (name,rgb) in new[]{("Light",0xf5f8fa),("Dark",0x0e1218),("Midnight",0x0d1026),("Graphite",0x18191b),("AMOLED",0)}){
                for(int n=0;n<8;n++){
                    var actual=await web.ExecuteScriptAsync("document.documentElement.dataset.theme");
                    if(actual.Trim('"')==name)break;
                    if(n==7)throw new Exception("Theme "+actual);
                    await web.ExecuteScriptAsync("window.testTheme()");
                    await Task.Delay(100);
                }
                await Task.Delay(180);
                if(await web.ExecuteScriptAsync("document.documentElement.lang")!=current)throw new Exception("Language lost");
                var layout=await web.ExecuteScriptAsync("JSON.stringify([innerWidth,innerHeight,document.documentElement.scrollWidth,devicePixelRatio])");
                using var buffer=new MemoryStream();
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,buffer);
                buffer.Position=0;
                using var image=new Bitmap(buffer);
                int bg=image.GetPixel(image.Width-28,4).ToArgb()&0xffffff;
                using var pixel=new Bitmap(500,32);
                using(var g=Graphics.FromImage(pixel)){
                    var dc=g.GetHdc();
                    try{if(!PrintWindow(h,dc,2))throw new Exception("Window capture");}
                    finally{g.ReleaseHdc(dc);}
                }
                int screen=pixel.GetPixel(420,16).ToArgb()&0xffffff;
                Console.WriteLine($"{w}x{height} {name} web={bg:X6} screen={screen:X6} {layout} {current}");
                if(bg!=rgb||screen!=rgb)throw new Exception("Color mismatch");
                if(await web.ExecuteScriptAsync("document.documentElement.scrollWidth<=innerWidth")!="true")throw new Exception("Overflow");
            }
        }
        await web.ExecuteScriptAsync("window.frameTimes=[];requestAnimationFrame(function tick(t){frameTimes.push(t);if(t-frameTimes[0]<1000)requestAnimationFrame(tick)})");
        await Task.Delay(1300);
        Console.WriteLine("WebView2 idle rAF "+await web.ExecuteScriptAsync("""
            (()=>{
                const times=window.frameTimes;
                const gaps=times.slice(1).map((t,i)=>t-times[i]).sort((a,b)=>a-b);
                return {frames:times.length,medianMs:gaps[Math.floor(gaps.length*.5)],p95Ms:gaps[Math.floor(gaps.length*.95)]};
            })()
            """));
        foreach(var scale in new[]{1.25,1.5,2.0,2.5}){
            await web.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",System.Text.Json.JsonSerializer.Serialize(new{width=(int)(1920/scale),height=(int)(1080/scale),deviceScaleFactor=scale,mobile=false}));
            await Task.Delay(150);
            var state=await web.ExecuteScriptAsync("[innerWidth,devicePixelRatio,document.documentElement.scrollWidth,document.querySelector('header').classList.contains('compact')]");
            Console.WriteLine($"DPI {state}");
            if(await web.ExecuteScriptAsync("document.documentElement.scrollWidth<=innerWidth && document.querySelector('header').classList.contains('compact')===(innerWidth<970)")!="true"||double.Parse(await web.ExecuteScriptAsync("devicePixelRatio"),System.Globalization.CultureInfo.InvariantCulture)!=scale)throw new Exception("DPI");
        }
        foreach(var locale in new[]{"en","ru","de","es","fr","zh-CN","ja","pt-BR","cs"}){
            await web.ExecuteScriptAsync($"window.testLanguage('{locale}')");
            await Task.Delay(350);
            foreach(var scale in new[]{1.0,1.25,1.5,2.0,2.5}){
                foreach(var (width,height) in new[]{(1280,720),(1920,1080),(2560,1440),(910,512),(3440,1440),(3840,2160),(768,432)}){
                    await web.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",System.Text.Json.JsonSerializer.Serialize(new{width,height,deviceScaleFactor=scale,mobile=false}));
                    for(int i=0;i<5;i++){
                        await web.ExecuteScriptAsync("window.testTheme()");
                        await Task.Delay(60);
                        if(await web.ExecuteScriptAsync($"document.documentElement.lang==='{locale}' && innerWidth==={width} && document.documentElement.scrollWidth<=innerWidth")!="true")
                            throw new Exception($"Dashboard layout {locale} {width} {scale} {i}");
                    }
                }
            }
            var layout=await web.ExecuteScriptAsync("[document.documentElement.lang,innerWidth,devicePixelRatio,document.documentElement.scrollWidth]");
            Console.WriteLine("Locale "+layout);
            if(await web.ExecuteScriptAsync($"document.documentElement.lang==='{locale}' && document.documentElement.scrollWidth<=innerWidth")!="true")
                throw new Exception("Locale layout "+locale);
            {
                foreach(var (panel,selector) in new[]{("games","[data-summary]"),("storage","[data-storage] .entry")}){
                    await web.ExecuteScriptAsync($"window.testSpace('{panel}')");
                    await Task.Delay(150);
                    for(int tick=0;tick<150&&await web.ExecuteScriptAsync($"!!document.querySelector('{selector}')")!="true";tick++)await Task.Delay(100);
                    if(await web.ExecuteScriptAsync($"!!document.querySelector('{selector}') && innerWidth===768 && devicePixelRatio===2.5 && document.documentElement.scrollWidth<=innerWidth && (document.querySelector('[data-summary]')!==null || document.querySelectorAll('[data-readiness] button').length===6)")!="true")
                        throw new Exception("Missing panel or overflow "+panel+" "+locale+await web.ExecuteScriptAsync("[innerWidth,document.documentElement.scrollWidth,document.querySelectorAll('[data-readiness] button').length,document.body.innerText.slice(-250)]"));
                }
                Console.WriteLine("Games and storage layout PASS "+locale);
                await web.ExecuteScriptAsync("window.testSpace('settings')");
                for(int tick=0;tick<100&&await web.ExecuteScriptAsync("!!document.querySelector('.presets button')")!="true";tick++)await Task.Delay(50);
                if(await web.ExecuteScriptAsync("(()=>{const buttons=[...document.querySelectorAll('.presets button')];return buttons.length===2&&buttons.every(b=>b.offsetHeight>=40&&b.offsetHeight<=64)&&document.documentElement.scrollWidth<=innerWidth})()")!="true")
                    throw new Exception("Preset height "+locale);
                await web.ExecuteScriptAsync("window.testSpace('disk')");
                for(int tick=0;tick<100&&await web.ExecuteScriptAsync("!!document.querySelector('section .heading-actions button.primary')")!="true";tick++)await Task.Delay(50);
                if(await web.ExecuteScriptAsync("document.documentElement.scrollWidth<=innerWidth")!="true")
                    throw new Exception("Disk Space overflow "+locale);
                if(await web.ExecuteScriptAsync("""
                    (()=>{
                      const start=performance.now(), host=window.chrome.webview;
                      window.diskTiming=null;
                      const measure=e=>{
                        const d=e.data?.result;
                        if(!Array.isArray(d?.largest)||!Array.isArray(d?.branch?.page?.rows))return;
                        host.removeEventListener('message',measure);
                        const received=performance.now();
                        const timing={rpc:received-start,paint:null,files:d.largest.length,folders:d.branch.page.rows.length};
                        window.diskTiming=timing;
                        requestAnimationFrame(()=>requestAnimationFrame(()=>{timing.paint=performance.now()-received}));
                      };
                      const b=document.querySelector('section .heading-actions button.primary');
                      if(!b)return false;
                      host.addEventListener('message',measure);
                      // Probe mode disables real scans. This test supplies LiveDiskSlice in the host.
                      b.disabled=false;
                      b.click();
                      return true;
                    })()
                    """)!="true")throw new Exception("Missing X-Ray scan button "+locale);
                for(int tick=0;tick<100&&await web.ExecuteScriptAsync("!!document.querySelector('.mapModes')")!="true";tick++)await Task.Delay(50);
                if(await web.ExecuteScriptAsync("document.querySelector('.breakdown')!==null&&document.querySelectorAll('.mapModes button').length===4&&[...document.querySelectorAll('.mapModes button')].every(b=>b.offsetHeight>0&&b.offsetWidth>0)&&document.documentElement.scrollWidth<=innerWidth")!="true")
                    throw new Exception("Map modes "+locale);
                for(int tick=0;tick<100&&await web.ExecuteScriptAsync("!!window.diskTiming")!="true";tick++)await Task.Delay(20);
                if(await web.ExecuteScriptAsync("window.diskTiming?.files===100 && window.diskTiming?.folders===50")!="true")
                    throw new Exception("Disk slice "+locale+" "+await web.ExecuteScriptAsync("window.diskTiming"));
                Console.WriteLine("Disk slice (ms) "+await web.ExecuteScriptAsync("window.diskTiming"));
                Console.WriteLine("Presets and treemap PASS "+locale);
                await web.ExecuteScriptAsync("document.querySelector('header nav>button:nth-of-type(5)').click()");
                await Task.Delay(200);
                await web.ExecuteScriptAsync("document.querySelectorAll('section .heading .bar button')[1]?.click()");
                await Task.Delay(200);
                if(await web.ExecuteScriptAsync("document.documentElement.scrollWidth<=innerWidth")!="true")
                    throw new Exception("DeveloperStorage overflow "+locale);
                await web.ExecuteScriptAsync("document.querySelectorAll('nav button')[0].click()");
                await Task.Delay(150);
            }
        }
        await web.ExecuteScriptAsync("window.testLanguage('en')");
        await Task.Delay(200);
        await web.ExecuteScriptAsync("document.querySelectorAll('nav button')[0].click()");
        await Task.Delay(150);
        var focus=await web.ExecuteScriptAsync("""
            (()=>{
                const origin=document.querySelector('header .trigger');
                origin.focus();
                origin.dispatchEvent(new KeyboardEvent('keydown',{key:'?',code:'Comma',shiftKey:true,bubbles:true}));
                const help=document.querySelector('dialog[open][aria-labelledby="shortcut-heading"]');
                if(!help)return false;
                help.querySelector('button').click();
                return document.activeElement===origin;
            })()
            """);
        if(focus!="true")throw new Exception("Shortcut help or focus restoration");
        var png=await web.ExecuteScriptAsync("window.testCard()");
        Console.WriteLine("PNG bytes "+Shell.Card(System.Text.Json.JsonSerializer.Deserialize<string>(png)).Length);
        if(!active)throw new Exception("COM inactive");
    }

    internal static void CaptureShowcase(string outDir){
        Directory.CreateDirectory(outDir);
        string demoRoot=Path.Combine(Path.GetTempPath(),"CleanupShowcase-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(demoRoot);
        void MakeDemo(string folder,int kb){
            var d=Directory.CreateDirectory(Path.Combine(demoRoot,folder)).FullName;
            File.WriteAllBytes(Path.Combine(d,"data.bin"),new byte[kb*1024]);
        }
        MakeDemo("Games",640);
        MakeDemo("AI-Models",480);
        MakeDemo("Media",310);
        MakeDemo("Projects",220);
        MakeDemo("Archives",150);
        MakeDemo("Logs",90);

        string settingsRoot=AppSettings.IsPortable?Workflow.Local:Path.Combine(Workflow.Local,"CleanupStudio.Next");
        var prevPrefs=AppSettings.Load(File.Exists(AppSettings.SettingsJsonFile(settingsRoot))?settingsRoot:Workflow.Local);
        Exception failure=null;
        bool complete=false;
        try{
            var thread=new Thread(()=>{
                try{
                    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                    SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    var shell=new Shell(false,Path.Combine(demoRoot,"showcase-data")){PickRootOverride=()=>demoRoot};
                    shell.LiveTest=async web=>{
                        try{
                            SetWindowPos(shell.Handle,0,40,40,1440,900,0x14);
                            await Task.Delay(400);
                            await web.ExecuteScriptAsync("document.querySelector('[data-settings]').click()");
                            for(int i=0;i<80&&await web.ExecuteScriptAsync("!!document.querySelector('.lang-select')")!="true";i++)await Task.Delay(50);
                            foreach(var (selector,value) in new[]{(".lang-select","en")}){
                                await web.ExecuteScriptAsync($"(()=>{{const s=document.querySelector('{selector}');s.value='{value}';s.dispatchEvent(new Event('change',{{bubbles:true}}))}})()");
                                await Task.Delay(250);
                            }
                            await web.ExecuteScriptAsync("document.querySelector('[data-theme-option=Dark]').click()");
                            await Task.Delay(250);
                            await web.ExecuteScriptAsync("const p=document.querySelector('[data-privacy]');if(!p.checked)p.click()");
                            await Task.Delay(300);
                            await web.ExecuteScriptAsync("document.querySelector('nav button').click()");
                            // 1. Dashboard (wait for live CPU/RAM metrics + Forecast card)
                            await Task.Delay(2400);
                            async Task Snap(string name){
                                using var fs=File.Create(Path.Combine(outDir,name));
                                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,fs);
                                Console.WriteLine("Saved "+name+" ("+fs.Length+" B)");
                            }
                            await Snap("dashboard.png");

                            // 2. Disk Space + Treemap
                            await web.ExecuteScriptAsync("Array.from(document.querySelectorAll('nav button')).find(b=>b.title==='Disk Space')?.click()");
                            string cards="";
                            for(int attempt=0;attempt<16&&cards!="true";attempt++){
                                await Task.Delay(150);
                                cards=await web.ExecuteScriptAsync("""
                                (()=>{
                                    const f=document.querySelector('section .forecast');
                                    const c=document.querySelector('section .changes');
                                    return !!f&&!!c&&!f.innerText.includes('Operation unavailable')&&!c.innerText.includes('Operation unavailable');
                                })()
                                """);
                            }
                            if(cards!="true"){
                                var details=await web.ExecuteScriptAsync("JSON.stringify({f:document.querySelector('section .forecast')?.innerText,c:document.querySelector('section .changes')?.innerText,main:document.querySelector('section')?.innerText?.slice(0,700)})");
                                Console.WriteLine("Cards debug "+details);
                                throw new Exception("Forecast and StorageChanges must both load concurrently");
                            }
                            await web.ExecuteScriptAsync("document.querySelector('section .heading button.primary')?.click()");
                            await Task.Delay(1200);
                            await Snap("disk-treemap.png");

                            // 3. AI Radar 2.0 (Privacy Mode ON)
                            await web.ExecuteScriptAsync("Array.from(document.querySelectorAll('nav button')).find(b=>b.title==='AI Radar')?.click()");
                            await Task.Delay(2500);
                            var aiText=System.Text.Json.JsonSerializer.Deserialize<string>(await web.ExecuteScriptAsync("document.body.innerText"))??"";
                            if(aiText.Contains("[private]")||aiText.Contains("[hidden path]"))throw new Exception("Privacy placeholders remain on AI Radar");
                            await Snap("ai-radar.png");

                            // 4. Dev Space -> Docker / WSL2 & Shader Storage Inspector (Privacy Mode ON)
                            await web.ExecuteScriptAsync("Array.from(document.querySelectorAll('nav button')).find(b=>b.title==='Dev Space')?.click()");
                            await Task.Delay(350);
                            await web.ExecuteScriptAsync("document.querySelectorAll('section .heading .bar button')[1]?.click()");
                            await Task.Delay(350);
                            await web.ExecuteScriptAsync("document.querySelector('section .intro-box button.primary')?.click()");
                            await Task.Delay(2000);
                            var devText=System.Text.Json.JsonSerializer.Deserialize<string>(await web.ExecuteScriptAsync("document.body.innerText"))??"";
                            if(devText.Contains("[private]")||devText.Contains("[hidden path]"))throw new Exception("Privacy placeholders remain in Dev Inspector");
                            await Snap("dev-inspector.png");

                            // 5. Safe Tweaks
                            await web.ExecuteScriptAsync("Array.from(document.querySelectorAll('nav button')).find(b=>b.title==='Tweaks')?.click()");
                            await Task.Delay(1000);
                            var tweakText=System.Text.Json.JsonSerializer.Deserialize<string>(await web.ExecuteScriptAsync("document.body.innerText"))??"";
                            await Snap("tweaks-undo.png");
                            if(!tweakText.Contains("Show file extensions")||!tweakText.Contains("Show hidden files"))
                                Console.WriteLine("Tweaks text "+tweakText.Replace("\n"," | "));
                            if(tweakText.Contains("[private]")||tweakText.Contains("[hidden path]"))throw new Exception("Privacy placeholders remain in Tweaks");
                            if(!tweakText.Contains("Show file extensions")||!tweakText.Contains("Show hidden files"))throw new Exception("Tweak labels missing in Privacy Mode");

                            complete=true;
                        }catch(Exception ex){failure=ex;}
                    };
                    shell.Start();
                    Application.Run();
                }catch(Exception ex){failure=ex;}
            }){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if(!thread.Join(60000)||!complete)throw new Exception("Showcase capture failed",failure);
        }finally{
            try{AppSettings.Save(settingsRoot,prevPrefs);}catch{}
            try{if(Directory.Exists(demoRoot))Directory.Delete(demoRoot,true);}catch{}
        }
    }
}
