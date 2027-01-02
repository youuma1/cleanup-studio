using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;

internal sealed class Telemetry {
    [DllImport("kernel32")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [StructLayout(LayoutKind.Sequential)]
    struct Memory {internal uint Length,Load;internal ulong Total,Available,Page,FreePage,Virtual,FreeVirtual,Extended;}
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref Memory memory);
    ulong lastIdle,lastTotal;
    internal object Sample() {
        var mem=new Memory{Length=(uint)Marshal.SizeOf<Memory>()};
        if(!GlobalMemoryStatusEx(ref mem) || !GetSystemTimes(out var idle,out var kernel,out var user))
            throw new IOException();
        ulong total=kernel+user;
        double? cpu=lastTotal!=0 && total>lastTotal ? Math.Clamp(100d-100d*(idle-lastIdle)/(total-lastTotal),0,100):null;
        lastIdle=idle;
        lastTotal=total;
        var system=Path.GetPathRoot(Environment.SystemDirectory);
        var disks=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed).OrderByDescending(d=>d.Name==system)
            .Select(d=>{
                try{return new JObj{["system"]=d.Name==system,["label"]=d.Name[..2],["name"]=d.Name[..2],["free"]=d.TotalFreeSpace,["total"]=d.TotalSize};}
                catch(IOException){return null;}
                catch(UnauthorizedAccessException){return null;}
            }).Where(d=>d!=null && (long)d["total"]>0).ToArray();
        return new JObj{["cpu"]=cpu,["ram"]=mem.Total-mem.Available,["total"]=mem.Total,["disks"]=disks};
    }
}
