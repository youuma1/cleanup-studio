using System;
using System.IO;
using System.Threading;
namespace CleanupStudio;
internal static class ProjectGit {
    internal static string Describe(WinGetOutput status,WinGetOutput remote){
        if(status.ExitCode!=0||remote.ExitCode!=0||status.TimedOut||remote.TimedOut||status.Truncated||remote.Truncated)return "unknown";
        return (string.IsNullOrWhiteSpace(status.Output)?"clean":"dirty")+(string.IsNullOrWhiteSpace(remote.Output)?"-local":"");
    }
    internal static string Inspect(string folder,CancellationToken token){
        var git=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Git\cmd\git.exe");
        if(!File.Exists(git))return "unknown";
        var root=new DirectoryInfo(folder);
        while(root!=null&&!Directory.Exists(Path.Combine(root.FullName,".git"))){
            if(File.Exists(Path.Combine(root.FullName,".git")))return "unknown";
            root=root.Parent;
        }
        if(root==null||!FileGuard.SafeDirectory(Path.Combine(root.FullName,".git")))return "unknown";
        using var lease=FileGuard.HoldDirectory(Path.Combine(root.FullName,".git"));
        WinGetOutput Run(params string[] args){
            var info=WinGet.StartInfo(git,["--no-optional-locks","-c","core.fsmonitor=false","-c","core.hooksPath=NUL","-c","core.untrackedCache=false",..args]);
            info.WorkingDirectory=root.FullName;
            info.Environment.Clear();
            info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            info.Environment["GIT_CONFIG_NOSYSTEM"]="1";
            info.Environment["GIT_CONFIG_GLOBAL"]="NUL";
            info.Environment["GIT_TERMINAL_PROMPT"]="0";
            info.Environment["GIT_NO_LAZY_FETCH"]="1";
            return WinGet.Capture(info,TimeSpan.FromSeconds(8),token);
        }
        return Describe(Run("status","--porcelain=v1","--ignore-submodules=all","--untracked-files=normal"),Run("remote"));
    }
}
