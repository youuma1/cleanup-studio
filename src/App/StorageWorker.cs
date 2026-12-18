using System.Diagnostics;
using System.IO.Pipes;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace CleanupStudio;
internal static class StorageWorker {
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint serverProcessId);
    internal static bool Allowed(string verb)=>verb is "analyze" or "cleanup" or "vss";
    internal static int Run(string[] args){
        if(args.Length!=4||args[0]!="--elevated-worker"||!Allowed(args[1])||
            !Guid.TryParseExact(args[2],"N",out var nonce)||!L.Languages.ContainsKey(args[3])||
            !SystemStorageAnalyzer.IsElevated())return 5;
        try{
            Environment.CurrentDirectory=Environment.SystemDirectory;
            using var pipe=new NamedPipeClientStream(".","CleanupStudio-"+nonce.ToString("N"),PipeDirection.Out,
                PipeOptions.None,System.Security.Principal.TokenImpersonationLevel.Identification);
            pipe.Connect(5000);
            if(!IsExpectedServer(pipe))return 5;
            using var writer=new BinaryWriter(pipe);
            if(args[1]=="cleanup"){
                L.Use(args[3]);
                if(MessageBox.Show(L.T("Run DISM component cleanup?"),Program.Brand,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 2;
                if(!SystemStorageAnalyzer.RunWinSxSCleanup(default).Success)return 1;
                writer.Write(0L);writer.Write(0L);
            }else if(args[1]=="analyze"){
                var r=SystemStorageAnalyzer.QueryWinSxS(default,SystemStorageAnalyzer.RunSystemCommand);
                if(!r.Available)return 1;
                writer.Write(r.ActualSizeBytes);writer.Write(r.ReclaimableBytes);
            }else{
                var r=SystemStorageAnalyzer.QueryVss(default,SystemStorageAnalyzer.RunSystemCommand);
                if(!r.Available)return 1;
                writer.Write(r.TotalUsedBytes);writer.Write((long)r.Volumes.Count);
            }
            return 0;
        }catch{return 1;}
    }
    static bool IsExpectedServer(NamedPipeClientStream pipe){
        try{
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid)||pid==0||pid==(uint)Environment.ProcessId)return false;
            using var server=Process.GetProcessById((int)pid);
            string image;
            try{image=server.MainModule?.FileName??"";}
            catch{return false;}
            string current=Environment.ProcessPath??"";
            return image.Length>0&&current.Length>0&&image.Equals(current,StringComparison.OrdinalIgnoreCase)&&
                server.SessionId==Process.GetCurrentProcess().SessionId;
        }catch{return false;}
    }
    internal static async Task<object> Start(string verb){
        if(!Allowed(verb))throw new InvalidOperationException();
        var nonce=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream("CleanupStudio-"+nonce,PipeDirection.In,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath,"--elevated-worker "+verb+" "+nonce+" "+L.Code){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory});
        using var connectTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var exitTask=child.WaitForExitAsync();
        var connectTask=pipe.WaitForConnectionAsync(connectTimeout.Token);
        var first=await Task.WhenAny(connectTask,exitTask);
        if(first==exitTask){
            connectTimeout.Cancel();
            try{await connectTask;}catch{}
            throw new IOException();
        }
        await connectTask;
        using var workTimeout=new CancellationTokenSource(TimeSpan.FromMinutes(verb=="cleanup"?15:2));
        await child.WaitForExitAsync(workTimeout.Token);
        if(child.ExitCode!=0)throw new IOException();
        using var reader=new BinaryReader(pipe);
        return new {bytes=reader.ReadInt64(),other=reader.ReadInt64()};
    }
}
