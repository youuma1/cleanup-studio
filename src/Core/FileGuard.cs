using System;
using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Collections.Generic;
using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    public static class FileGuard {
        const string ExtendedPathPrefix = @"\\?\";
        const uint DeleteAndReadAttributes = 0x10080;
        const uint OpenReparsePoint = 0x00200000;
        const uint DirectoryOpenFlags = OpenReparsePoint | 0x02000000;
        const uint UnsafeDirectoryAttributes = 0x00441400;
        const uint UnsafeAttributes = 0x00441415; // recall, offline, reparse, directory, system, read-only
        [StructLayout(LayoutKind.Sequential)]
        struct FileInfo {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        // FILE_ID_INFO uses a 64-bit volume serial and an opaque 16-byte identifier.
        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct FileKey(ulong Volume,ulong Low,ulong High) {
            internal bool Valid=>(Low|High)!=0;
            internal string Key=>$"{Volume:X}:{High:X}:{Low:X}";
        }
        [DllImport("kernel32.dll",SetLastError=true,EntryPoint="GetFileInformationByHandleEx")]
        static extern bool ReadFileId(SafeFileHandle handle,int kind,out FileKey key,uint size);

        static FileKey Identity(SafeFileHandle handle,FileInfo data,out bool extended){
            extended=ReadFileId(handle,18,out var key,24);
            if(!extended){
                int error=Marshal.GetLastWin32Error();
                key=LegacyIdentity(error,data.Volume,data.IndexHigh,data.IndexLow);
            }
            if(!key.Valid)throw new IOException("missingFileIdentity");
            return key;
        }

        internal static FileKey LegacyIdentity(int error,uint volume,uint high,uint low){
            if(error is not (1 or 50 or 87 or 120))throw new Win32Exception(error);
            return new(volume,((ulong)high<<32)|low,0);
        }

        internal sealed class DirectoryLease : IDisposable {
            readonly List<SafeFileHandle> handles=new List<SafeFileHandle>();
            internal string PinnedPath;
            internal FileKey Id;
            internal bool Extended;
            internal DateTime Written;
            internal int Count=>handles.Count;
            internal SafeFileHandle Last {get{return handles[handles.Count-1];}}
            internal void Add(SafeFileHandle handle) {handles.Add(handle);}
            public void Dispose() {foreach(var handle in handles)handle.Dispose();}
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="CreateFileW", ExactSpelling=true)]
        static extern SafeFileHandle NativeCreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);

        public static bool IsCloud(uint attributes)=>(attributes&0x441000u)!=0;

        // Check before requesting a handle. Keep the handle-based checks for races.
        static SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template) {
            if(disposition==3) {
                uint attrs=GetFileAttributes(path);
                if(attrs==uint.MaxValue||IsCloud(attrs)) {
                    int error=attrs==uint.MaxValue?Marshal.GetLastWin32Error():5;
                    Marshal.SetLastPInvokeError(error);
                    return new SafeFileHandle(IntPtr.Zero,true);
                }
            }
            return NativeCreateFile(path,access,share,security,disposition,flags,template);
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfo data);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file,[Out] char[] path,uint size,uint flags);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref int info,uint size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr info,uint size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint GetFileAttributes(string path);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool CreateDirectory(string path,IntPtr security);
        [StructLayout(LayoutKind.Sequential)]
        struct StoragePropertyQuery {
            public uint PropertyId, QueryType;
            public byte AdditionalParameters;
        }
        [StructLayout(LayoutKind.Sequential, Size=12)]
        struct DeviceSeekPenaltyDescriptor {
            public uint Version, Size;
            [MarshalAs(UnmanagedType.U1)]
            public bool IncursSeekPenalty;
        }
        [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle device,uint code,ref StoragePropertyQuery input,uint inputSize,
            out DeviceSeekPenaltyDescriptor output,uint outputSize,out uint returned,IntPtr overlapped);

        [DllImport("kernel32.dll", EntryPoint="DeviceIoControl", ExactSpelling=true, SetLastError=true)]
        static extern bool QueryStorageDevice(SafeFileHandle device,uint code,ref StoragePropertyQuery input,uint inputSize,
            [Out] byte[] output,uint outputSize,out uint returned,IntPtr overlapped);

        [DllImport("kernel32.dll", EntryPoint="DeviceIoControl", ExactSpelling=true, SetLastError=true)]
        static extern bool DeviceIoControlBytes(SafeFileHandle device,uint code,byte[] input,uint inputSize,
            [Out] byte[] output,uint outputSize,out uint returned,IntPtr overlapped);

        const uint IoReparseTagMountPoint=0xA0000003u;
        const uint FsctlSetReparsePoint=0x000900A4u;
        const uint FsctlGetReparsePoint=0x000900A8u;
        const uint FsctlDeleteReparsePoint=0x000900ACu;

        internal static bool SupportsJunction(string path) {
            if(String.IsNullOrWhiteSpace(path))return false;
            try {
                string clean=StripExtendedPrefix(Path.GetFullPath(path));
                if(clean.Length<2||clean[1]!=':'||!char.IsAsciiLetter(clean[0]))return false;
                var drive=new DriveInfo(clean[..3]);
                return drive.DriveType is DriveType.Fixed or DriveType.Removable &&
                    (string.Equals(drive.DriveFormat,"NTFS",StringComparison.OrdinalIgnoreCase)||
                     string.Equals(drive.DriveFormat,"ReFS",StringComparison.OrdinalIgnoreCase));
            } catch {return false;}
        }

        internal static void CreateJunction(string junctionPath,string targetPath) {
            junctionPath=NormalizePath(junctionPath);
            targetPath=NormalizePath(targetPath);
            if(!IsAbsoluteDrivePath(StripExtendedPrefix(junctionPath))||!IsAbsoluteDrivePath(StripExtendedPrefix(targetPath)))
                throw new IOException("junctionRequiresLocalDrive");
            if(!SupportsJunction(junctionPath))throw new IOException("junctionUnsupportedFilesystem");
            if(!SafeDirectory(targetPath))throw new IOException("junctionInvalidTarget");
            string cleanTarget=StripExtendedPrefix(targetPath).TrimEnd('\\');
            if(cleanTarget.Length==2&&cleanTarget[1]==':')cleanTarget+="\\";
            string sub=@"\??\"+cleanTarget;
            byte[] subBytes=Encoding.Unicode.GetBytes(sub);
            byte[] printBytes=Encoding.Unicode.GetBytes(cleanTarget);
            int dataLen=8+subBytes.Length+2+printBytes.Length+2;
            if(dataLen>16000)throw new IOException("junctionPathTooLong");
            byte[] buf=new byte[8+dataLen];
            BitConverter.TryWriteBytes(buf.AsSpan(0,4),IoReparseTagMountPoint);
            BitConverter.TryWriteBytes(buf.AsSpan(4,2),(ushort)dataLen);
            BitConverter.TryWriteBytes(buf.AsSpan(8,2),(ushort)0);
            BitConverter.TryWriteBytes(buf.AsSpan(10,2),(ushort)subBytes.Length);
            BitConverter.TryWriteBytes(buf.AsSpan(12,2),(ushort)(subBytes.Length+2));
            BitConverter.TryWriteBytes(buf.AsSpan(14,2),(ushort)printBytes.Length);
            Buffer.BlockCopy(subBytes,0,buf,16,subBytes.Length);
            Buffer.BlockCopy(printBytes,0,buf,16+subBytes.Length+2,printBytes.Length);

            string nativeJunction=NativePath(junctionPath);
            if(!CreateDirectory(nativeJunction,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
            try {
                using var handle=NativeCreateFile(nativeJunction,0x40000000u,0,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
                if(!DeviceIoControlBytes(handle,FsctlSetReparsePoint,buf,(uint)buf.Length,null,0,out _,IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            } catch {
                try{Directory.Delete(nativeJunction,false);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
                throw;
            }
        }

        internal static bool TryReadJunctionTarget(string junctionPath,out string targetPath) {
            targetPath=null;
            if(String.IsNullOrWhiteSpace(junctionPath))return false;
            try {
                string native=NativePath(NormalizePath(junctionPath));
                uint attrs=GetFileAttributes(native);
                if(attrs==uint.MaxValue||(attrs&0x410u)!=0x410u)return false;
                using var handle=NativeCreateFile(native,0x80u,7u,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero);
                if(handle.IsInvalid)return false;
                byte[] buf=new byte[16384];
                if(!DeviceIoControlBytes(handle,FsctlGetReparsePoint,null,0,buf,(uint)buf.Length,out uint returned,IntPtr.Zero)||returned<16)
                    return false;
                if(BitConverter.ToUInt32(buf,0)!=IoReparseTagMountPoint)return false;
                ushort subOff=BitConverter.ToUInt16(buf,8);
                ushort subLen=BitConverter.ToUInt16(buf,10);
                if((subOff&1)!=0||(subLen&1)!=0||subLen==0||16+subOff+subLen>returned)return false;
                string raw=Encoding.Unicode.GetString(buf,16+subOff,subLen);
                if(raw.StartsWith(@"\??\",StringComparison.Ordinal))raw=raw.Substring(4);
                // Reject volume GUID mount points (\??\Volume{...}\) and non-drive targets.
                if(!IsAbsoluteDrivePath(raw))return false;
                targetPath=NormalizePath(raw);
                return true;
            } catch {return false;}
        }

        internal static void DeleteJunction(string junctionPath) {
            junctionPath=NormalizePath(junctionPath);
            if(!TryReadJunctionTarget(junctionPath,out _))throw new IOException("notAJunction");
            string native=NativePath(junctionPath);
            using var handle=NativeCreateFile(native,0x40010000u,0,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero);
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            byte[] header=new byte[8];
            BitConverter.TryWriteBytes(header.AsSpan(0,4),IoReparseTagMountPoint);
            if(!DeviceIoControlBytes(handle,FsctlDeleteReparsePoint,header,8,null,0,out _,IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            int disposition=1;
            if(!SetFileInformationByHandle(handle,4,ref disposition,4))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        internal static bool ParallelStorage(string format,ReadOnlySpan<byte> descriptor) {
            // Fixed header of STORAGE_DEVICE_DESCRIPTOR (ntddstor.h). Only use known
            // direct buses. USB bridges may expose fixed media with no seek penalty.
            if(format!="NTFS"||descriptor.Length<36||BitConverter.ToUInt32(descriptor[4..])<36||descriptor[10]!=0)return false;
            return BitConverter.ToUInt32(descriptor[28..]) is 3 or 10 or 11 or 17; // ATA, SAS, SATA, NVMe
        }

        internal static bool? QueryVolumeSeekPenalty(string path) {
            if(String.IsNullOrWhiteSpace(path))return null;
            try {
                string clean=StripExtendedPrefix(Path.GetFullPath(path));
                if(clean.Length<2 || clean[1]!=':' || !char.IsAsciiLetter(clean[0]))return null;
                var drive=new DriveInfo(clean[..3]);
                if(drive.DriveType!=DriveType.Fixed||drive.DriveFormat!="NTFS")return null;
                string volume=@"\\.\"+char.ToUpperInvariant(clean[0])+":";
                using var handle=NativeCreateFile(volume,0u,7u,IntPtr.Zero,3u,0u,IntPtr.Zero);
                if(handle.IsInvalid)return null;
                var query=new StoragePropertyQuery {PropertyId=7u,QueryType=0u}; // StorageDeviceSeekPenaltyProperty
                if(!DeviceIoControl(handle,0x002D1400u,ref query,(uint)Marshal.SizeOf<StoragePropertyQuery>(),
                    out var desc,(uint)Marshal.SizeOf<DeviceSeekPenaltyDescriptor>(),out uint returned,IntPtr.Zero))
                    return null;
                if(returned<12||desc.Size<12)return null;
                if(desc.IncursSeekPenalty)return true;
                query.PropertyId=0; // StorageDeviceProperty
                var buffer=new byte[1024];
                if(!QueryStorageDevice(handle,0x002D1400u,ref query,(uint)Marshal.SizeOf<StoragePropertyQuery>(),
                    buffer,(uint)buffer.Length,out returned,IntPtr.Zero)||returned>buffer.Length)return null;
                return ParallelStorage(drive.DriveFormat,buffer.AsSpan(0,(int)returned))?false:null;
            } catch {return null;}
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out BasicInformation info,uint size);
        [StructLayout(LayoutKind.Sequential)]
        internal struct BasicInformation {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
            public uint Padding;
        }
        internal static bool TryGetBasicInfo(SafeFileHandle handle,out BasicInformation info) {
            return GetFileInformationByHandleEx(handle,0,out info,(uint)Marshal.SizeOf<BasicInformation>());
        }
        internal static bool TryApplyBasicInfo(SafeFileHandle handle,BasicInformation sourceInfo,bool includeReadOnly) {
            const uint PreservedFileAttributes=0x2023u; // ReadOnly | Hidden | Archive | NotContentIndexed
            uint attrs=sourceInfo.FileAttributes & PreservedFileAttributes;
            if(!includeReadOnly)attrs&=~1u;
            var basic=new BasicInformation {
                CreationTime=sourceInfo.CreationTime,
                LastAccessTime=sourceInfo.LastAccessTime,
                LastWriteTime=sourceInfo.LastWriteTime,
                ChangeTime=0,
                FileAttributes=attrs==0?0x80u:attrs
            };
            int size=Marshal.SizeOf<BasicInformation>();
            IntPtr ptr=Marshal.AllocHGlobal(size);
            try {
                Marshal.StructureToPtr(basic,ptr,false);
                return SetFileInformationByHandle(handle,0,ptr,(uint)size);
            } finally {Marshal.FreeHGlobal(ptr);}
        }
        [StructLayout(LayoutKind.Sequential)]
        struct RenameInformation {
            public uint Flags;
            public IntPtr RootDirectory;
            public uint FileNameLength;
            public char FileName;
        }
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeFileHandle handle,int type,uint information,out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);
        static long Time(System.Runtime.InteropServices.ComTypes.FILETIME value) {
            return ((long)value.dwHighDateTime << 32) | (uint)value.dwLowDateTime;
        }
        static DateTime SafeFileTime(System.Runtime.InteropServices.ComTypes.FILETIME value) {
            long ticks=Time(value);
            return ticks<=0 || ticks>2650467743999999999L ? DateTime.MinValue : DateTime.FromFileTimeUtc(ticks);
        }
        static int DriveOffset(string path) {
            return path.StartsWith(ExtendedPathPrefix,StringComparison.Ordinal)?ExtendedPathPrefix.Length:0;
        }
        internal static bool IsAbsoluteDrivePath(string path) {
            if(String.IsNullOrEmpty(path))return false;
            int offset=DriveOffset(path);
            if(path.Length<offset+3)return false;
            char drive=path[offset];
            char separator=path[offset+2];
            return ((drive>='A' && drive<='Z') || (drive>='a' && drive<='z')) &&
                path[offset+1]==':' && (separator=='\\' || (offset==0 && separator=='/')) &&
                path.IndexOf(':',offset+2)<0;
        }
        internal static DirectoryLease HoldDirectory(string path,bool reportPathErrors=false,bool readSecurity=false,DirectoryLease pinnedParent=null) {
            if(!IsAbsoluteDrivePath(path))
                throw new IOException("Ожидался локальный фиксированный том: "+path);
            string full=NormalizePath(path);
            if(full.Length>DriveOffset(full)+3)full=full.TrimEnd('\\');
            // A scanner keeps the full ancestor chain open without delete sharing.
            if(pinnedParent!=null && (pinnedParent.Last.IsClosed ||
                !String.Equals(Path.GetDirectoryName(full),pinnedParent.PinnedPath,StringComparison.Ordinal)))
                throw new IOException("Invalid pinned parent");
            if(pinnedParent==null && new DriveInfo(full.Substring(DriveOffset(full),3)).DriveType!=DriveType.Fixed)
                throw new IOException("Ожидался локальный фиксированный том: "+path);
            var lease=new DirectoryLease();
            try {
                var parents=new Stack<string>();
                if(pinnedParent!=null)parents.Push(full);
                else for(var folder=new DirectoryInfo(full);folder!=null;folder=folder.Parent)parents.Push(folder.FullName);
                foreach(string parent in parents) {
                    if(parent.EndsWith('.') || parent.EndsWith(' '))throw new IOException("Недопустимый путь: "+parent);
                    var handle=CreateFile(NativePath(parent),0x81u | (readSecurity && String.Equals(parent.TrimEnd('\\'),full.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)?0x20000u:0u),3u,
                        IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero);
                    lease.Add(handle);
                    if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(), "Не открыт каталог: "+parent);
                    FileInfo data;
                    if(!GetFileInformationByHandle(handle,out data))
                        throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан каталог: "+parent);
                    if((data.Attributes&UnsafeDirectoryAttributes)!=0)
                        throw new IOException("Каталог является точкой перенаправления или требует загрузки данных: "+parent);
                    if((data.Attributes&16)==0)
                        throw new IOException("Объект больше не является каталогом: "+parent);
                    if(!SamePath(parent,handle,reportPathErrors))
                        throw new IOException("Фактический путь каталога изменился: "+parent);
                    lease.Written=SafeFileTime(data.Written);if(lease.Count==parents.Count)lease.Id=Identity(handle,data,out lease.Extended);
                }
                lease.PinnedPath=full;
                return lease;
            } catch {lease.Dispose();throw;}
        }
        internal sealed class SettingsMutex : IDisposable {
            readonly Mutex mutex;
            internal static string NameFor(string directory) {
                string key=Path.GetFullPath(StripExtendedPrefix(directory)).TrimEnd('\\').ToUpperInvariant();
                return @"Global\CleanupStudio.Settings."+CurrentUser().Value+"."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            }
            internal SettingsMutex(string directory) {
                mutex=NamedMutex.Create(NameFor(directory));
                try {
                    try {if(!mutex.WaitOne(10000))throw new IOException("Хранилище настроек занято.");}
                    catch(AbandonedMutexException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                } catch {mutex.Dispose();throw;}
            }
            public void Dispose() {try {mutex.ReleaseMutex();}finally {mutex.Dispose();}}
        }
        internal static SettingsMutex LockSettings(string directory) {return new SettingsMutex(directory);}
        static readonly SecurityIdentifier CachedUser=LoadCurrentUser();
        static SecurityIdentifier LoadCurrentUser() {using(var identity=WindowsIdentity.GetCurrent())return identity.User;}
        internal static SecurityIdentifier CurrentUser() {return CachedUser;}
        internal static bool TrustedSid(SecurityIdentifier sid) {
            return sid.Equals(CurrentUser()) || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        }
        internal static void ValidateSettingsAcl(FileSystemSecurity acl) {
            var owner=acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if(owner==null || !TrustedSid(owner))throw new IOException("Недоверенный владелец хранилища настроек.");
            var sd=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
            if((sd.ControlFlags & ControlFlags.DiscretionaryAclPresent)==0 || sd.DiscretionaryAcl==null)
                throw new IOException("ACL хранилища отсутствует (NULL DACL).");
            const FileSystemRights modify=(FileSystemRights)0x50000000 | FileSystemRights.WriteData | FileSystemRights.AppendData |
                FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
                FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                if(rule.AccessControlType==AccessControlType.Allow && (rule.FileSystemRights & modify)!=0 &&
                    !TrustedSid((SecurityIdentifier)rule.IdentityReference))
                    throw new IOException($"ACL хранилища отклонён политикой безопасности. Allow SID={rule.IdentityReference}, " +
                        $"Inherited={rule.IsInherited}, Rights={rule.FileSystemRights}, MaskMatch=0x{(int)(rule.FileSystemRights & modify):X8}.");
            }
        }
        internal static void CreateSettingsDirectory(string directory) {
            var acl=new DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{CurrentUser(),new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
                acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(directory).Create(acl);
        }
        internal static void ValidateSettingsDirectory(string directory) {
            using(var lease=HoldDirectory(directory,readSecurity:true)) {
                IntPtr owner,group,dacl,sacl,descriptor;
                uint error=GetSecurityInfo(lease.Last,1,5,out owner,out group,out dacl,out sacl,out descriptor);
                if(error!=0)throw new Win32Exception((int)error,"Не прочитаны права каталога: "+directory);
                try {
                    if(dacl==IntPtr.Zero)throw new IOException("ACL каталога отсутствует (NULL DACL): "+directory);
                    var bytes=new byte[GetSecurityDescriptorLength(descriptor)];
                    Marshal.Copy(descriptor,bytes,0,bytes.Length);
                    var acl=new DirectorySecurity();
                    acl.SetSecurityDescriptorBinaryForm(bytes);
                    ValidateSettingsAcl(acl);
                } finally {LocalFree(descriptor);}
            }
        }
        internal static void ValidateSettingsFile(VerifiedRead file) {
            ValidateSettingsAcl(file.Stream.GetAccessControl());
        }
        internal static void ValidateSettingsFile(string path) {
            using(var file=OpenRegularRead(path))ValidateSettingsFile(file);
        }
        internal static void PublishSettingsFile(string source,string destination,VerifiedRead existing,bool validateExistingAcl=true) {
            PublishFile(source,destination,existing,validateExistingAcl);
        }
        internal static bool RenameOpenHandle(SafeFileHandle source,string destination,bool replaceIfExists) {
            string name=NativePath(destination);
            byte[] nameBytes=Encoding.Unicode.GetBytes(name);
            int nameOffset=(int)Marshal.OffsetOf<RenameInformation>("FileName");
            int length=nameOffset+nameBytes.Length+2;
            IntPtr buffer=Marshal.AllocHGlobal(length);
            try {
                for(int i=0;i<length;i++)Marshal.WriteByte(buffer,i,0);
                Marshal.WriteInt32(buffer,replaceIfExists?3:2);
                Marshal.WriteInt32(buffer,(int)Marshal.OffsetOf<RenameInformation>("FileNameLength"),nameBytes.Length);
                Marshal.Copy(nameBytes,0,IntPtr.Add(buffer,nameOffset),nameBytes.Length);
                if(SetFileInformationByHandle(source,22,buffer,(uint)length))return true;
                int error=Marshal.GetLastWin32Error();
                if(error==17)return false;
                if(error==87 || error==50) {
                    Marshal.WriteInt32(buffer,replaceIfExists?1:0);
                    if(SetFileInformationByHandle(source,3,buffer,(uint)length))return true;
                    error=Marshal.GetLastWin32Error();
                    if(error==17)return false;
                }
                if(error==80 || error==183)throw new IOException("Файл назначения уже существует: "+destination,new Win32Exception(error));
                throw new Win32Exception(error,"Не перенесён файл: "+destination);
            } finally {Marshal.FreeHGlobal(buffer);}
        }
        internal static void DeleteOpenHandle(SafeFileHandle handle) {
            int disposition=1;
            if(!SetFileInformationByHandle(handle,4,ref disposition,4))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        internal static void ClearReadOnlyOnHandle(SafeFileHandle handle,uint attributes,string path) {
            if((attributes & 1u)==0)return;
            var basic=new BasicInformation{FileAttributes=(attributes & ~1u)==0?0x80u:(attributes & ~1u)};
            int size=Marshal.SizeOf<BasicInformation>();
            IntPtr ptr=Marshal.AllocHGlobal(size);
            try {
                Marshal.StructureToPtr(basic,ptr,false);
                if(!SetFileInformationByHandle(handle,0,ptr,(uint)size))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не снят атрибут только для чтения: "+path);
            } finally {Marshal.FreeHGlobal(ptr);}
        }
        internal static bool PathExists(string path) {
            return GetFileAttributes(NativePath(NormalizePath(path)))!=uint.MaxValue;
        }
        // Recovery must distinguish an absent file from an unreadable one.
        internal static bool ExistsForRecovery(string path) {
            uint attributes=GetFileAttributes(NativePath(NormalizePath(path)));
            if(attributes!=uint.MaxValue)return true;
            int error=Marshal.GetLastWin32Error();
            if(error is 2 or 3)return false;
            throw new Win32Exception(error);
        }
        internal static bool DirectoryExists(string path) {
            uint attr=GetFileAttributes(NativePath(NormalizePath(path)));
            return attr!=uint.MaxValue && (attr & 0x10u)!=0;
        }
        internal static SafeFileHandle CreateExclusiveNewFile(string path) {
            string normalized=NormalizePath(path);
            SafeFileHandle handle=CreateFile(NativePath(normalized),0xC0010080u,0u,IntPtr.Zero,1u,OpenReparsePoint,IntPtr.Zero);
            if(handle.IsInvalid) {
                int error=Marshal.GetLastWin32Error();
                handle.Dispose();
                if(error==80 || error==183)throw new IOException("Файл назначения уже существует: "+normalized,new Win32Exception(error));
                throw new Win32Exception(error,"Не создан файл: "+normalized);
            }
            try {
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан созданный файл: "+normalized);
                if((data.Attributes & 0x441410u)!=0 || data.Links!=1 || !SamePath(normalized,handle,reportPathErrors:true))
                    throw new IOException("Созданный файл перенаправлен или недоступен: "+normalized);
                return handle;
            } catch {
                try {DeleteOpenHandle(handle);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                handle.Dispose();
                throw;
            }
        }
        // Keep the new file exclusively open through publication. Never reopen a temporary
        // path for rename or cleanup, even if a different writer wins the final name.
        internal static void WriteNewExport(string path,string extension,Action<Stream> write) {
            string full=StripExtendedPrefix(NormalizePath(path));
            if(!string.Equals(Path.GetExtension(full),extension,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Invalid output extension.");
            string parent=Path.GetDirectoryName(full);
            using var lease=HoldDirectory(parent,reportPathErrors:true);
            string temp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".tmp");
            using var handle=CreateExclusiveNewFile(temp);
            using var stream=new FileStream(handle,FileAccess.Write,1);
            try {
                write(stream);
                stream.Flush(true);
                RenameOpenFile(handle,full,null);
            } catch {
                try {DeleteOpenHandle(handle);} catch(Win32Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                throw;
            }
        }
        internal static void WriteNewText(string path,string extension,string content) {
            WriteNewExport(path,extension,stream=>{
                using var writer=new StreamWriter(stream,new UTF8Encoding(false),16384,leaveOpen:true);
                writer.Write(content);
            });
        }
        internal static void CreateDirectoryStrict(string path) {
            string normalized=NormalizePath(path);
            if(!CreateDirectory(NativePath(normalized),IntPtr.Zero)) {
                int error=Marshal.GetLastWin32Error();
                if(error==183 || error==80)throw new IOException("Объект по пути назначения уже существует: "+normalized,new Win32Exception(error));
                throw new Win32Exception(error,"Не создан каталог: "+normalized);
            }
        }
        internal sealed class QuarantinableFile : IDisposable {
            readonly DirectoryLease parents;
            internal readonly SafeFileHandle Handle;
            internal readonly ulong Volume;
            internal readonly long Length;
            internal readonly uint Attributes;
            internal readonly string NormalizedPath;
            internal readonly StreamState Streams;
            internal readonly uint Links;
            internal QuarantinableFile(SafeFileHandle handle,DirectoryLease lease,ulong volume,long length,uint attributes,string normalizedPath,StreamState streams=StreamState.DefaultOnly,uint links=1) {
                Handle=handle;parents=lease;Volume=volume;Length=length;Attributes=attributes;NormalizedPath=normalizedPath;Streams=streams;Links=links;
            }
            public void Dispose() {try {Handle.Dispose();}finally{parents.Dispose();}}
        }
        internal static QuarantinableFile OpenForQuarantine(string path,ScanEntry expected,bool allowReadOnly,bool allowHardLinks=false) {
            path=NormalizePath(path);
            var parents=HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true);
            SafeFileHandle handle=null;
            try {
                uint access=0x80010080u | (allowReadOnly?0x100u:0u);
                handle=CreateFile(NativePath(path),access,0u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+path);
                uint mask=allowReadOnly?(UnsafeAttributes & ~1u):UnsafeAttributes;
                if((data.Attributes&mask)!=0)
                    throw new IOException("Файл защищён, является точкой перенаправления или недоступен: "+path);
                // ReadOnly belongs to every alias. Clearing it here would change a sibling file.
                if(data.Links!=1 && (!allowHardLinks || (data.Attributes&1u)!=0))
                    throw new IOException("Файл имеет жёсткие ссылки и не может быть перенесён в корзину приложения: "+path);
                if(!SamePath(path,handle,reportPathErrors:true))
                    throw new IOException("Фактический путь файла изменился: "+path);
                var streams=NamedStreams.Inspect(handle);
                if(!NamedStreams.IsSafe(streams))
                    throw new IOException("unexpectedStreams");
                long length=((long)data.SizeHigh<<32)|data.SizeLow;
                var id=Identity(handle,data,out _);
                if(expected!=null) {
                    if(length!=expected.Length || Time(data.Written)!=expected.Written.ToFileTimeUtc() ||
                        Time(data.Created)!=expected.Created.ToFileTimeUtc() || !expected.HasIdentity || expected.Id!=id)
                        throw new IOException("changedSinceScan");
                }
                return new QuarantinableFile(handle,parents,id.Volume,length,data.Attributes,path,streams,data.Links);
            } catch {if(handle!=null)handle.Dispose();parents.Dispose();throw;}
        }
        // A snapshot link is itself the object being removed. Never follow it,
        // and never fall back to a path-based delete if the entry was replaced.
        internal static ScanEntry InspectSnapshotLink(string path,ScanEntry removeExpected=null){
            path=NormalizePath(path);
            using var parents=HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true);
            uint access=removeExpected==null?0x80u:DeleteAndReadAttributes;
            using var handle=CreateFile(NativePath(path),access,1u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
            if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var data))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if((data.Attributes&UnsafeAttributes)!=0x400u||data.Links!=1||!SamePath(path,handle,true))
                throw new IOException("unsafeSnapshotLink");
            var entry=new ScanEntry{Path=path,Id=Identity(handle,data,out _),HasIdentity=true,
                Written=SafeFileTime(data.Written),Created=SafeFileTime(data.Created)};
            if(removeExpected!=null){
                if(!removeExpected.HasIdentity||removeExpected.Id!=entry.Id||removeExpected.Written!=entry.Written||
                   removeExpected.Created!=entry.Created||!String.Equals(path,removeExpected.Path,StringComparison.Ordinal))
                    throw new IOException("changedSinceScan");
                DeleteOpenHandle(handle);
            }
            return entry;
        }

        internal static void RemoveEmptyDirectorySafe(string path) {
            RemoveEmptyDirectorySafeCore(path,null);
        }
        internal static void RemoveEmptyDirectorySafe(string path,FileKey expected) {
            RemoveEmptyDirectorySafeCore(path,expected);
        }
        static void RemoveEmptyDirectorySafeCore(string path,FileKey? expected) {
            path=NormalizePath(path);
            using(HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true))
            using(var file=CreateFile(NativePath(path),DeleteAndReadAttributes | 0x100u,0,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero)) {
                if(file.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт каталог: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(file,out data))throw new Win32Exception(Marshal.GetLastWin32Error());
                if((data.Attributes & 0x10)==0 || (data.Attributes & UnsafeDirectoryAttributes)!=0 || !SamePath(path,file,reportPathErrors:true))
                    throw new IOException("Каталог изменился или является точкой перенаправления: "+path);
                if(expected.HasValue && expected.Value!=Identity(file,data,out _))
                    throw new IOException("Идентичность каталога изменилась: "+path);
                ClearReadOnlyOnHandle(file,data.Attributes,path);
                DeleteOpenHandle(file);
            }
        }
        internal static void RemoveFileSafe(string path) {
            path=NormalizePath(path);
            using(HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true))
            using(var file=CreateFile(NativePath(path),DeleteAndReadAttributes | 0x100u,0,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if(file.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(file,out data))throw new Win32Exception(Marshal.GetLastWin32Error());
                if((data.Attributes & 0x10)!=0 || (data.Attributes & UnsafeDirectoryAttributes)!=0 || !SamePath(path,file,reportPathErrors:true))
                    throw new IOException("Файл изменился или является точкой перенаправления: "+path);
                ClearReadOnlyOnHandle(file,data.Attributes,path);
                DeleteOpenHandle(file);
            }
        }
        internal static void PublishNew(SafeFileHandle source,string path)=>RenameOpenFile(source,path,null);
        static void RenameOpenFile(SafeFileHandle source,string destination,VerifiedRead existing) {
            string name=NativePath(destination);
            byte[] nameBytes=Encoding.Unicode.GetBytes(name);
            int nameOffset=(int)Marshal.OffsetOf<RenameInformation>("FileName");
            int length=nameOffset+nameBytes.Length+2;
            IntPtr buffer=Marshal.AllocHGlobal(length);
            try {
                for(int i=0;i<length;i++)Marshal.WriteByte(buffer,i,0);
                Marshal.WriteInt32(buffer,existing==null?2:3);
                Marshal.WriteInt32(buffer,(int)Marshal.OffsetOf<RenameInformation>("FileNameLength"),nameBytes.Length);
                Marshal.Copy(nameBytes,0,IntPtr.Add(buffer,nameOffset),nameBytes.Length);
                if(SetFileInformationByHandle(source,22,buffer,(uint)length))return;
                int error=Marshal.GetLastWin32Error();
                if(error==87 || error==50) {
                    if(existing!=null)existing.Dispose();
                    Marshal.WriteInt32(buffer,existing==null?0:1);
                    if(SetFileInformationByHandle(source,3,buffer,(uint)length))return;
                    error=Marshal.GetLastWin32Error();
                }
                if(error==80 || error==183)throw new IOException("Файл назначения уже существует: "+destination,new Win32Exception(error));
                throw new Win32Exception(error,"Не сохранён файл: "+destination);
            } finally {Marshal.FreeHGlobal(buffer);}
        }
        static void PublishFile(string source,string destination,VerifiedRead existing,bool settings) {
            source=NormalizePath(source);
            destination=NormalizePath(destination);
            using(var parents=HoldDirectory(Path.GetDirectoryName(source)))
            using(var targetParents=HoldDirectory(Path.GetDirectoryName(destination)))
            using(var file=CreateFile(NativePath(source),0x00110081,0,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if(file.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+source);
                FileInfo data;
                if(!GetFileInformationByHandle(file,out data))throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+source);
                if((data.Attributes&0x441410)!=0 || data.Links!=1 || !SamePath(source,file))
                    throw new IOException("Файл перенаправлен или недоступен: "+source);
                if(existing!=null) {
                    using(var current=OpenRegularRead(destination,true)) {
                        FileInfo before,now;
                        if(!GetFileInformationByHandle(existing.Stream.SafeFileHandle,out before) ||
                            !GetFileInformationByHandle(current.Stream.SafeFileHandle,out now))
                            throw new Win32Exception(Marshal.GetLastWin32Error(),"Не проверена версия файла: "+destination);
                        if(Identity(existing.Stream.SafeFileHandle,before,out _)!=Identity(current.Stream.SafeFileHandle,now,out _) ||
                            before.SizeHigh!=now.SizeHigh || before.SizeLow!=now.SizeLow || Time(before.Written)!=Time(now.Written))
                            throw new IOException("Файл изменён после проверки: "+destination);
                        if(settings)ValidateSettingsFile(current);
                    }
                }
                RenameOpenFile(file,destination,existing);
            }
        }
        public static bool SafeDirectory(string path) {
            try {using(HoldDirectory(path))return true;}
            catch(ArgumentException) {return false;}
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
            catch(Win32Exception) {return false;}
        }
        static readonly System.Buffers.SearchValues<char> WildcardChars=System.Buffers.SearchValues.Create("*?");
        internal static void ValidateRulePath(string path,bool directory) {
            int wildcard=path.AsSpan().IndexOfAny(WildcardChars);
            string literal=wildcard>=0?path.Substring(0,path.LastIndexOf('\\',wildcard)+1):path;
            string parent=directory || wildcard>=0?literal:Path.GetDirectoryName(literal);
            for(string candidate=parent;!String.IsNullOrEmpty(candidate);candidate=Path.GetDirectoryName(candidate.TrimEnd('\\'))) {
                try {
                    using(HoldDirectory(candidate))break;
                } catch(Win32Exception error) {
                    if(error.NativeErrorCode!=2 && error.NativeErrorCode!=3)throw;
                }
            }
            if(wildcard<0 && !directory) {
                try {
                    if((File.GetAttributes(literal)&(FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x440000))!=0)
                        throw new IOException("Путь исключения перенаправлен: "+literal);
                } catch(FileNotFoundException) {return;}
                catch(DirectoryNotFoundException) {return;}
            }
        }
        internal static bool IsSkipped(Exception error,bool emptyDirectory=false) {
            var native=error as Win32Exception;
            int code=native!=null?native.NativeErrorCode:error is UnauthorizedAccessException?5:
                ((uint)error.HResult>>16)==0x8007?error.HResult&0xffff:0;
            return code==2 || code==3 || code==5 || code==32 || code==(emptyDirectory?145:33);
        }
        internal sealed class VerifiedRead : IDisposable {
            readonly DirectoryLease parents;
            internal readonly FileStream Stream;
            internal VerifiedRead(FileStream stream,DirectoryLease lease) {Stream=stream;parents=lease;}
            public void Dispose() {try {Stream.Dispose();}finally{parents?.Dispose();}}
        }
        internal static bool TryOpenRegularReadHandle(string path,bool allowHardLinks,DirectoryLease pinnedParent,out SafeFileHandle handle,out long length) {
            handle=null;length=0;
            if(!IsAbsoluteDrivePath(path))return false;
            int sep=path.LastIndexOf('\\');
            if(sep<=0||pinnedParent==null||pinnedParent.Last.IsClosed)return false;
            var parentSpan=sep==2?path.AsSpan(0,3):path.AsSpan(0,sep);
            if(!parentSpan.Equals(pinnedParent.PinnedPath.AsSpan(),StringComparison.Ordinal))return false;
            var h=CreateFile(NativePath(path),0x80000080u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
            if(h.IsInvalid){h.Dispose();return false;}
            FileInfo data;
            if(!GetFileInformationByHandle(h,out data)||(data.Attributes&0x441410)!=0||(data.Links!=1&&!allowHardLinks)||!SamePath(path,h)){
                h.Dispose();
                return false;
            }
            handle=h;
            length=((long)data.SizeHigh<<32)|data.SizeLow;
            return true;
        }
        internal static VerifiedRead OpenRegularRead(string path,bool allowReplace=false,bool allowHardLinks=false,bool sequentialScan=false,DirectoryLease pinnedParent=null) {
            if(!IsAbsoluteDrivePath(path))throw new IOException("Ожидался обычный путь к файлу.");
            path=NormalizePath(path);
            string parent=Path.GetDirectoryName(path);
            if(pinnedParent!=null&&(pinnedParent.Last.IsClosed||!String.Equals(parent,pinnedParent.PinnedPath,StringComparison.Ordinal)))
                throw new IOException("Invalid pinned parent");
            var parents=pinnedParent==null?HoldDirectory(parent):null;
            SafeFileHandle handle=null;
            try {
                uint flags=OpenReparsePoint|(sequentialScan?0x08000000u:0u);
                handle=CreateFile(NativePath(path),0x80000080u,allowReplace?5u:1u,
                    IntPtr.Zero,3,flags,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+path);
                if((data.Attributes&0x441410)!=0 || (data.Links!=1 && !allowHardLinks) || !SamePath(path,handle))
                    throw new IOException("Файл перенаправлен или недоступен: "+path);
                return new VerifiedRead(new FileStream(handle,FileAccess.Read,sequentialScan?65536:4096),parents);
            } catch {if(handle!=null)handle.Dispose();parents?.Dispose();throw;}
        }
        internal static void PublishRegularFile(string source,string destination,VerifiedRead existing) {
            PublishFile(source,destination,existing,false);
        }
        // One pinned ancestor chain per sequential scan. Never share leases between scans.
        internal sealed class IdentityReader : IDisposable {
            DirectoryLease directory;
            internal bool TryRead(string path,out FileKey key,out uint links){
                return TryRead(path,out key,out links,out _);
            }
            internal bool TryRead(string path,out FileKey key,out uint links,out long length){
                key=default;links=0;length=0;
                int sep=path==null?-1:path.LastIndexOf('\\');
                if(sep<=0)return false;
                var parentSpan=sep==2?path.AsSpan(0,3):path.AsSpan(0,sep);
                if(directory==null || !parentSpan.Equals(directory.PinnedPath.AsSpan(),StringComparison.Ordinal)){
                    Dispose();
                    string parent=sep==2?path.Substring(0,3):path.Substring(0,sep);
                    try {directory=HoldDirectory(parent);}
                    catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){return false;}
                }
                return TryGetFileIdentity(path,out key,out links,out length,directory);
            }
            internal bool TryReadWithGguf(string path,bool wantGguf,out FileKey key,out uint links,out long length,out GgufInfo gguf){
                key=default;links=0;length=0;gguf=null;
                int sep=path==null?-1:path.LastIndexOf('\\');
                if(sep<=0)return false;
                var parentSpan=sep==2?path.AsSpan(0,3):path.AsSpan(0,sep);
                if(directory==null || !parentSpan.Equals(directory.PinnedPath.AsSpan(),StringComparison.Ordinal)){
                    Dispose();
                    string parent=sep==2?path.Substring(0,3):path.Substring(0,sep);
                    try {directory=HoldDirectory(parent);}
                    catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){return false;}
                }
                if(directory.Last.IsClosed)return false;
                string native=NativePath(path);
                SafeFileHandle handle=wantGguf
                    ?CreateFile(native,0x80000080u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)
                    :null;
                bool canRead=handle!=null&&!handle.IsInvalid;
                if(!canRead){
                    handle?.Dispose();
                    handle=CreateFile(native,0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                }
                using(handle){
                    if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var data))return false;
                    if((data.Attributes&0x441410u)!=0)return false;
                    key=Identity(handle,data,out _);
                    links=data.Links;
                    length=((long)data.SizeHigh<<32)|data.SizeLow;
                    if(canRead&&length>=GgufHeader.HeaderSize&&SamePath(path,handle))
                        gguf=GgufHeader.TryParseHandle(handle,length);
                    return true;
                }
            }
            internal bool TryReadLinkCount(string path,out uint links){
                links=0;
                if(string.IsNullOrWhiteSpace(path))return false;
                string parent=Path.GetDirectoryName(path);
                if(string.IsNullOrEmpty(parent))return false;
                if(directory==null || !String.Equals(directory.PinnedPath,parent,StringComparison.Ordinal)){
                    Dispose();
                    try {directory=HoldDirectory(parent);}
                    catch(Exception e) when(e is IOException or Win32Exception or UnauthorizedAccessException){return false;}
                }
                try {
                    if(directory.Last.IsClosed)return false;
                    using var handle=CreateFile(NativePath(path),0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                    if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var data))return false;
                    if((data.Attributes&0x441410u)!=0)return false;
                    links=data.Links;
                    return true;
                } catch { return false; }
            }
            public void Dispose(){directory?.Dispose();directory=null;}
        }

        internal static bool TryGetFileIdentity(string path,out FileKey key,out uint links,DirectoryLease pinned=null) {
            return TryGetFileIdentity(path,out key,out links,out _,pinned);
        }

        internal static bool TryGetFileIdentity(string path,out FileKey key,out uint links,out long length,DirectoryLease pinned=null) {
            key=default;links=0;length=0;
            if(string.IsNullOrWhiteSpace(path))return false;
            try {
                string parent=Path.GetDirectoryName(path);
                if(string.IsNullOrEmpty(parent))return false;
                using var local=pinned==null?HoldDirectory(parent):null;
                if(pinned!=null&&(pinned.Last.IsClosed||!String.Equals(parent,pinned.PinnedPath,StringComparison.Ordinal)))return false;
                using var handle=CreateFile(NativePath(path),0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                if(handle.IsInvalid)return false;
                if(!GetFileInformationByHandle(handle,out var data))return false;
                if((data.Attributes&0x441410u)!=0)return false; // skip reparse points and directories
                key=Identity(handle,data,out _);links=data.Links;
                length=((long)data.SizeHigh<<32)|data.SizeLow;
                return true;
            } catch { return false; }
        }

        internal static ScanEntry Capture(string path,bool directory=false,bool allowHardLinks=false) {
            if(directory){
                using var folder=HoldDirectory(path,true);
                if(!GetFileInformationByHandle(folder.Last,out var dirData))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return new ScanEntry {Path=path,Directory=true,Links=dirData.Links,Id=Identity(folder.Last,dirData,out _),HasIdentity=true,Length=((long)dirData.SizeHigh<<32)|dirData.SizeLow,
                    Written=DateTime.FromFileTimeUtc(Time(dirData.Written)),Created=DateTime.FromFileTimeUtc(Time(dirData.Created))};
            }
            using var file=OpenRegularRead(path,false,allowHardLinks);
            var handle=file.Stream.SafeFileHandle;
            if(!GetFileInformationByHandle(handle,out var data))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return new ScanEntry {Path=path,Directory=false,Links=data.Links,Id=Identity(handle,data,out _),HasIdentity=true,Length=((long)data.SizeHigh<<32)|data.SizeLow,
                Written=SafeFileTime(data.Written),Created=SafeFileTime(data.Created)};
        }

        internal static VerifiedRead OpenVerifiedRead(ScanEntry entry,bool captureIdentity,bool sequentialScan=false,DirectoryLease pinnedParent=null) {
            var ownedParents=pinnedParent==null?HoldDirectory(Path.GetDirectoryName(entry.Path)):null;
            SafeFileHandle handle=null;
            try {
                if(pinnedParent!=null&&(pinnedParent.Last.IsClosed||!String.Equals(Path.GetDirectoryName(entry.Path),pinnedParent.PinnedPath,StringComparison.Ordinal)))
                    throw new IOException("Invalid pinned parent");
                uint flags=OpenReparsePoint|(sequentialScan?0x08000000u:0u);
                handle=CreateFile(NativePath(entry.Path),0x80000080u,1,IntPtr.Zero,3,flags,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+entry.Path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+entry.Path);
                if((data.Attributes&0x441410)!=0 || !SamePath(entry.Path,handle) ||
                    ((long)data.SizeHigh<<32|data.SizeLow)!=entry.Length ||
                    Time(data.Written)!=entry.Written.ToFileTimeUtc() || Time(data.Created)!=entry.Created.ToFileTimeUtc() ||
                    !MatchesIdentity(entry,handle,data))throw new IOException("Изменился файл: "+entry.Path);
                if(captureIdentity) {
                    entry.Links=data.Links;entry.HasIdentity=true;
                    entry.Streams=NamedStreams.Inspect(handle);
                }
                return new VerifiedRead(new FileStream(handle,FileAccess.Read,65536),ownedParents);
            } catch {if(handle!=null)handle.Dispose();ownedParents?.Dispose();throw;}
        }
        static bool MatchesIdentity(ScanEntry entry,SafeFileHandle handle,FileInfo data) {
            return entry.HasIdentity && entry.Id==Identity(handle,data,out _);
        }
        internal static string NativePath(string path) {return DriveOffset(path)==0?ExtendedPathPrefix+path:path;}
        internal static string StripExtendedPrefix(string path) {return !String.IsNullOrEmpty(path) && DriveOffset(path)>0 && IsAbsoluteDrivePath(path)?path.Substring(ExtendedPathPrefix.Length):path;}
        internal static string NormalizePath(string path) {
            if(!IsAbsoluteDrivePath(path))throw new IOException("Ожидался обычный локальный путь: "+path);
            string plain=StripExtendedPrefix(path);
            foreach(var range in plain.AsSpan(3).SplitAny("\\/")){
                var part=plain.AsSpan(3)[range];
                if(part.IsEmpty)continue;
                int dot=part.IndexOf('.');
                var name=(dot<0?part:part[..dot]).TrimEnd(' ');
                const StringComparison ci=StringComparison.OrdinalIgnoreCase;
                if(part[^1] is '.' or ' ' || name.Equals("CON",ci) || name.Equals("NUL",ci) ||
                   name.Equals("PRN",ci) || name.Equals("AUX",ci) || name.Equals("CONIN$",ci) ||
                   name.Equals("CONOUT$",ci) || (name.Length==4 && "123456789¹²³".Contains(name[3]) &&
                   (name.StartsWith("COM",ci)||name.StartsWith("LPT",ci))))
                    throw new IOException("Недопустимый путь: "+path);
            }
            string full;
            try {full=Path.GetFullPath(plain);}
            catch(ArgumentException error) {throw new Win32Exception(123,error.Message);}
            return DriveOffset(path)>0?ExtendedPathPrefix+full:full;
        }
        public static bool TryRemove(string path,long bytes,DateTime written,DateTime created) {
            return WithHandle(path,bytes,written,created,true);
        }
        public static bool TryRemoveEmptyDirectory(string path,DateTime created) {
            try {return RemoveEmptyDirectory(path,created,null);}
            catch(Win32Exception error) {
                if(IsSkipped(error,emptyDirectory:true))return false;
                throw;
            }
        }
        static bool RemoveEmptyDirectory(string path,DateTime created,ScanEntry expected) {
            path=NormalizePath(path);
            using (HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true))
            using (var file = CreateFile(NativePath(path),DeleteAndReadAttributes,0,IntPtr.Zero,3,OpenReparsePoint | 0x02000000,IntPtr.Zero)) {
                if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                FileInfo data;
                if (!GetFileInformationByHandle(file,out data)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((data.Attributes & 0x10)==0 ||
                    (data.Attributes & (UnsafeAttributes & ~0x10u))!=0 || created.ToFileTimeUtc()!=Time(data.Created) ||
                    !SamePath(path,file,reportPathErrors:true) || (expected!=null && !MatchesIdentity(expected,file,data))) return false;
                int disposition=1;
                if (SetFileInformationByHandle(file,4,ref disposition,4)) return true;
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        internal static bool TryRemoveCleanup(ScanEntry entry) {
            if(entry.Directory)return RemoveEmptyDirectory(entry.Path,entry.Created,entry);
            return WithHandle(entry.Path,entry.Length,entry.Written,entry.Created,true,null,default(CancellationToken),entry);
        }
        internal static bool Verify(string path,long bytes,DateTime written,DateTime created) {
            return WithHandle(path,bytes,written,created,false);
        }
        internal static bool TryRemoveVerifiedDuplicate(ScanEntry entry,string expected,CancellationToken cancel) {
            return WithHandle(entry.Path,entry.Length,entry.Written,entry.Created,true,expected,cancel,entry);
        }
        internal static bool VerifyDuplicate(ScanEntry entry,string expected,CancellationToken cancel) {
            return WithHandle(entry.Path,entry.Length,entry.Written,entry.Created,false,expected,cancel,entry);
        }
        internal static bool TryRecycleDuplicate(ScanEntry entry,string expected,CancellationToken cancel) {
            // Shell resolves the name after our last check. A rename in that gap
            // can move a different file, so a post-transfer check is too late.
            throw new IOException("Перенос дубликатов временно отключён: нельзя гарантировать защиту от подмены файла.");
        }
        static bool WithHandle(string path,long bytes,DateTime written,DateTime created,bool remove,
            string expected=null,CancellationToken cancel=default(CancellationToken),ScanEntry identity=null) {
            path=NormalizePath(path);
            uint access=DeleteAndReadAttributes|(expected==null?0u:0x80000000u);
            uint openFlags=OpenReparsePoint|(expected!=null?0x08000000u:0u);
            using (HoldDirectory(Path.GetDirectoryName(path)))
            using (var file = CreateFile(NativePath(path),access,0u,IntPtr.Zero,3,openFlags,IntPtr.Zero)) {
                if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                FileInfo data;
                if (!GetFileInformationByHandle(file,out data)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((data.Attributes & UnsafeAttributes) != 0 || data.Links != 1 ||
                    ((long)data.SizeHigh << 32 | data.SizeLow) != bytes ||
                    written.ToFileTimeUtc() != Time(data.Written) || created.ToFileTimeUtc() != Time(data.Created)) return false;
                if (!SamePath(path,file)) return false;
                if(identity!=null && !MatchesIdentity(identity,file,data))return false;
                if (expected!=null) {
                    if(!NamedStreams.IsSafe(NamedStreams.Inspect(file)))return false;
                    using(var stream=new FileStream(file,FileAccess.Read,65536))
                    using(var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
                        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(262144);
                        try {
                            int count;
                            while((count=stream.Read(buffer,0,262144))>0) {
                                cancel.ThrowIfCancellationRequested();
                                sha.AppendData(buffer,0,count);
                            }
                            cancel.ThrowIfCancellationRequested();
                            if(Convert.ToBase64String(sha.GetHashAndReset())!=expected || !NamedStreams.IsSafe(NamedStreams.Inspect(file)))return false;
                        } finally {System.Buffers.ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
                        if(!remove)return true;
                        int flag=1;
                        if(!SetFileInformationByHandle(file,4,ref flag,4))throw new Win32Exception(Marshal.GetLastWin32Error());
                        return true;
                    }
                }
                if (remove) {
                    int disposition = 1;
                    if (!SetFileInformationByHandle(file,4,ref disposition,4)) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                return true;
            }
        }
        internal static bool SamePath(string path,SafeFileHandle file,bool reportPathErrors=false) {
            char[] buf=ArrayPool<char>.Shared.Rent(512);
            try {
                uint length=GetFinalPathNameByHandle(file,buf,(uint)buf.Length,0);
                if (length>=buf.Length && length<32768) {
                    ArrayPool<char>.Shared.Return(buf);
                    buf=ArrayPool<char>.Shared.Rent((int)length+1);
                    length=GetFinalPathNameByHandle(file,buf,(uint)buf.Length,0);
                }
                if (length==0 && reportPathErrors) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (length==0 || length>=buf.Length) return false;
                var resolved=buf.AsSpan(0,(int)length).TrimEnd('\\');
                var expected=path.AsSpan().TrimEnd('\\');
                if (DriveOffset(path)==0) {
                    return resolved.StartsWith(ExtendedPathPrefix.AsSpan(),StringComparison.Ordinal) &&
                        resolved.Slice(ExtendedPathPrefix.Length).Equals(expected,StringComparison.OrdinalIgnoreCase);
                }
                return resolved.Equals(expected,StringComparison.OrdinalIgnoreCase);
            } finally { ArrayPool<char>.Shared.Return(buf); }
        }
    }
    internal static class NamedMutex {
        internal static Mutex Create(string name) {
            var security=new MutexSecurity();
            foreach(var sid in new[]{FileGuard.CurrentUser(),new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
                security.AddAccessRule(new MutexAccessRule(sid,MutexRights.FullControl,AccessControlType.Allow));
            bool created;
            var mutex=MutexAcl.Create(false,name,out created,security);
            if(!created) {
                try { ValidateAccessControl(mutex.GetAccessControl()); }
                catch { mutex.Dispose(); throw; }
            }
            return mutex;
        }
        internal static void ValidateAccessControl(MutexSecurity acl) {
            if(acl==null)throw new IOException("Не удалось проверить права доступа к мьютексу.");
            var owner=acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if(owner==null || !FileGuard.TrustedSid(owner))throw new IOException("Недоверенный владелец мьютекса.");
            var sd=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
            if((sd.ControlFlags & ControlFlags.DiscretionaryAclPresent)==0 || sd.DiscretionaryAcl==null)
                throw new IOException("ACL мьютекса отсутствует (NULL DACL).");
            foreach(MutexAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                var sid=rule.IdentityReference as SecurityIdentifier;
                if(rule.AccessControlType==AccessControlType.Allow && (sid==null || !FileGuard.TrustedSid(sid)))
                    throw new IOException("Недоверенные права доступа к мьютексу.");
            }
        }
        internal static Mutex Cleanup() {return Create(@"Global\CleanupStudio."+FileGuard.CurrentUser().Value+".cleanup");}
    }
}
