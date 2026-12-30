using System;
using System.IO;
using System.Threading;
namespace CleanupStudio;
internal static class ProjectGit {
    internal static string Describe(WinGetOutput status,WinGetOutput remote){
        if(status.ExitCode!=0||remote.ExitCode!=0||status.TimedOut||remote.TimedOut||status.Truncated||remote.Truncated)return "unknown";
        return (string.IsNullOrWhiteSpace(status.Output)?"clean":"dirty")+(string.IsNullOrWhiteSpace(remote.Output)?"-local":"");
    }
    internal static bool PassiveConfig(WinGetOutput result){
        if(result.ExitCode!=0||result.TimedOut||result.Truncated||!string.IsNullOrWhiteSpace(result.Error)||result.Output==null)return false;
        foreach(var key in result.Output.Split('\0',StringSplitOptions.RemoveEmptyEntries)){
            if(key.Split('.')[0].ToLowerInvariant() is "filter" or "include" or "includeif" or "extensions"||
                key.Equals("core.worktree",StringComparison.OrdinalIgnoreCase))return false;
        }
        return true;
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
        // A clean filter can execute arbitrary programs during a status read.
        // Hold the checked config against writes and reject alternate config roots.
        var metadata=Path.Combine(root.FullName,".git");
        if(FileGuard.PathExists(Path.Combine(metadata,"commondir")))return "unknown";
        var config=Path.Combine(metadata,"config");
        using var held=FileGuard.OpenRegularRead(config);
        if(!PassiveConfig(Run("config","--file",config,"--no-includes","--null","--name-only","--list")))return "unknown";
        return Describe(Run("status","--porcelain=v1","--ignore-submodules=all","--untracked-files=normal"),Run("remote"));
    }
}
