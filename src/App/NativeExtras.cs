using System.Drawing;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Threading;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal const int MaxPngBytes=2*1024*1024;
    TaskbarProgress activity;
    internal static byte[] Card(string data){
        if(string.IsNullOrEmpty(data)||data.Length>2800000)throw new FormatException();
        var bytes=Convert.FromBase64String(data);
        if(bytes.Length<33||bytes.Length>MaxPngBytes||
           !bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
           !bytes.AsSpan(12,4).SequenceEqual(new byte[]{73,72,68,82})||
           BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16))!=1200||
           BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20))!=630)throw new FormatException();
        using var input=new MemoryStream(bytes);
        using var image=Image.FromStream(input,false,true);
        if(image.Width!=1200||image.Height!=630)throw new FormatException();
        using var output=new MemoryStream();
        image.Save(output,System.Drawing.Imaging.ImageFormat.Png);
        var clean=output.ToArray();
        if(clean.Length>MaxPngBytes)throw new FormatException();
        return clean;
    }
    internal static bool CopyPngToClipboard(byte[] bytes){
        if(bytes==null||bytes.Length<33||bytes.Length>MaxPngBytes||
           !bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new FormatException();
        bool Put(){
            using var bitmapStream=new MemoryStream(bytes,false);
            using var bitmap=new Bitmap(bitmapStream);
            using var pngStream=new MemoryStream(bytes,false);
            var data=new DataObject();
            data.SetImage(bitmap);
            data.SetData("PNG",false,pngStream);
            Clipboard.SetDataObject(data,true,5,50);
            return true;
        }
        return Thread.CurrentThread.GetApartmentState()==ApartmentState.STA
            ?Put()
            :DiagnosticsService.RunSta(Put,TimeSpan.FromSeconds(5),CancellationToken.None);
    }
    internal static void SavePngFile(string filePath,byte[] bytes){
        if(bytes==null||bytes.Length<33||bytes.Length>MaxPngBytes||
           !bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new FormatException();
        if(string.IsNullOrWhiteSpace(filePath)||
           !string.Equals(Path.GetExtension(filePath),".png",StringComparison.OrdinalIgnoreCase)||
           !FileGuard.IsAbsoluteDrivePath(filePath))throw new IOException();
        string full=Path.GetFullPath(filePath);
        string parent=Path.GetDirectoryName(full);
        if(string.IsNullOrEmpty(parent)||!FileGuard.SafeDirectory(parent))throw new IOException();
        using var lease=FileGuard.HoldDirectory(parent,reportPathErrors:true);
        using var existing=AppSettings.OpenExisting(full,true);
        string temp=Path.Combine(parent,"card-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var handle=FileGuard.CreateExclusiveNewFile(temp))
            using(var stream=new FileStream(handle,FileAccess.Write,65536)){
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
            FileGuard.PublishRegularFile(temp,full,existing);
        }finally{
            if(FileGuard.PathExists(temp)){try{FileGuard.RemoveFileSafe(temp);}catch{}}
        }
    }
    bool SharePng(JsonElement p){
        byte[] bytes=Card(p.GetProperty("png").GetString());
        if(!p.GetProperty("save").GetBoolean())return CopyPngToClipboard(bytes);
        using var dialog=new SaveFileDialog{Filter="PNG|*.png",FileName="Cleanup Studio.png",DefaultExt="png"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
        SavePngFile(dialog.FileName,bytes);
        return true;
    }
}
internal sealed class TaskbarProgress:IDisposable {
    [ComImport,Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IList3 {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
        void MarkFullscreenWindow(nint hwnd,int fullscreen);
        void SetProgressValue(nint hwnd,ulong done,ulong total);
        void SetProgressState(nint hwnd,int state);
    }
    readonly nint hwnd;
    object instance;
    IList3 list;
    internal bool Active=>instance!=null;
    internal TaskbarProgress(nint hwnd){
        if(hwnd==0)return;
        this.hwnd=hwnd;
        try{
            instance=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090")));
            list=(IList3)instance;
            list.HrInit();
            list.SetProgressState(hwnd,1);
        }catch{Dispose();}
    }
    internal void Report(string stage){
        if(list==null)return;
        var parts=stage.Split('/');
        if(parts.Length==2&&ulong.TryParse(parts[0],out var n)&&ulong.TryParse(parts[1],out var total)&&total>0&&n<=total)
            try{list.SetProgressState(hwnd,2);list.SetProgressValue(hwnd,n,total);}catch{Dispose();}
    }
    public void Dispose(){
        try{list?.SetProgressState(hwnd,0);}catch{}
        finally{
            list=null;
            if(instance!=null){try{Marshal.ReleaseComObject(instance);}catch{}instance=null;}
        }
    }
}
