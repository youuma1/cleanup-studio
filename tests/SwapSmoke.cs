#if SWAP_SMOKE
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace CleanupStudio;

// Test-only single-file entry point. Production publishes do not import SwapSmoke.targets.
internal static class SwapSmoke {
    const string RootKey="CLEANUP_SMOKE_ROOT";
    static string Hash(string path){
        using var file=File.OpenRead(path);
        return UpdateSwap.Digest(file);
    }

    static int Main(string[] args){
        try{
            if(args is ["--swap-smoke"]){
                foreach(string scenario in new[]{"long","crash","normal","cancel"})Scenario(scenario);
                return 0;
            }
            string root=Environment.GetEnvironmentVariable(RootKey)??throw new InvalidOperationException();
            AppSettings.ConfigurePortable(root);
            if(args.FirstOrDefault()=="--apply-update")return UpdateSwap.Run(args);
            if(args.FirstOrDefault()=="--cleanup-update")return UpdateSwap.CleanupHelper(args);
            using var signal=Instance.Open(Path.GetFileName(root),out bool first);
            if(!first||Environment.CurrentDirectory!=root)throw new IOException("Instance or working directory");
            if(args is ["--parent",var key,var hash]){
                var id=Guid.Parse(key);
                bool cancel=File.ReadAllText("mode")=="cancel";
                try{UpdateSwap.HandOff(id,hash,new CancellationToken(cancel));}
                catch(OperationCanceledException) when(cancel){
                    UpdateSwap.Clean(UpdateSwap.Stage(Environment.ProcessPath,id),UpdatePackage.Executable);
                    return 0;
                }
                if(cancel)throw new IOException("Cancellation ignored");
                return 0;
            }
            if(args is ["--portable","--update-rolled-back",var rbId]){
                File.WriteAllText("rolled-back",rbId);
                return 0;
            }
            if(args is not ["--portable"])throw new IOException("Portable flag lost");
            string mode=File.ReadAllText("mode");
            File.WriteAllText("started",Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            if(mode=="long")Thread.Sleep(8000);
            return mode=="crash"?37:0;
        }catch(Exception e){Console.Error.WriteLine(e);return 99;}
    }

    static void Scenario(string mode){
        Guid id=Guid.NewGuid();
        string root=Path.Combine(Path.GetTempPath(),"Проверка обновления "+id.ToString("N"));
        FileGuard.CreateSettingsDirectory(root);
        string target=Path.Combine(root,UpdatePackage.Executable);
        string stage=UpdateSwap.Stage(target,id),helper=UpdateSwap.Temp(id);
        string data=Path.Combine(root,"Data","test.txt"),started=Path.Combine(root,"started");
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(data));
            File.WriteAllText(data,"цел");
            File.WriteAllText(Path.Combine(root,"mode"),mode);
            File.Copy(Environment.ProcessPath,target);
            FileGuard.CreateSettingsDirectory(stage);
            string next=Path.Combine(stage,UpdatePackage.Executable);
            File.Copy(target,next);
            // PE overlay distinguishes the two runnable copies without changing the apphost.
            using(var output=File.Open(next,FileMode.Append))output.WriteByte(42);
            string before=Hash(target),after=Hash(next);
            var info=new ProcessStartInfo(target){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,
                ArgumentList={"--parent",id.ToString("N"),after}};
            info.Environment[RootKey]=root;
            using(var locked=mode=="cancel"?null:File.Open(next,FileMode.Open,FileAccess.Read,FileShare.None))
            using(var parent=Process.Start(info)){
                if(!parent.WaitForExit(20000)||parent.ExitCode!=0)throw new IOException("Handoff failed");
                Thread.Sleep(350);
            }
            if(!SpinWait.SpinUntil(()=>File.Exists(started)==(mode!="cancel")&&(mode!="crash"||File.Exists(Path.Combine(root,"rolled-back")))&&!Directory.Exists(helper)&&!Directory.Exists(stage),20000))
                throw new IOException("Swap or cleanup timeout: "+string.Join(" ",Directory.GetFileSystemEntries(root)));
            if(mode=="long"){
                using var running=Process.GetProcessById(int.Parse(File.ReadAllText(started),CultureInfo.InvariantCulture));
                _=running.Handle;
                if(running.HasExited||!running.WaitForExit(10000)||running.ExitCode!=0)throw new IOException("Expected surviving child");
            }
            if(mode=="crash"&&File.ReadAllText(Path.Combine(root,"rolled-back"))!=id.ToString("N"))
                throw new IOException("Rollback notification id mismatch");
            if(Hash(target)!=(mode is "crash" or "cancel"?before:after)||File.ReadAllText(data)!="цел"||
                Directory.GetFileSystemEntries(root).Any(p=>Path.GetFileName(p) is not ("Data" or "mode" or "started" or UpdatePackage.Executable)
                    &&!(mode=="crash"&&(Path.GetFileName(p)=="update-"+id.ToString("N")+".txt"||Path.GetFileName(p)=="rolled-back"))))
                throw new IOException("Unexpected installation state");
            Console.WriteLine("PASS swap "+mode+(mode=="cancel"?"":" / lock retry")+" / Data / cleanup");
        }finally{
            foreach(var path in new[]{root,helper}){
                if(!Directory.Exists(path))continue;
                FileGuard.ValidateSettingsDirectory(path);
                for(int attempt=0;;attempt++){
                    try{Directory.Delete(path,true);break;}
                    catch(Exception e) when(attempt<20&&e is IOException or UnauthorizedAccessException){Thread.Sleep(100);}
                }
            }
        }
    }
}
#endif
