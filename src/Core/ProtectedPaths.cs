using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;

namespace CleanupStudio;

// Central policy for data that must never be moved by generic cleanup/quarantine paths.
// Virtual disks and WSL/Docker roots are excluded even if a caller forges an ID or a path.
// Discovery is fail-closed: when protected roots cannot be fully enumerated, destructive mutations refuse.
internal static class ProtectedPaths {
    internal sealed record ProtectedRootsSnapshot(string[] Roots, bool Complete, string FailureReason);

    // Optional test hooks for synthetic policy checks without mutating live HKCU/environment state.
    internal static Func<string> LocalAppDataProvider;
    internal static Func<IEnumerable<string>> LxssBasePathsProvider;

    internal static bool IsVirtualDiskPath(string path) {
        if(string.IsNullOrWhiteSpace(path))return false;
        string clean=path.Trim();
        return clean.EndsWith(".vhdx",StringComparison.OrdinalIgnoreCase) ||
               clean.EndsWith(".vhd",StringComparison.OrdinalIgnoreCase);
    }

    internal static ProtectedRootsSnapshot DiscoverVirtualDiskRoots() {
        var roots=new List<string>();
        bool complete=true;
        string failureReason=null;

        void Fail(string reason, Exception error=null) {
            complete=false;
            failureReason??=reason;
            if(error!=null)Debug.WriteLine("ProtectedPaths."+reason+": "+error.GetType().Name);
        }

        void Add(string path, bool strict) {
            if(string.IsNullOrWhiteSpace(path))return;
            string trimmed=path.Trim();
            if(trimmed.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase)) {
                if(strict)Fail("volumeGuidProtectedRoot");
                return;
            }
            try {
                string plain=FileGuard.IsAbsoluteDrivePath(trimmed)?FileGuard.StripExtendedPrefix(trimmed):trimmed;
                string full=Path.GetFullPath(plain);
                full=full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                if(full.Length>2)roots.Add(full);
                else if(strict)Fail("invalidProtectedRoot");
            } catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) {
                if(strict)Fail("unparsedProtectedRoot",ex);
                else Debug.WriteLine(ex.GetType().Name);
            }
        }

        try {
            string local=(LocalAppDataProvider??(() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))();
            if(string.IsNullOrWhiteSpace(local)) {
                Fail("localAppDataUnavailable");
            } else {
                Add(Path.Combine(local,"Docker","wsl"),strict:true);
                Add(Path.Combine(local,"Docker","wsl","data"),strict:true);
                Add(Path.Combine(local,"Docker","wsl","disk"),strict:true);
                Add(Path.Combine(local,"Docker","wsl","distro"),strict:true);
            }
        } catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException or PlatformNotSupportedException or ArgumentException) {
            Fail("localAppDataUnavailable",ex);
        }

        if(LxssBasePathsProvider!=null) {
            try {
                var items=LxssBasePathsProvider();
                if(items!=null) {
                    foreach(string basePath in items) {
                        if(basePath==null)continue;
                        if(string.IsNullOrWhiteSpace(basePath)) { Fail("emptyLxssBasePath"); continue; }
                        Add(basePath,strict:true);
                    }
                }
            } catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException or ObjectDisposedException) {
                Fail("lxssDiscoveryIncomplete",ex);
            }
        } else {
            try {
                using var lx=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                if(lx!=null) {
                    foreach(string key in lx.GetSubKeyNames()) {
                        try {
                            using var distro=lx.OpenSubKey(key);
                            if(distro==null) { Fail("lxssSubkeyInaccessible"); continue; }
                            object raw=distro.GetValue("BasePath");
                            if(raw==null)continue;
                            if(raw is string basePath) {
                                if(string.IsNullOrWhiteSpace(basePath))Fail("emptyLxssBasePath");
                                else Add(basePath,strict:true);
                            } else {
                                Fail("invalidLxssBasePathType");
                            }
                        } catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException or ObjectDisposedException) {
                            Fail("lxssSubkeyInaccessible",ex);
                        }
                    }
                }
            } catch(Exception ex) when(ex is UnauthorizedAccessException or SecurityException or IOException or ObjectDisposedException) {
                Fail("lxssDiscoveryIncomplete",ex);
            }
        }

        return new ProtectedRootsSnapshot(roots.ToArray(),complete,failureReason);
    }

    internal static string[] ProtectedVirtualDiskRoots() => DiscoverVirtualDiskRoots().Roots;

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

    internal static void EnsureFileAllowed(string path,ProtectedRootsSnapshot snapshot) {
        if(IsVirtualDiskPath(path))
            throw new IOException("Защищённый виртуальный диск нельзя переносить в корзину приложения: "+path);
        snapshot??=DiscoverVirtualDiskRoots();
        if(!snapshot.Complete)
            throw new IOException("Не удалось полностью определить защищённые каталоги WSL/Docker ("+snapshot.FailureReason+"): "+path);
        if(IsInProtectedVirtualDiskRoot(path,snapshot.Roots))
            throw new IOException("Файл внутри каталога WSL/Docker защищён от переноса: "+path);
    }

    internal static void EnsureFileAllowed(string path,string[] roots=null) {
        if(roots==null) { EnsureFileAllowed(path,(ProtectedRootsSnapshot)null); return; }
        if(IsVirtualDiskPath(path))
            throw new IOException("Защищённый виртуальный диск нельзя переносить в корзину приложения: "+path);
        if(IsInProtectedVirtualDiskRoot(path,roots))
            throw new IOException("Файл внутри каталога WSL/Docker защищён от переноса: "+path);
    }

    static bool OverlapsProtectedRoot(string path,string[] roots) {
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(Path.GetPathRoot(path)))return false;
        foreach(string root in roots)
            if(IsUnderRoot(path,root)||IsUnderRoot(root,path))return true;
        return false;
    }

    internal static void EnsureDirectoryAllowed(string path,ProtectedRootsSnapshot snapshot) {
        if(IsVirtualDiskPath(path))
            throw new IOException("Каталог виртуального диска защищён от переноса: "+path);
        snapshot??=DiscoverVirtualDiskRoots();
        if(!snapshot.Complete)
            throw new IOException("Не удалось полностью определить защищённые каталоги WSL/Docker ("+snapshot.FailureReason+"): "+path);
        if(OverlapsProtectedRoot(path,snapshot.Roots))
            throw new IOException("Каталог WSL/Docker защищён от переноса: "+path);
    }

    internal static void EnsureDirectoryAllowed(string path,string[] roots=null) {
        if(roots==null) { EnsureDirectoryAllowed(path,(ProtectedRootsSnapshot)null); return; }
        if(IsVirtualDiskPath(path))
            throw new IOException("Каталог виртуального диска защищён от переноса: "+path);
        if(OverlapsProtectedRoot(path,roots))
            throw new IOException("Каталог WSL/Docker защищён от переноса: "+path);
    }

    internal static void EnsureEntryAllowed(string path,bool directory,ProtectedRootsSnapshot snapshot) {
        if(directory)EnsureDirectoryAllowed(path,snapshot);
        else EnsureFileAllowed(path,snapshot);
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
        } catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException) {
            Debug.WriteLine(ex.GetType().Name);
            return (path??"").TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        }
    }
}
