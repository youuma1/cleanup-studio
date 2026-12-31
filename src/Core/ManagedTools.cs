using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanupStudio;
internal static partial class UpdateSources {
    // Bind the command to the native scan row. No executable, arguments or module from the web view.
    internal static (string Command,string Version) ManagedTool(Tool tool,Package row,CancellationToken token,
        string approved=null,Func<ProcessStartInfo,TimeSpan,CancellationToken,WinGetOutput> runner=null){
        if(row.Pinned||row.Manager!=tool.Name||tool.Prefix.Length!=0||!Path.IsPathFullyQualified(tool.Exe)
            ||!tool.Exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException();
        string bin=null;
        string Read(bool change,params string[] args){
            token.ThrowIfCancellationRequested();
            var psi=WinGet.StartInfo(tool.Exe,args);
            psi.WorkingDirectory=Path.GetDirectoryName(tool.Exe);
            if(bin!=null)psi.Environment["GOBIN"]=tool.ExtraPath;
            var timeout=change?TimeSpan.FromMinutes(15):TimeSpan.FromSeconds(20);
            var result=runner==null?WinGet.Capture(psi,timeout,token,change):runner(psi,timeout,token);
            token.ThrowIfCancellationRequested();
            if(result.TimedOut||result.ExitCode!=0||(!change&&result.Truncated))throw new InvalidOperationException();
            return WinGet.Escape.Replace(result.Output??"","");
        }
        (string[] Args,string Version) Inspect(){
            if(tool.Name=="Go"&&Regex.IsMatch(row.Id,@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,100}\z")){
                bin=Path.Combine(tool.ExtraPath,row.Id+".exe");
                var output=Read(false,"version","-m",bin);
                var path=Regex.Match(output,@"(?m)^\s*path\t([^\s]+)\s*$").Groups[1].Value;
                var mod=Regex.Match(output,@"(?m)^\s*mod\t([^\s]+)\t(v[0-9][0-9a-zA-Z.+_-]*)(?:\s|$)");
                if(IsValidGoModule(path)&&mod.Success&&!output.Contains("=>",StringComparison.Ordinal)&&
                    (path==mod.Groups[1].Value||path.StartsWith(mod.Groups[1].Value+"/",StringComparison.Ordinal))&&
                    path.EndsWith("/"+row.Id,StringComparison.Ordinal))
                    return (["install",path+"@latest"],mod.Groups[2].Value);
            }else if(tool.Name=="Poetry"){
                var version=Regex.Match(Read(false,"--version").Trim(),@"\APoetry \(version ([0-9][\w.+-]*)\)\z");
                if(version.Success)return (["self","update"],version.Groups[1].Value);
            }else if(tool.Name=="vcpkg"&&Regex.IsMatch(row.Id,@"\A[a-z0-9][a-z0-9-]*:[a-z0-9][a-z0-9-]*\z")){
                var found=Parse("vcpkg",new WinGetOutput{Output=Read(false,"list")}).Rows.Single(x=>x.Id==row.Id);
                return (["upgrade",row.Id,"--no-dry-run"],found.Installed);
            }
            throw new InvalidDataException();
        }
        var before=Inspect();
        string command=tool.Name.ToLowerInvariant()+" "+string.Join(" ",before.Args);
        if(approved==null)return (command,before.Version);
        if(approved!=command+"\n"+before.Version)throw new InvalidOperationException();
        Read(true,before.Args);
        var after=Inspect();
        if(!before.Args.SequenceEqual(after.Args))throw new InvalidDataException();
        return (command,after.Version);
    }
}
