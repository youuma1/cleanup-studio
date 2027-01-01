using System;
using System.Runtime.InteropServices;

namespace CleanupStudio;

internal sealed class HardwareSnapshot(long totalRamBytes,long availableRamBytes,long maxVramBytes,long totalVramBytes,int gpuCount,string primaryGpuName){
    public long TotalRamBytes=>totalRamBytes;
    public long AvailableRamBytes=>availableRamBytes;
    public long MaxVramBytes=>maxVramBytes;
    public long TotalVramBytes=>totalVramBytes;
    public int GpuCount=>gpuCount;
    public string PrimaryGpuName=>primaryGpuName;
}

internal static class HardwareCapacity {
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx {
        internal uint Length;
        internal uint MemoryLoad;
        internal ulong TotalPhys;
        internal ulong AvailPhys;
        internal ulong TotalPageFile;
        internal ulong AvailPageFile;
        internal ulong TotalVirtual;
        internal ulong AvailVirtual;
        internal ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("dxgi.dll",ExactSpelling=true)]
    static extern int CreateDXGIFactory1(ref Guid riid,out IDXGIFactory1 factory);

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct DxgiAdapterDesc1 {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]
        internal string Description;
        internal uint VendorId;
        internal uint DeviceId;
        internal uint SubSysId;
        internal uint Revision;
        internal nuint DedicatedVideoMemory;
        internal nuint DedicatedSystemMemory;
        internal nuint SharedSystemMemory;
        internal long AdapterLuid;
        internal uint Flags;
    }

    [ComImport,Guid("770aae78-f26f-4dba-a829-253c83d1b387"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1 {
        [PreserveSig] int SetPrivateData(ref Guid name,uint dataSize,nint data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name,nint unknown);
        [PreserveSig] int GetPrivateData(ref Guid name,ref uint dataSize,nint data);
        [PreserveSig] int GetParent(ref Guid riid,out nint parent);
        [PreserveSig] int EnumAdapters(uint adapter,out nint ppAdapter);
        [PreserveSig] int MakeWindowAssociation(nint windowHandle,uint flags);
        [PreserveSig] int GetWindowAssociation(out nint windowHandle);
        [PreserveSig] int CreateSwapChain(nint device,nint desc,out nint swapChain);
        [PreserveSig] int CreateSoftwareAdapter(nint module,out nint adapter);
        [PreserveSig] int EnumAdapters1(uint adapter,out IDXGIAdapter1 ppAdapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport,Guid("29038f61-3839-4626-91fd-086879011a05"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1 {
        [PreserveSig] int SetPrivateData(ref Guid name,uint dataSize,nint data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name,nint unknown);
        [PreserveSig] int GetPrivateData(ref Guid name,ref uint dataSize,nint data);
        [PreserveSig] int GetParent(ref Guid riid,out nint parent);
        [PreserveSig] int EnumOutputs(uint output,out nint ppOutput);
        [PreserveSig] int GetDesc(nint desc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName,out long umdVersion);
        [PreserveSig] int GetDesc1(out DxgiAdapterDesc1 desc);
    }

    const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    const uint DxgiAdapterFlagSoftware = 2;

    internal static HardwareSnapshot Probe() {
        long totalRam = 0, availRam = 0;
        try {
            var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if(GlobalMemoryStatusEx(ref mem)) {
                totalRam = (long)Math.Min(mem.TotalPhys,(ulong)long.MaxValue);
                availRam = (long)Math.Min(mem.AvailPhys,(ulong)long.MaxValue);
            }
        } catch { /* ignore */ }

        long maxVram = 0, totalVram = 0;
        int gpuCount = 0;
        string primaryGpu = "";

        IDXGIFactory1 factory = null;
        try {
            Guid iid = typeof(IDXGIFactory1).GUID;
            if(CreateDXGIFactory1(ref iid,out factory)==0 && factory!=null) {
                for(uint i=0;i<16;i++) {
                    IDXGIAdapter1 adapter = null;
                    try {
                        int hr = factory.EnumAdapters1(i,out adapter);
                        if(hr==DxgiErrorNotFound || hr!=0 || adapter==null)break;
                        if(adapter.GetDesc1(out var desc)!=0)continue;
                        if((desc.Flags & DxgiAdapterFlagSoftware)!=0)continue;
                        long vram = (long)Math.Min((ulong)desc.DedicatedVideoMemory,(ulong)long.MaxValue);
                        gpuCount++;
                        totalVram = totalVram > long.MaxValue - vram ? long.MaxValue : totalVram + vram;
                        if(vram>maxVram || (maxVram==0 && string.IsNullOrEmpty(primaryGpu))) {
                            maxVram = vram;
                            primaryGpu = (desc.Description??"").Trim();
                        }
                    } finally {
                        if(adapter!=null)Marshal.FinalReleaseComObject(adapter);
                    }
                }
            }
        } catch {
            // Headless or DXGI unavailable; fall back to RAM-only estimate.
        } finally {
            if(factory!=null)Marshal.FinalReleaseComObject(factory);
        }

        return new HardwareSnapshot(totalRam,availRam,maxVram,totalVram,gpuCount,primaryGpu);
    }

    internal static (long EstimatedBytes,string Fit) EstimateFit(
        long weightBytes,long kvPer1kFp16,int contextK,bool kvQ8,HardwareSnapshot hw) {
        if(weightBytes<=0 || hw==null || (hw.TotalRamBytes<=0 && hw.MaxVramBytes<=0))
            return (0,"unknown");
        long kvPer1k = kvPer1kFp16>0 ? kvPer1kFp16 : Math.Max(32L*1024*1024,weightBytes/64);
        double kvScale = kvQ8 ? 0.53 : 1.0;
        double estimate = weightBytes * 1.06 + kvPer1k * kvScale * Math.Max(1,contextK) + 256L*1024*1024;
        if(estimate>=long.MaxValue)return (long.MaxValue,"too-large");
        long estimated = (long)estimate;

        // Usable VRAM leaves ~10% headroom for OS/compositor; usable RAM leaves ~20% for OS.
        long usableVram = (long)(hw.MaxVramBytes * 0.90);
        long usableRam = (long)(hw.TotalRamBytes * 0.80);
        long combined = usableVram + usableRam;

        if(hw.MaxVramBytes>=1024L*1024*1024 && estimated<=usableVram)return (estimated,"vram");
        if(hw.MaxVramBytes>=1024L*1024*1024 && estimated<=combined)return (estimated,"hybrid");
        if(estimated<=usableRam)return (estimated,"ram");
        if(estimated<=hw.TotalRamBytes+hw.MaxVramBytes)return (estimated,"tight");
        return (estimated,"too-large");
    }
}
