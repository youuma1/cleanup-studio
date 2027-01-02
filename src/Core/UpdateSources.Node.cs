using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;

namespace CleanupStudio;
internal static partial class UpdateSources {
    internal sealed record NodeEnv(string Exe,string Cli,string Manager);

    static IEnumerable<(string Exe,string Dir,string Location)> FindNodes(ProbeEnv env,string[] scoopRoots,string voltaHome){
        var candidates=new List<(string Dir,string Location)>();
        void AddDir(string dir,string loc){if(IsRooted(dir))candidates.Add((dir,loc));}
        AddDir(Combine(env.Programs,"nodejs"),"standard");
        AddDir(env.Var("NVM_SYMLINK"),"nvm");
        AddDir(env.Var("FNM_MULTISHELL_PATH"),"fnm");
        foreach(string fnmRoot in DistinctPaths(env.Var("FNM_DIR"),Combine(env.Roaming,"fnm"),Combine(env.Local,"fnm"))){
            AddDir(Path.Combine(fnmRoot,@"aliases\default\installation"),"fnm");
            foreach(string ver in ChildDirs(Path.Combine(fnmRoot,"node-versions"),16,versionSort:true))
                AddDir(Path.Combine(ver,"installation"),"fnm");
        }
        foreach(string nvmRoot in DistinctPaths(env.Var("NVM_HOME"),Combine(env.Roaming,"nvm"),Combine(env.Local,"nvm")))
            foreach(string ver in ChildDirs(nvmRoot,16,versionSort:true))
                if(ParseDirVersion(ver)!=null)AddDir(ver,"nvm");
        if(IsRooted(voltaHome)){
            foreach(string ver in ChildDirs(Path.Combine(voltaHome,@"tools\image\node"),16,versionSort:true))
                AddDir(ver,"volta");
            AddDir(Path.Combine(voltaHome,"bin"),"volta");
        }
        foreach(string scoop in scoopRoots){
            AddDir(Path.Combine(scoop,@"apps\nodejs\current"),"scoop");
            AddDir(Path.Combine(scoop,@"apps\nodejs-lts\current"),"scoop");
            AddDir(Path.Combine(scoop,"shims"),"scoop");
        }
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (dir,loc) in candidates){
            if(!seen.Add(dir))continue;
            string exe=Path.Combine(dir,"node.exe");
            if(HasFile(exe))yield return (exe,dir,loc);
        }
    }

    static NodeEnv[] NodeCandidates(ProbeEnv env,(string Exe,string Dir,string Location)[] nodes,string voltaHome){
        var tools=new List<NodeEnv>();
        foreach(var (exe,dir,loc) in nodes){
            string cli=Path.Combine(dir,@"node_modules\npm\bin\npm-cli.js");
            if(!HasFile(cli)&&loc=="volta"&&IsRooted(voltaHome))
                cli=ChildDirs(Path.Combine(voltaHome,@"tools\image\npm"),8,versionSort:true)
                    .Select(v=>Path.Combine(v,@"bin\npm-cli.js")).FirstOrDefault(HasFile);
            if(!HasFile(cli))cli=Combine(env.Roaming,@"npm\node_modules\npm\bin\npm-cli.js");
            if(HasFile(cli))tools.Add(new(exe,cli,loc));
        }
        return tools.ToArray();
    }

    // Ask each npm for its own prefix. Different Node versions often share one global tree.
    internal static IEnumerable<(string Label,Tool Bound)> ResolveNodes(Tool tool,CancellationToken token,
        Func<ProcessStartInfo,TimeSpan,CancellationToken,WinGetOutput> runner,Action failed=null){
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var node in tool.Nodes){
            token.ThrowIfCancellationRequested();
            string root;
            var instance=new Tool("npm",node.Exe,[node.Cli]);
            try{
                var result=Invoke(instance,token,query:["root","--global"],scanRunner:runner);
                root=result.Output?.Trim();
                if(result.ExitCode!=0||result.TimedOut||result.Truncated||string.IsNullOrEmpty(root)||
                   root.Any(char.IsControl)||!FileGuard.IsAbsoluteDrivePath(root)||
                   !string.Equals(Path.GetFileName(root),"node_modules",StringComparison.OrdinalIgnoreCase)||
                   !Directory.Exists(root)){failed?.Invoke();continue;}
                root=Path.GetFullPath(root);
                var dir=new DirectoryInfo(root);
                for(var cursor=dir;cursor!=null;cursor=cursor.Parent){
                    if(!cursor.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                    var target=cursor.ResolveLinkTarget(true)??throw new IOException();
                    root=Path.GetFullPath(Path.Combine(target.FullName,Path.GetRelativePath(cursor.FullName,dir.FullName)));
                    break;
                }
                if(!FileGuard.IsAbsoluteDrivePath(root)||!string.Equals(Path.GetFileName(root),"node_modules",StringComparison.OrdinalIgnoreCase)){
                    failed?.Invoke();continue;
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception){
                failed?.Invoke();continue;
            }
            if(!seen.Add(root))continue;
            var hash=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()));
            yield return ("Node · "+node.Manager+" · "+Convert.ToHexString(hash,0,6),
                instance with {Prefix=[node.Cli,"--prefix",Path.GetDirectoryName(root)]});
        }
    }

    internal static Report ScanNodes(Tool tool,CancellationToken token,
        Func<ProcessStartInfo,TimeSpan,CancellationToken,WinGetOutput> runner=null){
        var sw=Stopwatch.StartNew();
        var labels=new List<string>();
        var rows=new List<Package>();
        bool failed=false,timedOut=false,truncated=false;
        int exit=0,ok=0;
        string error=null;
        foreach(var (label,bound) in ResolveNodes(tool,token,runner,()=>failed=true)){
            labels.Add(label);
            try{
                var raw=Invoke(bound,token,scanRunner:runner);
                if(UpdateProviderCatalog.IsTransientNetworkError(raw.Error,raw.TimedOut)&&raw.ExitCode!=0){
                    if(token.WaitHandle.WaitOne(600))token.ThrowIfCancellationRequested();
                    raw=Invoke(bound,token,scanRunner:runner);
                }
                timedOut|=raw.TimedOut;
                truncated|=raw.Truncated;
                var parsed=Parse("npm",raw);
                if(parsed.Error!=null){
                    failed=true;exit=raw.ExitCode;
                    error=SupportDiagnostics.MaskPaths(SupportDiagnostics.DisplayLine(raw.Error));
                    if(error.Length>220)error=error[..220];
                }else ok++;
                foreach(var pkg in parsed.Rows){pkg.Environment=label;rows.Add(pkg);}
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception){
                failed=true;error=e.GetType().Name;
            }
        }
        return new("npm",rows.ToArray(),failed?ok>0?"Partial":"Failed":null,null,sw.ElapsedMilliseconds,exit,timedOut,truncated,error,labels.ToArray());
    }
}
