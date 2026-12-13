using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    public enum StreamState { Unknown, DefaultOnly, Named }
    internal static class NamedStreams {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,IntPtr data,uint size);

        internal static StreamState Inspect(SafeFileHandle file) {
            const int size=4096, header=24;
            IntPtr buffer=Marshal.AllocHGlobal(size);
            try {
                if(!GetFileInformationByHandleEx(file,7,buffer,size))return StreamState.Unknown;
                bool standard=false;
                for(int offset=0;offset<=size-header;) {
                    int next=Marshal.ReadInt32(buffer,offset), bytes=Marshal.ReadInt32(buffer,offset+4);
                    if(bytes<=0 || (bytes&1)!=0 || bytes>size-offset-header ||
                        (next!=0 && (next<header+bytes || next>size-offset-header)))return StreamState.Unknown;
                    string name=Marshal.PtrToStringUni(IntPtr.Add(buffer,offset+header),bytes/2);
                    if(name!="::$DATA")return StreamState.Named;
                    standard=true;
                    if(next==0)return standard?StreamState.DefaultOnly:StreamState.Unknown;
                    offset+=next;
                }
                return StreamState.Unknown;
            } finally {Marshal.FreeHGlobal(buffer);}
        }
    }
}
