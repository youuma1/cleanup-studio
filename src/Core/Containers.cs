using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;
internal static class Containers {
    internal static async Task<object> Inspect(CancellationToken token) {
        var disks=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        void Add(string path) {
            if(!FileGuard.IsAbsoluteDrivePath(path)||!FileGuard.SafeDirectory(Path.GetDirectoryName(path)))return;
            var info=new FileInfo(path);
            if(info.Exists&&!info.Attributes.HasFlag(FileAttributes.ReparsePoint))disks[path]=info.Length;
        }
        try {
            using var lx=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if(lx!=null)foreach(string key in lx.GetSubKeyNames()) {
                using var distro=lx.OpenSubKey(key);
                if(distro?.GetValue("BasePath") is string dir)Add(Path.Combine(FileGuard.StripExtendedPrefix(dir),"ext4.vhdx"));
            }
            foreach(string suffix in new[]{@"data\ext4.vhdx",@"disk\docker_data.vhdx",@"distro\ext4.vhdx"})
                Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Docker\wsl",suffix));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
        string docker=null;
        string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Docker\Docker\resources\bin\docker.exe");
        if(Path.IsPathFullyQualified(exe)&&File.Exists(exe)&&FileGuard.SafeDirectory(Path.GetDirectoryName(exe))&&
            !File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint)) {
            docker="unavailable";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(6000);
            using var p=new Process {StartInfo=new(exe){
                WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true}};
            p.StartInfo.ArgumentList.Add("--host");
            p.StartInfo.ArgumentList.Add("npipe:////./pipe/docker_engine");
            p.StartInfo.ArgumentList.Add("system");
            p.StartInfo.ArgumentList.Add("df");
            p.StartInfo.Environment.Clear();
            p.StartInfo.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            try {
                p.Start();
                var stdout=p.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr=p.StandardError.ReadToEndAsync(timeout.Token);
                await p.WaitForExitAsync(timeout.Token);
                await stderr;
                var text=await stdout;
                if(p.ExitCode==0&&text.Length<=4096)docker=text.Trim();
            }catch(OperationCanceledException){if(!p.HasExited)p.Kill();token.ThrowIfCancellationRequested();}
            catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
        }
        return new Dictionary<string,object>{["disks"]=disks.Values,["docker"]=docker};
    }
}
