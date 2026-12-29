using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;

namespace CleanupStudio;

internal static class UpdateSwap {
    const string Exe=UpdatePackage.Executable;
    internal const string RecoveryMarker="recovery-required.marker";
    internal static string Temp(Guid id)=>Path.Combine(Path.GetTempPath(),"CleanupUpdate-"+id.ToString("N"));
    internal static string Stage(string target,Guid id)=>Path.Combine(Path.GetDirectoryName(target),".update-"+id.ToString("N"));

    static bool Transient(Exception e)=>e switch {
        Win32Exception w=>w.NativeErrorCode is 5 or 32 or 33 or 145 or 1224,
        IOException io=>(io.HResult&65535) is 32 or 33 or 145 or 1224,
        UnauthorizedAccessException=>true,
        _=>false
    };

    // Retry only individual opens, renames and starts. Never replay a completed transaction.
    static T Retry<T>(Func<T> action){
        for(int i=0;;i++){
            try{return action();}
            catch(Exception e) when(i<8&&Transient(e)){Thread.Sleep(Math.Min(800,50<<i));}
        }
    }

    internal static void Clean(string dir,string name){
        if(!FileGuard.DirectoryExists(dir))return;
        using(var lease=FileGuard.HoldDirectory(dir)){
            FileGuard.ValidateSettingsDirectory(dir);
            string file=Path.Combine(dir,name);
            if(FileGuard.PathExists(file))Retry(()=>{FileGuard.RemoveFileSafe(file);return true;});
        }
        Retry(()=>{FileGuard.RemoveEmptyDirectorySafe(dir);return true;});
    }

    internal static bool Writable(string target){
        try{
            if(Path.GetFileName(target)!=Exe||UpdatePackage.Manager(target)!=""||
                (File.GetAttributes(target)&FileAttributes.ReadOnly)!=0)return false;
            using var current=FileGuard.OpenRegularRead(target,true);
            using var handle=FileGuard.CreateExclusiveNewFile(Stage(target,Guid.NewGuid()));
            FileGuard.DeleteOpenHandle(handle);
            return true;
        }catch{return false;}
    }

    static ProcessStartInfo StartInfo(string exe)=>new(exe){
        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(exe)
    };

    internal static void HandOff(Guid id,string hash,CancellationToken cancel){
        string dir=Temp(id),helper=Path.Combine(dir,Exe);
        using var parent=FileGuard.HoldDirectory(Path.GetDirectoryName(dir));
        FileGuard.CreateSettingsDirectory(dir);
        Process child=null;
        try{
            FileGuard.ValidateSettingsDirectory(dir);
            using var current=FileGuard.OpenRegularRead(Environment.ProcessPath,true);
            FileGuard.WriteNewExport(helper,".exe",current.Stream.CopyTo);
            using var pin=FileGuard.OpenRegularRead(helper,true);
            var start=StartInfo(helper);
            start.RedirectStandardOutput=start.RedirectStandardInput=true;
            foreach(string arg in new[]{"--apply-update",Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),id.ToString("N"),hash,AppSettings.IsPortable?"1":"0"})
                start.ArgumentList.Add(arg);
            child=Retry(()=>Process.Start(start)??throw new IOException("Helper start failed."));
            using var input=child.StandardInput;
            if(child.StandardOutput.ReadLineAsync(cancel).AsTask().WaitAsync(TimeSpan.FromSeconds(15),cancel).GetAwaiter().GetResult()!="ready")
                throw new IOException();
            cancel.ThrowIfCancellationRequested();
            input.WriteLine("commit");
        }catch{
            if(child!=null){
                try{if(!child.HasExited){child.Kill(true);child.WaitForExit(2000);}}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
            try{Clean(dir,Exe);}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            throw;
        }finally{
            child?.Dispose();
        }
    }

    // The target comes from a live process, never from a path supplied by the renderer.
    internal static int Run(string[] args){
        if(args.Length!=5||!int.TryParse(args[1],out int pid)||!Guid.TryParseExact(args[2],"N",out var id))return 2;
        string dir=Temp(id);
        if(Environment.ProcessPath!=Path.Combine(dir,Exe))return 2;
        try{
            FileGuard.ValidateSettingsDirectory(dir);
            using var old=Process.GetProcessById(pid);
            string target=old.MainModule?.FileName??throw new IOException("Target path unavailable.");
            if(!Writable(target))throw new IOException("Installation unavailable.");
            using var original=FileGuard.OpenRegularRead(target,true);
            string previous=Digest(original.Stream);
            using(var helper=FileGuard.OpenRegularRead(Environment.ProcessPath,true)){
                if(previous!=Digest(helper.Stream))throw new InvalidDataException();
            }
            using(var pipe=new StreamWriter(Console.OpenStandardOutput()){AutoFlush=true})pipe.WriteLine("ready");
            using(var input=new StreamReader(Console.OpenStandardInput()))
                if(input.ReadLine()!="commit")return 2;
            bool replaceAttempted=false,succeeded=false;
            try{
                if(!old.WaitForExit(30000)){
                    Clean(Stage(target,id),Exe);
                    throw new TimeoutException("Cleanup Studio did not exit within 30 seconds.");
                }
                replaceAttempted=true;
                Replace(target,id,args[3],()=>{
                    var start=StartInfo(target);
                    if(args[4]=="1")start.ArgumentList.Add("--portable");
                    using var app=Retry(()=>Process.Start(start)??throw new IOException("Restart failed."));
                    return !app.WaitForExit(6000)||app.ExitCode==0;
                },previous);
                succeeded=true;
                return 0;
            }catch(Exception e){
                try{
                    string log=Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"update-"+id.ToString("N")+".txt");
                    FileGuard.WriteNewText(log,".txt",e.ToString());
                }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                return 1;
            }finally{
                // Independent of the new UI's lifetime, including immediate exit and rollback.
                using var installed=Retry(()=>FileGuard.OpenRegularRead(target));
                string digest=Digest(installed.Stream);
                if(!succeeded&&replaceAttempted&&digest==previous){
                    var relaunch=StartInfo(target);
                    if(args[4]=="1")relaunch.ArgumentList.Add("--portable");
                    relaunch.ArgumentList.Add("--update-rolled-back");
                    relaunch.ArgumentList.Add(id.ToString("N"));
                    Retry(()=>Process.Start(relaunch))?.Dispose();
                }
                if(digest==previous||digest==args[3]){
                    var cleanup=StartInfo(target);
                    cleanup.ArgumentList.Add("--cleanup-update");
                    cleanup.ArgumentList.Add(id.ToString("N"));
                    cleanup.ArgumentList.Add(previous);
                    Retry(()=>Process.Start(cleanup))?.Dispose();
                }
            }
        }catch(Exception e){
            try{
                string log=Path.Combine(AppSettings.AppDataDirectory(Workflow.Local),"update-"+id.ToString("N")+".txt");
                FileGuard.WriteNewText(log,".txt",e.ToString());
            }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            return 1;
        }
    }

    internal static int CleanupHelper(string[] args){
        if(args.Length!=3||!Guid.TryParseExact(args[1],"N",out var id))return 2;
        try{
            string dir=Temp(id);
            FileGuard.ValidateSettingsDirectory(dir);
            using(var file=FileGuard.OpenRegularRead(Path.Combine(dir,Exe),true))
                if(Digest(file.Stream)!=args[2])return 2;
            Clean(dir,Exe);
            try{
                string targetDir=Path.GetDirectoryName(Environment.ProcessPath);
                PruneStaleArtifacts(targetDir,Path.GetTempPath(),TimeSpan.FromHours(24));
            }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            return 0;
        }catch{return 1;}
    }

    internal static bool HasRecoveryCopy(string root){
        try{
            using var parent=FileGuard.HoldDirectory(root);
            foreach(string dir in Directory.EnumerateDirectories(root,".update-*")){
                string name=Path.GetFileName(dir);
                if(!name.StartsWith(".update-",StringComparison.OrdinalIgnoreCase)||
                   !Guid.TryParseExact(name.AsSpan(8),"N",out _))continue;
                try{
                    using var lease=FileGuard.HoldDirectory(dir,pinnedParent:parent);
                    if(FileGuard.PathExists(Path.Combine(dir,RecoveryMarker))&&
                       FileGuard.PathExists(Path.Combine(dir,"previous.exe")))return true;
                }catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            }
        }catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
        return false;
    }

    internal static int ClearSupersededRecoveryCopies(string targetDir,Guid currentId){
        int removed=0;
        if(string.IsNullOrWhiteSpace(targetDir)||!FileGuard.SafeDirectory(targetDir))return 0;
        try{
            using var parent=FileGuard.HoldDirectory(targetDir);
            foreach(string dir in Directory.EnumerateDirectories(targetDir,".update-*")){
                string name=Path.GetFileName(dir);
                if(name==null||name.Length!=8+32||!name.StartsWith(".update-",StringComparison.OrdinalIgnoreCase)||
                   !Guid.TryParseExact(name.AsSpan(8),"N",out var dirId)||dirId==currentId)continue;
                try{
                    var info=new DirectoryInfo(dir);
                    if(info.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                    FileGuard.ValidateSettingsDirectory(dir);
                    using(var lease=FileGuard.HoldDirectory(dir,pinnedParent:parent)){
                        if(!FileGuard.PathExists(Path.Combine(dir,RecoveryMarker)))continue;
                        foreach(string allowed in new[]{RecoveryMarker,"previous.exe",Exe}){
                            string candidate=Path.Combine(dir,allowed);
                            if(FileGuard.PathExists(candidate))Retry(()=>{FileGuard.RemoveFileSafe(candidate);return true;});
                        }
                    }
                    Retry(()=>{FileGuard.RemoveEmptyDirectorySafe(dir);return true;});
                    removed++;
                }catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            }
        }catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
        return removed;
    }

    internal static int PruneStaleArtifacts(string targetDir,string tempDir,TimeSpan minAge){
        int removed=0;
        DateTime cutoff=DateTime.UtcNow-minAge;
        void Sweep(string root,string prefix,string[] allowedFiles){
            if(string.IsNullOrWhiteSpace(root)||!FileGuard.SafeDirectory(root))return;
            try{
                foreach(var dir in Directory.EnumerateDirectories(root,prefix+"*")){
                    string name=Path.GetFileName(dir);
                    if(name==null||name.Length!=prefix.Length+32||!Guid.TryParseExact(name.AsSpan(prefix.Length),"N",out _))continue;
                    try{
                        var info=new DirectoryInfo(dir);
                        if(info.Attributes.HasFlag(FileAttributes.ReparsePoint)||info.LastWriteTimeUtc>cutoff)continue;
                        if(FileGuard.PathExists(Path.Combine(dir,RecoveryMarker)))continue;
                        FileGuard.ValidateSettingsDirectory(dir);
                        using(var lease=FileGuard.HoldDirectory(dir)){
                            // A payload, backup, helper, log or extra file means this is not a disposable stub.
                            if(Directory.EnumerateFileSystemEntries(dir).Any(path=>
                                !allowedFiles.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase)))continue;
                            foreach(string f in allowedFiles){
                                string candidate=Path.Combine(dir,f);
                                if(FileGuard.PathExists(candidate))Retry(()=>{FileGuard.RemoveFileSafe(candidate);return true;});
                            }
                        }
                        Retry(()=>{FileGuard.RemoveEmptyDirectorySafe(dir);return true;});
                        removed++;
                    }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                }
            }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        }
        Sweep(targetDir,".update-",[Exe,"previous.exe"]);
        Sweep(tempDir,"CleanupUpdate-",[Exe,"setup.exe"]);
        return removed;
    }

    internal static string Digest(Stream input){
        input.Position=0;
        return Convert.ToHexString(SHA256.HashData(input));
    }

    static void Publish(string source,string target,FileGuard.VerifiedRead current){
        Retry(()=>{FileGuard.PublishRegularFile(source,target,current);return true;});
    }

    internal static void Replace(string target,Guid id,string hash,Func<bool> launch,string previous=null){
        string dir=Stage(target,id),next=Path.Combine(dir,Exe),backup=Path.Combine(dir,"previous.exe");
        FileGuard.ValidateSettingsDirectory(dir);
        bool replaced=false,backedUp=false,marked=false;
        string marker=Path.Combine(dir,RecoveryMarker);
        try{
            using var old=Retry(()=>FileGuard.OpenRegularRead(target,true));
            using var lease=FileGuard.HoldDirectory(dir);
            using(var staged=Retry(()=>FileGuard.OpenRegularRead(next))){
                if((previous!=null&&Digest(old.Stream)!=previous)||Digest(staged.Stream)!=hash||
                    UpdatePackage.Variant(old.Stream)!=UpdatePackage.Variant(staged.Stream)||FileGuard.PathExists(backup))
                    throw new InvalidDataException();
            }
            old.Stream.Position=0;
            FileGuard.WriteNewExport(backup,".exe",old.Stream.CopyTo);
            backedUp=true;
            // A power loss after publication must not expose the backup to stale-file pruning.
            FileGuard.WriteNewText(marker,".marker","recovery-required");
            marked=true;
            Publish(next,target,old);
            replaced=true;
            try{
                using var active=Retry(()=>FileGuard.OpenRegularRead(target));
                if(Digest(active.Stream)!=hash||!launch())throw new IOException("New version failed during startup.");
            }catch{
                using var failed=Retry(()=>FileGuard.OpenRegularRead(target,true));
                Publish(backup,target,failed);
                replaced=false;
                throw;
            }
        }finally{
            // Preserve the only recovery copy if restoration itself failed.
            if(!replaced){
                if(marked)Retry(()=>{FileGuard.RemoveFileSafe(marker);return true;});
                if(backedUp&&FileGuard.PathExists(backup))Retry(()=>{FileGuard.RemoveFileSafe(backup);return true;});
                Clean(dir,Exe);
            }
        }
        Retry(()=>{FileGuard.RemoveFileSafe(marker);return true;});
        Clean(dir,"previous.exe");
        try{ClearSupersededRecoveryCopies(Path.GetDirectoryName(target),id);}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
    }
}
