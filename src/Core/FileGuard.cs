using System;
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
        internal sealed class DirectoryLease : IDisposable {
            readonly List<SafeFileHandle> handles=new List<SafeFileHandle>();
            internal string PinnedPath;
            internal uint Volume, High, Low;
            internal DateTime Written;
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
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint size,uint flags);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref int info,uint size);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr info,uint size);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern uint GetFileAttributes(string path);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool CreateDirectory(string path,IntPtr security);
        [StructLayout(LayoutKind.Sequential)]
        struct BasicInformation {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint FileAttributes;
            public uint Padding;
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
                    if(parent.EndsWith(".") || parent.EndsWith(" "))throw new IOException("Недопустимый путь: "+parent);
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
                    lease.Written=DateTime.FromFileTimeUtc(Time(data.Written));lease.Volume=data.Volume;lease.High=data.IndexHigh;lease.Low=data.IndexLow;
                }
                lease.PinnedPath=full;
                return lease;
            } catch {lease.Dispose();throw;}
        }
        internal sealed class SettingsMutex : IDisposable {
            readonly Mutex mutex;
            internal static string NameFor(string directory) {
                string key=Path.GetFullPath(directory).TrimEnd('\\').ToUpperInvariant();
                byte[] digest;
                using(var hash=SHA256.Create())digest=hash.ComputeHash(Encoding.UTF8.GetBytes(key));
                return @"Global\CleanupStudio.Settings."+CurrentUser().Value+"."+BitConverter.ToString(digest).Replace("-","");
            }
            internal SettingsMutex(string directory) {
                mutex=NamedMutex.Create(NameFor(directory));
                try {
                    try {if(!mutex.WaitOne(10000))throw new IOException("Хранилище настроек занято.");}
                    catch(AbandonedMutexException) {}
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
            int nameOffset=(int)Marshal.OffsetOf(typeof(RenameInformation),"FileName");
            int length=nameOffset+nameBytes.Length+2;
            IntPtr buffer=Marshal.AllocHGlobal(length);
            try {
                for(int i=0;i<length;i++)Marshal.WriteByte(buffer,i,0);
                Marshal.WriteInt32(buffer,replaceIfExists?3:2);
                Marshal.WriteInt32(buffer,(int)Marshal.OffsetOf(typeof(RenameInformation),"FileNameLength"),nameBytes.Length);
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
            int size=Marshal.SizeOf(typeof(BasicInformation));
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
                try {DeleteOpenHandle(handle);} catch {}
                handle.Dispose();
                throw;
            }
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
            internal readonly uint Volume;
            internal readonly long Length;
            internal readonly uint Attributes;
            internal readonly string NormalizedPath;
            internal QuarantinableFile(SafeFileHandle handle,DirectoryLease lease,uint volume,long length,uint attributes,string normalizedPath) {
                Handle=handle;parents=lease;Volume=volume;Length=length;Attributes=attributes;NormalizedPath=normalizedPath;
            }
            public void Dispose() {try {Handle.Dispose();}finally{parents.Dispose();}}
        }
        internal static QuarantinableFile OpenForQuarantine(string path,ScanEntry expected,bool allowReadOnly) {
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
                if(data.Links!=1)
                    throw new IOException("Файл имеет жёсткие ссылки и не может быть перенесён в карантин: "+path);
                if(!SamePath(path,handle,reportPathErrors:true))
                    throw new IOException("Фактический путь файла изменился: "+path);
                long length=((long)data.SizeHigh<<32)|data.SizeLow;
                if(expected!=null) {
                    if(length!=expected.Length || Time(data.Written)!=expected.Written.ToFileTimeUtc() ||
                        Time(data.Created)!=expected.Created.ToFileTimeUtc() || !MatchesIdentity(expected,data) ||
                        NamedStreams.Inspect(handle)!=StreamState.DefaultOnly)
                        throw new IOException("changedSinceScan");
                }
                return new QuarantinableFile(handle,parents,data.Volume,length,data.Attributes,path);
            } catch {if(handle!=null)handle.Dispose();parents.Dispose();throw;}
        }
        internal static void RemoveEmptyDirectorySafe(string path) {
            RemoveEmptyDirectorySafeCore(path,false,0,0,0);
        }
        internal static void RemoveEmptyDirectorySafe(string path,uint expectedVolume,uint expectedHigh,uint expectedLow) {
            RemoveEmptyDirectorySafeCore(path,true,expectedVolume,expectedHigh,expectedLow);
        }
        static void RemoveEmptyDirectorySafeCore(string path,bool checkIdentity,uint expectedVolume,uint expectedHigh,uint expectedLow) {
            path=NormalizePath(path);
            using(HoldDirectory(Path.GetDirectoryName(path),reportPathErrors:true))
            using(var file=CreateFile(NativePath(path),DeleteAndReadAttributes,0,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero)) {
                if(file.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт каталог: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(file,out data))throw new Win32Exception(Marshal.GetLastWin32Error());
                if((data.Attributes & 0x10)==0 || (data.Attributes & UnsafeDirectoryAttributes)!=0 || !SamePath(path,file,reportPathErrors:true))
                    throw new IOException("Каталог изменился или является точкой перенаправления: "+path);
                if(checkIdentity && (data.Volume!=expectedVolume || data.IndexHigh!=expectedHigh || data.IndexLow!=expectedLow))
                    throw new IOException("Идентичность каталога изменилась: "+path);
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
        static void RenameOpenFile(SafeFileHandle source,string destination,VerifiedRead existing) {
            string name=NativePath(destination);
            byte[] nameBytes=Encoding.Unicode.GetBytes(name);
            int nameOffset=(int)Marshal.OffsetOf(typeof(RenameInformation),"FileName");
            int length=nameOffset+nameBytes.Length+2;
            IntPtr buffer=Marshal.AllocHGlobal(length);
            try {
                for(int i=0;i<length;i++)Marshal.WriteByte(buffer,i,0);
                Marshal.WriteInt32(buffer,existing==null?2:3);
                Marshal.WriteInt32(buffer,(int)Marshal.OffsetOf(typeof(RenameInformation),"FileNameLength"),nameBytes.Length);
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
                        if(before.Volume!=now.Volume || before.IndexHigh!=now.IndexHigh || before.IndexLow!=now.IndexLow ||
                            before.SizeHigh!=now.SizeHigh || before.SizeLow!=now.SizeLow || Time(before.Written)!=Time(now.Written))
                            throw new IOException("Файл изменён после проверки: "+destination);
                        if(settings)ValidateSettingsFile(current);
                    }
                }
                RenameOpenFile(file,destination,existing);
            }
        }
        sealed class TreeItem {
            internal bool Directory,HasIdentity;
            internal uint Volume,IndexHigh,IndexLow;
            internal long Length,Written,Created;
            internal string Hash; // SHA-256 (Base64) of regular-file content; null for directories.
        }
        static void RootTimes(string root,out long written,out long created) {
            using(var current=CreateFile(NativePath(root),0x81,7,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero)) {
                FileInfo data;
                if(current.IsInvalid || !GetFileInformationByHandle(current,out data))
                    throw new IOException("Не удалось проверить время корневого каталога: "+root);
                written=Time(data.Written);created=Time(data.Created);
            }
        }
        static Dictionary<string,TreeItem> CaptureTree(string root,ScanEntry rootEntry,CancellationToken cancel) {
            var stats=new ScanTotals();
            var map=new Dictionary<string,TreeItem>(StringComparer.OrdinalIgnoreCase);
            // Root times come from the live directory handle, not from the
            // scan-time entry, so snapshot comparison can actually detect
            // root metadata changes (including in the recycled $R tree).
            long rootWritten,rootCreated;
            RootTimes(root,out rootWritten,out rootCreated);
            map[""]=new TreeItem{Directory=true,HasIdentity=rootEntry.HasIdentity,
                Volume=rootEntry.Volume,IndexHigh=rootEntry.IndexHigh,IndexLow=rootEntry.IndexLow,
                Length=0,Written=rootWritten,Created=rootCreated};
            foreach(var item in FastScanner.Walk(root,stats,cancel,false,false,DateTime.MinValue,true)) {
                string relative=item.Path.Length>root.Length?item.Path.Substring(root.Length).TrimStart('\\'):item.Path;
                var treeItem=new TreeItem{Directory=item.Directory,HasIdentity=item.HasIdentity,
                    Volume=item.Volume,IndexHigh=item.IndexHigh,IndexLow=item.IndexLow,
                    Length=item.Length,Written=item.Written.ToFileTimeUtc(),Created=item.Created.ToFileTimeUtc()};
                // Content hash per regular file: the same-size/same-times edit
                // that structural fields cannot see must be caught by the
                // callback compare (pre-transfer refusal) and by the $R
                // compare (post-transfer detection). Any failure here throws:
                // an unverifiable file makes the whole tree unverifiable.
                // Limit check BEFORE hashing this item: Visited was already
                // incremented by the walker when the item was yielded, so a
                // tree over the limit is refused without spending time
                // hashing the crossing file (which may be huge).
                if(stats.Visited>50000)
                    throw new IOException("Состав каталога не может быть полностью проверен.");
                if(!item.Directory)treeItem.Hash=HashTreeFile(item,cancel);
                map[relative]=treeItem;
            }
            if(stats.Skipped!=0 || stats.Errors!=0 || stats.RootUnavailable || stats.Visited>50000)
                throw new IOException("Состав каталога не может быть полностью проверен.");
            return map;
        }
        // Hashes one regular file through a verified handle: identity, size,
        // times and single-link state must match the walk entry, and the file
        // must have no alternate data streams (their content would not be
        // covered by the default-stream hash). Opened with share=READ only,
        // so writers are blocked during the read and a pre-opened writer
        // makes the open fail — both are safe refusals via the thrown error.
        static string HashTreeFile(ScanEntry item,CancellationToken cancel) {
            if(!item.HasIdentity)
                throw new IOException("Не удалось подтвердить идентичность файла: "+item.Path);
            using(HoldDirectory(Path.GetDirectoryName(item.Path)))
            using(var handle=CreateFile(NativePath(item.Path),0x80000080u,1,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+item.Path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+item.Path);
                if((data.Attributes&0x441410)!=0 || data.Links!=1 ||
                    ((long)data.SizeHigh<<32|data.SizeLow)!=item.Length ||
                    Time(data.Written)!=item.Written.ToFileTimeUtc() ||
                    Time(data.Created)!=item.Created.ToFileTimeUtc() ||
                    !MatchesIdentity(item,data) || !SamePath(item.Path,handle))
                    throw new IOException("Файл изменился после сканирования: "+item.Path);
                if(NamedStreams.Inspect(handle)!=StreamState.DefaultOnly)
                    throw new IOException("Файл содержит альтернативные потоки данных, поэтому его содержимое нельзя полностью проверить: "+item.Path);
                using(var stream=new FileStream(handle,FileAccess.Read,65536,false))
                using(var sha=SHA256.Create()) {
                    var buffer=new byte[65536];
                    int count;
                    while((count=stream.Read(buffer,0,buffer.Length))>0) {
                        cancel.ThrowIfCancellationRequested();
                        sha.TransformBlock(buffer,0,count,buffer,0);
                    }
                    sha.TransformFinalBlock(buffer,0,0);
                    cancel.ThrowIfCancellationRequested();
                    return Convert.ToBase64String(sha.Hash);
                }
            }
        }
        static bool TreesEqual(Dictionary<string,TreeItem> expected,Dictionary<string,TreeItem> actual) {
            if(expected.Count!=actual.Count)return false;
            foreach(var pair in expected) {
                TreeItem item;
                if(!actual.TryGetValue(pair.Key,out item))return false;
                var want=pair.Value;
                if(want.Directory!=item.Directory || want.HasIdentity!=item.HasIdentity ||
                    want.Volume!=item.Volume || want.IndexHigh!=item.IndexHigh || want.IndexLow!=item.IndexLow ||
                    want.Length!=item.Length || want.Written!=item.Written || want.Created!=item.Created ||
                    want.Hash!=item.Hash)return false;
            }
            return true;
        }
        static bool RecycledTreeMatches(string recycled,Dictionary<string,TreeItem> snapshot,CancellationToken cancel) {
            if(String.IsNullOrEmpty(recycled))return false;
            try {
                string root=NormalizePath(recycled);
                TreeItem want;
                if(!snapshot.TryGetValue("",out want))return false;
                using(var current=CreateFile(NativePath(root),0x81,7,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero)) {
                    FileInfo data;
                    if(current.IsInvalid || !GetFileInformationByHandle(current,out data) ||
                        (data.Attributes&16)==0 || (data.Attributes&UnsafeDirectoryAttributes)!=0) return false;
                    if(want.HasIdentity && (want.Volume!=data.Volume || want.IndexHigh!=data.IndexHigh ||
                        want.IndexLow!=data.IndexLow))return false;
                }
                var actual=CaptureTree(root,new ScanEntry{Directory=true,HasIdentity=want.HasIdentity,
                    Volume=want.Volume,IndexHigh=want.IndexHigh,IndexLow=want.IndexLow,
                    Written=DateTime.FromFileTimeUtc(want.Written),Created=DateTime.FromFileTimeUtc(want.Created)},cancel);
                return TreesEqual(snapshot,actual);
            } catch(Exception) {
                // Deliberately catch-all, including OperationCanceledException:
                // this check runs AFTER the object was actually transferred,
                // so ANY failure here must surface as a failed post-transfer
                // check (the caller reports "already in the Recycle Bin"),
                // never as a bare cancellation or unexpected exception
                // implying the source tree stayed in place. Same contract as
                // RecycledFileMatches. A false result still throws the
                // explicit already-transferred IOException in RecycleBin.TryMove.
                return false;
            }
        }
        internal static bool TryRecycleDirectory(ScanEntry entry,Func<bool> verify,CancellationToken cancel) {
            string path=NormalizePath(entry.Path);
            uint volume,high,low;
            Dictionary<string,TreeItem> snapshot;
            using(var lease=HoldDirectory(path,reportPathErrors:true)) {
                if(!entry.Directory || !entry.HasIdentity || entry.Volume!=lease.Volume ||
                    entry.IndexHigh!=lease.High || entry.IndexLow!=lease.Low)
                    throw new IOException("Каталог был заменён после сканирования");
                volume=lease.Volume;high=lease.High;low=lease.Low;
                // Snapshot BEFORE the first policy verification: otherwise an
                // object added between verify() and CaptureTree would be
                // present in both snapshots and pass policy re-checks though
                // it was never part of the scanned tree.
                snapshot=CaptureTree(path,entry,cancel);
                cancel.ThrowIfCancellationRequested();
                if(!verify())return false;
            }
            // Directory handles cannot freeze a tree: holding them makes the
            // Shell move fail with 0x80270021 and still allows creating files
            // inside. Protection is therefore: a snapshot of every descendant
            // (identity/size/times plus SHA-256 of regular-file contents)
            // taken before policy verification, a full re-verification
            // (policy + root identity + snapshot re-capture compare) inside
            // the Shell callback immediately before PerformOperations, and a
            // post-move re-capture compare of the $R object (hashes included).
            // Residual risks, honestly: hashing does not make check and move
            // atomic. A content change after the callback but before the
            // move completes is only DETECTED afterwards by the $R hash
            // compare — the object is then already in the Recycle Bin and
            // the caller gets an explicit error, not a silent success. A
            // change after the post-move compare cannot be seen, but by then
            // the transfer itself was verified. Any step that cannot be
            // confirmed (unreadable file, ADS, hard links, identity or hash
            // mismatch, cancellation) is a safe refusal.
            cancel.ThrowIfCancellationRequested();
            if(!DirectoryIdentityMatches(path,volume,high,low))
                throw new IOException("Каталог был заменён после сканирования");
            bool changed=false;
            bool moved=RecycleBin.TryMoveDirectory(path,()=>{
                try {
                    cancel.ThrowIfCancellationRequested();
                    if(!verify()){changed=true;return false;}
                    if(!DirectoryIdentityMatches(path,volume,high,low)){changed=true;return false;}
                    if(!TreesEqual(snapshot,CaptureTree(path,entry,cancel))){changed=true;return false;}
                    return true;
                } catch(OperationCanceledException) {throw;}
                catch(Exception error) {
                    if(error is IOException || error is UnauthorizedAccessException || error is Win32Exception)
                        {changed=true;return false;}
                    throw;
                }
            },recycled=>RecycledTreeMatches(recycled,snapshot,cancel));
            if(!moved && changed)
                throw new IOException("Каталог не прошёл повторную проверку перед переносом в Корзину — перенос отменён. Проверьте каталог и повторите.");
            return moved;
        }
        static bool DirectoryIdentityMatches(string path,uint volume,uint high,uint low) {
            using(var current=CreateFile(NativePath(path),0x81,7,IntPtr.Zero,3,DirectoryOpenFlags,IntPtr.Zero)) {
                FileInfo data;
                return !current.IsInvalid && GetFileInformationByHandle(current,out data) &&
                    data.Volume==volume && data.IndexHigh==high && data.IndexLow==low &&
                    (data.Attributes&16)!=0 && (data.Attributes&UnsafeDirectoryAttributes)==0 &&
                    SamePath(path,current);
            }
        }
        public static bool SafeDirectory(string path) {
            try {using(HoldDirectory(path))return true;}
            catch(ArgumentException) {return false;}
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
            catch(Win32Exception) {return false;}
        }
        internal static void ValidateRulePath(string path,bool directory) {
            int wildcard=path.IndexOfAny(new[]{'*','?'});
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
            public void Dispose() {try {Stream.Dispose();}finally{parents.Dispose();}}
        }
        internal static VerifiedRead OpenRegularRead(string path,bool allowReplace=false,bool allowHardLinks=false) {
            if(!IsAbsoluteDrivePath(path))throw new IOException("Ожидался обычный путь к файлу.");
            path=NormalizePath(path);
            var parents=HoldDirectory(Path.GetDirectoryName(path));
            SafeFileHandle handle=null;
            try {
                handle=CreateFile(NativePath(path),0x80000080u,allowReplace?5u:1u,
                    IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+path);
                if((data.Attributes&0x441410)!=0 || (data.Links!=1 && !allowHardLinks) || !SamePath(path,handle))
                    throw new IOException("Файл перенаправлен или недоступен: "+path);
                return new VerifiedRead(new FileStream(handle,FileAccess.Read,4096),parents);
            } catch {if(handle!=null)handle.Dispose();parents.Dispose();throw;}
        }
        internal static void PublishRegularFile(string source,string destination,VerifiedRead existing) {
            PublishFile(source,destination,existing,false);
        }
        internal static bool TryGetFileIdentity(string path,out uint volume,out uint indexHigh,out uint indexLow,out uint links) {
            volume=indexHigh=indexLow=links=0;
            if(string.IsNullOrWhiteSpace(path))return false;
            try {
                string parent=Path.GetDirectoryName(path);
                if(string.IsNullOrEmpty(parent)||!SafeDirectory(parent))return false;
                using var handle=CreateFile(NativePath(path),0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                if(handle.IsInvalid)return false;
                if(!GetFileInformationByHandle(handle,out var data))return false;
                if((data.Attributes&0x441410u)!=0)return false; // skip reparse points and directories
                volume=data.Volume;indexHigh=data.IndexHigh;indexLow=data.IndexLow;links=data.Links;
                return true;
            } catch { return false; }
        }

        internal static ScanEntry Capture(string path,bool directory=false,bool allowHardLinks=false) {
            using var folder=directory?HoldDirectory(path,true):null;
            using var file=directory?null:OpenRegularRead(path,false,allowHardLinks);
            if(!GetFileInformationByHandle(directory?folder.Last:file.Stream.SafeFileHandle,out var data))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return new ScanEntry {Path=path,Directory=directory,Links=data.Links,Volume=data.Volume,IndexHigh=data.IndexHigh,
                IndexLow=data.IndexLow,HasIdentity=true,Length=((long)data.SizeHigh<<32)|data.SizeLow,
                Written=DateTime.FromFileTimeUtc(Time(data.Written)),Created=DateTime.FromFileTimeUtc(Time(data.Created))};
        }

        internal static VerifiedRead OpenVerifiedRead(ScanEntry entry,bool captureIdentity) {
            var parents=HoldDirectory(Path.GetDirectoryName(entry.Path));
            SafeFileHandle handle=null;
            try {
                handle=CreateFile(NativePath(entry.Path),0x80000080u,1,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero);
                if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),"Не открыт файл: "+entry.Path);
                FileInfo data;
                if(!GetFileInformationByHandle(handle,out data))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Не прочитан файл: "+entry.Path);
                if((data.Attributes&0x441410)!=0 || !SamePath(entry.Path,handle) ||
                    ((long)data.SizeHigh<<32|data.SizeLow)!=entry.Length ||
                    Time(data.Written)!=entry.Written.ToFileTimeUtc() || Time(data.Created)!=entry.Created.ToFileTimeUtc() ||
                    !MatchesIdentity(entry,data))throw new IOException("Изменился файл: "+entry.Path);
                if(captureIdentity) {
                    entry.Volume=data.Volume;entry.IndexHigh=data.IndexHigh;entry.IndexLow=data.IndexLow;entry.Links=data.Links;entry.HasIdentity=true;
                    entry.Streams=NamedStreams.Inspect(handle);
                }
                return new VerifiedRead(new FileStream(handle,FileAccess.Read,65536),parents);
            } catch {if(handle!=null)handle.Dispose();parents.Dispose();throw;}
        }
        static bool MatchesIdentity(ScanEntry entry,FileInfo data) {
            return entry.HasIdentity && entry.Volume==data.Volume && entry.IndexHigh==data.IndexHigh && entry.IndexLow==data.IndexLow;
        }
        internal static string NativePath(string path) {return DriveOffset(path)==0?ExtendedPathPrefix+path:path;}
        internal static string StripExtendedPrefix(string path) {return !String.IsNullOrEmpty(path) && DriveOffset(path)>0 && IsAbsoluteDrivePath(path)?path.Substring(ExtendedPathPrefix.Length):path;}
        internal static string NormalizePath(string path) {
            if(!IsAbsoluteDrivePath(path))throw new IOException("Ожидался обычный локальный путь: "+path);
            string plain=StripExtendedPrefix(path);
            foreach(string part in plain.Substring(3).Split('\\','/'))
                if(part.Length>0 && (part.EndsWith(".",StringComparison.Ordinal) || part.EndsWith(" ",StringComparison.Ordinal)))
                    throw new IOException("Недопустимый путь: "+path);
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
                    !SamePath(path,file,reportPathErrors:true) || (expected!=null && !MatchesIdentity(expected,data))) return false;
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
        static bool RecycledFileMatches(string recycled,ScanEntry entry,string expectedHash,CancellationToken cancel) {
            if(String.IsNullOrEmpty(recycled))return false;
            try {
                using(var current=CreateFile(NativePath(recycled),0x81,7,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                    FileInfo data;
                    if(current.IsInvalid || !GetFileInformationByHandle(current,out data))return false;
                    if((data.Attributes&UnsafeAttributes)!=0 || data.Links!=1 ||
                        ((long)data.SizeHigh<<32|data.SizeLow)!=entry.Length ||
                        Time(data.Written)!=entry.Written.ToFileTimeUtc() ||
                        Time(data.Created)!=entry.Created.ToFileTimeUtc() ||
                        !SamePath(recycled,current))return false;
                    if(entry.HasIdentity &&
                        (entry.Volume!=data.Volume || entry.IndexHigh!=data.IndexHigh || entry.IndexLow!=data.IndexLow))return false;
                    // Post-transfer detection only: the object is already in
                    // the bin at this point. Content is re-hashed so a change
                    // in the callback-to-Perform window (same size, restored
                    // times) is at least detected and reported.
                    if(NamedStreams.Inspect(current)!=StreamState.DefaultOnly)return false;
                    using(var stream=new FileStream(current,FileAccess.Read,65536,false))
                    using(var sha=SHA256.Create()) {
                        var buffer=new byte[65536];
                        int count;
                        while((count=stream.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer,0,count,buffer,0);
                        }
                        sha.TransformFinalBlock(buffer,0,0);
                        cancel.ThrowIfCancellationRequested();
                        if(Convert.ToBase64String(sha.Hash)!=expectedHash)return false;
                    }
                    return true;
                }
            } catch(Exception) {
                // Even cancellation during the $R hash is reported as a failed
                // post-transfer check (return false): the object is already in
                // the bin, so callers must see the explicit "already recycled"
                // message instead of a bare cancellation. The caller's loop
                // still observes the token and stops after this copy.
                return false;
            }
        }
        internal static bool TryRecycleDuplicate(ScanEntry entry,string expected,CancellationToken cancel,
            Func<string,Func<bool>,bool> recycleFile) {
            if(DuplicateFinder.Hash(entry,false,cancel)!=expected)return false;
            return WithHandle(entry.Path,entry.Length,entry.Written,entry.Created,true,expected,cancel,entry,recycleFile);
        }
        static bool WithHandle(string path,long bytes,DateTime written,DateTime created,bool remove,
            string expected=null,CancellationToken cancel=default(CancellationToken),ScanEntry identity=null,
            Func<string,Func<bool>,bool> recycleFile=null) {
            path=NormalizePath(path);
            uint access=recycleFile!=null?0x80000080u:DeleteAndReadAttributes|(expected==null?0u:0x80000000u);
            using (HoldDirectory(Path.GetDirectoryName(path)))
            // Recycle via Shell needs FILE_SHARE_DELETE on the held handle,
            // otherwise IFileOperation fails with 0x80270027. Share READ|DELETE
            // (no WRITE) blocks new writers after validation; a writer that
            // already holds the file open makes this open fail with a sharing
            // violation, which is a safe refusal. ConfirmRecycleTarget detects
            // earlier substitutions, but cannot close the subsequent Shell gap.
            using (var file = CreateFile(NativePath(path),access,recycleFile==null?0u:5u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                FileInfo data;
                if (!GetFileInformationByHandle(file,out data)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if ((data.Attributes & UnsafeAttributes) != 0 || data.Links != 1 ||
                    ((long)data.SizeHigh << 32 | data.SizeLow) != bytes ||
                    written.ToFileTimeUtc() != Time(data.Written) || created.ToFileTimeUtc() != Time(data.Created)) return false;
                if (!SamePath(path,file)) return false;
                if(identity!=null && !MatchesIdentity(identity,data))return false;
                if (expected!=null) {
                    if(NamedStreams.Inspect(file)!=StreamState.DefaultOnly)return false;
                    using(var stream=new FileStream(file,FileAccess.Read,65536))
                    using(var sha=SHA256.Create()) {
                        var buffer=new byte[65536];
                        int count;
                        while((count=stream.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer,0,count,buffer,0);
                        }
                        sha.TransformFinalBlock(buffer,0,0);
                        cancel.ThrowIfCancellationRequested();
                        if(Convert.ToBase64String(sha.Hash)!=expected || NamedStreams.Inspect(file)!=StreamState.DefaultOnly)return false;
                        if(recycleFile!=null)return recycleFile(path,()=>ConfirmRecycleTarget(path,file,false,
                            data.Volume,data.IndexHigh,data.IndexLow,cancel,bytes,written.ToFileTimeUtc(),created.ToFileTimeUtc(),expected,stream));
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
        static bool ConfirmRecycleTarget(string path,SafeFileHandle held,bool directory,
            uint volume,uint indexHigh,uint indexLow,CancellationToken cancel,
            long expectedSize=-1,long expectedWritten=-1,long expectedCreated=-1,string expectedHash=null,FileStream stream=null) {
            cancel.ThrowIfCancellationRequested();
            if(held.IsClosed)return false;
            // Reopen the name while the validated object and its ancestors are still held.
            // Identity alone is not enough for files: a pre-opened writer sharing
            // DELETE can rewrite content in place, so size/times/streams and the
            // full hash are re-checked through the held handle before release.
            using(var current=CreateFile(NativePath(path),0x81,directory?3u:1u,
                IntPtr.Zero,3,directory?DirectoryOpenFlags:OpenReparsePoint,IntPtr.Zero)) {
                FileInfo data;
                uint unsafeAttributes=directory?UnsafeDirectoryAttributes:UnsafeAttributes;
                if(current.IsInvalid || !GetFileInformationByHandle(current,out data) ||
                    data.Volume!=volume || data.IndexHigh!=indexHigh || data.IndexLow!=indexLow ||
                    (data.Attributes&unsafeAttributes)!=0 || ((data.Attributes&16)!=0)!=directory ||
                    (!directory && data.Links!=1) || !SamePath(path,current))return false;
                if(!directory && expectedHash!=null) {
                    if(((long)data.SizeHigh<<32|data.SizeLow)!=expectedSize ||
                        Time(data.Written)!=expectedWritten || Time(data.Created)!=expectedCreated ||
                        NamedStreams.Inspect(held)!=StreamState.DefaultOnly)return false;
                    if(stream==null)return false;
                    using(var sha=SHA256.Create()) {
                        stream.Seek(0,SeekOrigin.Begin);
                        var buffer=new byte[65536];
                        int count;
                        while((count=stream.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer,0,count,buffer,0);
                        }
                        sha.TransformFinalBlock(buffer,0,0);
                        cancel.ThrowIfCancellationRequested();
                        if(Convert.ToBase64String(sha.Hash)!=expectedHash ||
                            NamedStreams.Inspect(held)!=StreamState.DefaultOnly)return false;
                    }
                }
            }
            // Keep the handle open across the Shell call, including failure and cancellation.
            return true;
        }
        internal static bool SamePath(string path,SafeFileHandle file,bool reportPathErrors=false) {
            var resolved = new StringBuilder(512);
            uint length=GetFinalPathNameByHandle(file,resolved,(uint)resolved.Capacity,0);
            if (length>=resolved.Capacity && length<32768) {
                resolved=new StringBuilder((int)length+1);
                length=GetFinalPathNameByHandle(file,resolved,(uint)resolved.Capacity,0);
            }
            if (length==0 && reportPathErrors) throw new Win32Exception(Marshal.GetLastWin32Error());
            return length>0 && length<resolved.Capacity &&
                String.Equals(resolved.ToString().TrimEnd('\\'),NativePath(path).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase);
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
            foreach(MutexAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                var sid=rule.IdentityReference as SecurityIdentifier;
                if(rule.AccessControlType==AccessControlType.Allow && (sid==null || !FileGuard.TrustedSid(sid)))
                    throw new IOException("Недоверенные права доступа к мьютексу.");
            }
        }
        internal static Mutex Cleanup() {return Create(@"Global\CleanupStudio."+FileGuard.CurrentUser().Value+".cleanup");}
    }
}
