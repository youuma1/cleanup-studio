using System.Diagnostics;
using System.IO.Pipes;
using System.Threading;
namespace CleanupStudio;
internal static class StorageWorker {
    internal static bool Allowed(string verb)=>verb is "analyze" or "cleanup" or "vss";
    internal static int Run(string[] args){
        if(args.Length!=3||args[0]!="--elevated-worker"||!Allowed(args[1])||
            !Guid.TryParseExact(args[2],"N",out var nonce)||!SystemStorageAnalyzer.IsElevated())return 5;
        try{
            Environment.CurrentDirectory=Environment.SystemDirectory;
            using var pipe=new NamedPipeClientStream(".","CleanupStudio-"+nonce.ToString("N"),PipeDirection.Out,
                PipeOptions.None,System.Security.Principal.TokenImpersonationLevel.Identification);
            pipe.Connect(5000);
            using var writer=new BinaryWriter(pipe);
            if(args[1]=="cleanup"){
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
    internal static async Task<object> Start(string verb){
        if(!Allowed(verb))throw new InvalidOperationException();
        var nonce=Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream("CleanupStudio-"+nonce,PipeDirection.In,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath,"--elevated-worker "+verb+" "+nonce){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await pipe.WaitForConnectionAsync(timeout.Token);
        await child.WaitForExitAsync();
        if(child.ExitCode!=0)throw new IOException();
        using var reader=new BinaryReader(pipe);
        return new {bytes=reader.ReadInt64(),other=reader.ReadInt64()};
    }
}
