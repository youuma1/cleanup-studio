using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    public enum StreamState { Unknown, DefaultOnly, ZoneIdentifierOnly, Named }
    internal static class NamedStreams {
        internal const int MaxZoneIdentifierBytes=64*1024;
        const string ZoneIdentifierStream=":Zone.Identifier:$DATA";
        const uint BackupAlternateData=4u;
        const int StreamIdHeaderSize=20;

        internal static bool IsSafe(StreamState state)=>
            state is StreamState.DefaultOnly or StreamState.ZoneIdentifierOnly;

        [StructLayout(LayoutKind.Sequential,Pack=4)]
        struct Win32StreamId {
            public uint StreamId;
            public uint StreamAttributes;
            public long Size;
            public uint StreamNameSize;
        }

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,IntPtr data,uint size);

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool BackupRead(SafeFileHandle hFile,IntPtr lpBuffer,uint nNumberOfBytesToRead,
            out uint lpNumberOfBytesRead,bool bAbort,bool bProcessSecurity,ref IntPtr lpContext);

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool BackupWrite(SafeFileHandle hFile,IntPtr lpBuffer,uint nNumberOfBytesToWrite,
            out uint lpNumberOfBytesWritten,bool bAbort,bool bProcessSecurity,ref IntPtr lpContext);

        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool BackupSeek(SafeFileHandle hFile,uint dwLowBytesToSeek,uint dwHighBytesToSeek,
            out uint lpdwLowByteSeeked,out uint lpdwHighByteSeeked,ref IntPtr lpContext);

        internal static StreamState Inspect(SafeFileHandle file) {
            const int size=4096, header=24;
            IntPtr buffer=Marshal.AllocHGlobal(size);
            try {
                if(!GetFileInformationByHandleEx(file,7,buffer,size))return StreamState.Unknown;
                bool standard=false;
                bool hasZone=false;
                for(int offset=0;offset<=size-header;) {
                    int next=Marshal.ReadInt32(buffer,offset), bytes=Marshal.ReadInt32(buffer,offset+4);
                    if(bytes<=0 || (bytes&1)!=0 || bytes>size-offset-header ||
                        (next!=0 && (next<header+bytes || next>size-offset-header)))return StreamState.Unknown;
                    string name=Marshal.PtrToStringUni(IntPtr.Add(buffer,offset+header),bytes/2);
                    if(name=="::$DATA")standard=true;
                    else if(name.Equals(ZoneIdentifierStream,StringComparison.OrdinalIgnoreCase))hasZone=true;
                    else return StreamState.Named;
                    if(next==0)return !standard?StreamState.Unknown:hasZone?StreamState.ZoneIdentifierOnly:StreamState.DefaultOnly;
                    offset+=next;
                }
                return StreamState.Unknown;
            } finally {Marshal.FreeHGlobal(buffer);}
        }

        // Reads :Zone.Identifier:$DATA directly from an already-open exclusive handle via BackupRead,
        // avoiding share violations and TOCTOU races. Uses BackupSeek to skip large default streams in O(1).
        internal static bool TryReadZoneIdentifier(SafeFileHandle handle,out byte[] data) {
            data=null;
            IntPtr ctx=IntPtr.Zero;
            IntPtr buffer=Marshal.AllocHGlobal(4096);
            try {
                while(true) {
                    if(!BackupRead(handle,buffer,StreamIdHeaderSize,out uint read,false,false,ref ctx)) {
                        int err=Marshal.GetLastWin32Error();
                        if(err==38)return false; // ERROR_HANDLE_EOF
                        throw new Win32Exception(err,"Не удалось прочитать Zone.Identifier.");
                    }
                    if(read==0)return false;
                    if(read!=StreamIdHeaderSize)throw new IOException("unexpectedStreams");
                    var sid=Marshal.PtrToStructure<Win32StreamId>(buffer);
                    string name="";
                    if(sid.StreamNameSize>0) {
                        if(sid.StreamNameSize>4096 || (sid.StreamNameSize&1)!=0)throw new IOException("unexpectedStreams");
                        if(!BackupRead(handle,buffer,sid.StreamNameSize,out read,false,false,ref ctx)||read!=sid.StreamNameSize)
                            throw new Win32Exception(Marshal.GetLastWin32Error(),"Не удалось прочитать имя потока Zone.Identifier.");
                        name=Marshal.PtrToStringUni(buffer,(int)read/2);
                    }
                    if(sid.StreamId==BackupAlternateData && name.Equals(ZoneIdentifierStream,StringComparison.OrdinalIgnoreCase)) {
                        if(sid.Size<0 || sid.Size>MaxZoneIdentifierBytes)throw new IOException("unexpectedStreams");
                        int length=(int)sid.Size;
                        var result=new byte[length];
                        int offset=0;
                        while(offset<length) {
                            uint take=(uint)Math.Min(4096,length-offset);
                            if(!BackupRead(handle,buffer,take,out read,false,false,ref ctx)||read==0)
                                throw new IOException("unexpectedStreams");
                            Marshal.Copy(buffer,result,offset,(int)read);
                            offset+=(int)read;
                        }
                        data=result;
                        return true;
                    }
                    if(sid.Size>0) {
                        uint low=(uint)(sid.Size & 0xFFFFFFFFL);
                        uint high=(uint)((sid.Size>>32) & 0xFFFFFFFFL);
                        if(!BackupSeek(handle,low,high,out uint seekLow,out uint seekHigh,ref ctx)) {
                            // Fallback bounded read skip if BackupSeek is unsupported for this stream.
                            long rem=sid.Size;
                            while(rem>0) {
                                uint take=(uint)Math.Min(4096,rem);
                                if(!BackupRead(handle,buffer,take,out read,false,false,ref ctx)||read==0)break;
                                rem-=read;
                            }
                        } else {
                            long moved=((long)seekHigh<<32)|seekLow;
                            if(moved<sid.Size) {
                                long rem=sid.Size-moved;
                                while(rem>0) {
                                    uint take=(uint)Math.Min(4096,rem);
                                    if(!BackupRead(handle,buffer,take,out read,false,false,ref ctx)||read==0)break;
                                    rem-=read;
                                }
                            }
                        }
                    }
                }
            } finally {
                BackupRead(handle,IntPtr.Zero,0,out _,true,false,ref ctx);
                Marshal.FreeHGlobal(buffer);
            }
        }

        // Writes :Zone.Identifier:$DATA directly through an already-open exclusive handle via BackupWrite.
        internal static void WriteZoneIdentifier(SafeFileHandle destHandle,byte[] data) {
            if(data==null)return;
            if(data.Length>MaxZoneIdentifierBytes)throw new IOException("unexpectedStreams");
            byte[] nameBytes=Encoding.Unicode.GetBytes(ZoneIdentifierStream);
            var sid=new Win32StreamId {
                StreamId=BackupAlternateData,
                StreamAttributes=0,
                Size=data.Length,
                StreamNameSize=(uint)nameBytes.Length
            };
            IntPtr ctx=IntPtr.Zero;
            IntPtr hdr=Marshal.AllocHGlobal(StreamIdHeaderSize);
            IntPtr namePtr=Marshal.AllocHGlobal(nameBytes.Length);
            IntPtr payPtr=data.Length>0?Marshal.AllocHGlobal(data.Length):IntPtr.Zero;
            try {
                Marshal.StructureToPtr(sid,hdr,false);
                Marshal.Copy(nameBytes,0,namePtr,nameBytes.Length);
                if(!BackupWrite(destHandle,hdr,StreamIdHeaderSize,out uint written,false,false,ref ctx)||written!=StreamIdHeaderSize)
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не удалось записать заголовок Zone.Identifier.");
                if(!BackupWrite(destHandle,namePtr,(uint)nameBytes.Length,out written,false,false,ref ctx)||written!=(uint)nameBytes.Length)
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не удалось записать имя потока Zone.Identifier.");
                if(data.Length>0) {
                    Marshal.Copy(data,0,payPtr,data.Length);
                    if(!BackupWrite(destHandle,payPtr,(uint)data.Length,out written,false,false,ref ctx)||written!=(uint)data.Length)
                        throw new Win32Exception(Marshal.GetLastWin32Error(),"Не удалось записать данные Zone.Identifier.");
                }
            } finally {
                BackupWrite(destHandle,IntPtr.Zero,0,out _,true,false,ref ctx);
                if(payPtr!=IntPtr.Zero)Marshal.FreeHGlobal(payPtr);
                Marshal.FreeHGlobal(namePtr);
                Marshal.FreeHGlobal(hdr);
            }
        }
    }
}
