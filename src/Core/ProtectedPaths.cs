using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;

namespace CleanupStudio;

// Central policy for data that must never be moved by generic cleanup/quarantine paths.
// Virtual disks and WSL/Docker roots are excluded even if a caller forges an ID or a path.
internal static class ProtectedPaths {
    internal static bool IsVirtualDiskPath(string path) {
        if(string.IsNullOrWhiteSpace(path))return false;
        string clean=path.Trim();
        return clean.EndsWith(".vhdx",StringComparison.OrdinalIgnoreCase) ||
               clean.EndsWith(".vhd",StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] ProtectedVirtualDiskRoots() {
        var roots=new List<string>();
        void Add(string path) {
            if(string.IsNullOrWhiteSpace(path))return;
            try {
                string full=Path.GetFullPath(FileGuard.IsAbsoluteDrivePath(path)?FileGuard.StripExtendedPrefix(path):path);
                full=full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                if(full.Length>2)roots.Add(full);
            } catch {
                // A malformed registry path must not break unrelated cleanup.
            }
        }

        try {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(!string.IsNullOrWhiteSpace(local)) {
                Add(Path.Combine(local,"Docker","wsl"));
                Add(Path.Combine(local,"Docker","wsl","data"));
                Add(Path.Combine(local,"Docker","wsl","disk"));
                Add(Path.Combine(local,"Docker","wsl","distro"));
            }
        } catch {}

        try {
            using var lx=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if(lx!=null)foreach(string key in lx.GetSubKeyNames()) {
                using var distro=lx.OpenSubKey(key);
                if(distro?.GetValue("BasePath") is string basePath)Add(basePath);
            }
        } catch {}
        return roots.ToArray();
    }

    internal static bool IsUnderRoot(string path,string root) {
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(root))return false;
        string p=NormalizeForCompare(path),r=NormalizeForCompare(root);
        if(p.Length==0||r.Length==0)return false;
        return p.Equals(r,StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(r+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInProtectedVirtualDiskRoot(string path,string[] roots=null) {
        if(string.IsNullOrWhiteSpace(path))return false;
        if(string.IsNullOrWhiteSpace(Path.GetPathRoot(path)))return false;
        foreach(string root in roots??ProtectedVirtualDiskRoots())
            if(IsUnderRoot(path,root))return true;
        return false;
    }

    internal static void EnsureFileAllowed(string path,string[] roots=null) {
        if(IsVirtualDiskPath(path))
            throw new IOException("Защищённый виртуальный диск нельзя переносить в корзину приложения: "+path);
        if(IsInProtectedVirtualDiskRoot(path,roots))
            throw new IOException("Файл внутри каталога WSL/Docker защищён от переноса: "+path);
    }

    internal static void EnsureDirectoryAllowed(string path,string[] roots=null) {
        if(IsVirtualDiskPath(path))
            throw new IOException("Каталог виртуального диска защищён от переноса: "+path);
        if(IsInProtectedVirtualDiskRoot(path,roots))
            throw new IOException("Каталог WSL/Docker защищён от переноса: "+path);
    }

    internal static void EnsureEntryAllowed(string path,bool directory,string[] roots=null) {
        if(directory)EnsureDirectoryAllowed(path,roots);
        else EnsureFileAllowed(path,roots);
    }

    static string NormalizeForCompare(string path) {
        try {
            string plain=FileGuard.IsAbsoluteDrivePath(path)?FileGuard.StripExtendedPrefix(path):path;
            string full=Path.GetFullPath(plain);
            return full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        } catch {
            return (path??"").TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        }
    }
}
