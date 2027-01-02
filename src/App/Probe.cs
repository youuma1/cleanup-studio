using System.Drawing;
using System.Runtime.InteropServices;
using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal sealed partial class Shell {
    int samples;
    bool dropMatched;
    string dropFixture;
    [DllImport("user32")] static extern bool ClientToScreen(nint hwnd,ref Point point);
    [DllImport("user32")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32")] static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    string BackgroundPixel(){
        var p=new Point(16,25);
        if(!ClientToScreen(Handle,ref p))return "hidden";
        if(GetAncestor(WindowFromPoint(p),2)!=Handle){
            using var patch=new Bitmap(32,32);
            using(var target=Graphics.FromImage(patch)){
                var dc=target.GetHdc();
                try{if(!PrintWindow(Handle,dc,3))return "hidden";}
                finally{target.ReleaseHdc(dc);}
            }
            return "print:"+patch.GetPixel(16,25).Name;
        }
        using var bitmap=new Bitmap(1,1);
        using(var g=Graphics.FromImage(bitmap))g.CopyFromScreen(p,Point.Empty,bitmap.Size);
        return bitmap.GetPixel(0,0).Name;
    }
    async Task TestDrop(){
        dropFixture=Environment.ProcessPath;
        foreach(var type in new[]{"dragEnter","dragOver","drop"}){
            var data=new JObj{["items"]=Array.Empty<object>(),["files"]=new[]{dropFixture},["dragOperationsMask"]=1};
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchDragEvent",JsonSerializer.Serialize(new JObj{["type"]=type,["x"]=110,["y"]=110,["data"]=data}));
        }
        await Task.Delay(500);
    }
    async Task ProbeAsync(object startup){
        try {
            var colors=new System.Collections.Generic.List<string>();
            for(int i=0;i<16;i++){
                colors.Add(BackgroundPixel());
                await Task.Delay(20);
            }
            await Task.Delay(900);
            foreach(int mode in new[]{2,1,2}){
                int value=mode;
                _=DwmSetWindowAttribute(Handle,38,ref value,4);
                await Task.Delay(900);
                colors.Add(BackgroundPixel());
            }
            try{await TestDrop();}catch(Exception e){Console.WriteLine("Drop "+e.Message);}
            var dashboard=await web.ExecuteScriptAsync("""
            ({graphs:document.querySelectorAll('.metric path').length,
              disk:document.querySelector('.capacity b')!==null,
              overflow:document.documentElement.scrollWidth>innerWidth})
            """);
            async Task<bool> Toggle(int index,string state){
                string previous=await web.ExecuteScriptAsync(state);
                await web.ExecuteScriptAsync($"document.querySelectorAll('.tools button')[{index}].click()");
                for(int i=0;i<20;i++){
                    await Task.Delay(100);
                    if(await web.ExecuteScriptAsync(state)!=previous)return true;
                }
                return false;
            }
            bool privacy=await Toggle(0,"document.querySelector('.tools button').ariaPressed");
            bool language=await Toggle(1,"document.documentElement.lang");
            bool theme=await Toggle(2,"document.documentElement.dataset.theme");
            await Task.Delay(900);
            var alternate=BackgroundPixel();
            ShowWindow(Handle,6);
            int before=samples;
            await Task.Delay(1500);
            bool paused=minimized && samples==before;
            ShowWindow(Handle,9);
            await Task.Delay(1400);
            bool resumed=samples>before;
            bool spaces=true;
            foreach(int index in new[]{2,3,0}){
                await web.ExecuteScriptAsync($"document.querySelectorAll('nav button')[{index}].click()");
                await Task.Delay(100);
                spaces&=await web.ExecuteScriptAsync($"document.querySelectorAll('nav button')[{index}].classList.contains('active') && !!document.querySelector('.primary')")=="true";
            }
            await web.ExecuteScriptAsync("document.querySelector('.primary').click()");
            int rows=0;
            for(int i=0;i<120 && rows==0;i++){
                await Task.Delay(250);
                rows=int.Parse(await web.ExecuteScriptAsync("document.querySelectorAll('.list label').length"),System.Globalization.CultureInfo.InvariantCulture);
            }
            Console.WriteLine(JsonSerializer.Serialize(new JObj{["startup"]=startup,
            ["spaces"]=spaces,
            ["colors"]=colors,
            ["alternate"]=alternate,
            ["dropMatched"]=dropMatched,
            ["dashboard"]=JsonSerializer.Deserialize<JsonElement>(dashboard),
            ["privacy"]=privacy,
            ["language"]=language,
            ["theme"]=theme,
            ["paused"]=paused,
            ["resumed"]=resumed,
            ["rows"]=rows}));
        }catch(Exception e){Console.WriteLine(e.GetType().Name);}
        finally{if(!closing && Handle!=0)SendMessage(Handle,16,0,0);}
    }
}
