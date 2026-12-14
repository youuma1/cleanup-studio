using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio {
    internal sealed class DriveRecycleInfo {
        public string RootPath;
        public long ItemCount;
        public long Bytes;
        public string Error;
    }
    internal sealed class BinPlan {
        public readonly List<string> Roots=new List<string>();
        public readonly List<string> Errors=new List<string>();
        public long Count, Bytes;
        internal bool SameContent(BinPlan other) =>
            other!=null && Count==other.Count && Bytes==other.Bytes &&
            Roots.SequenceEqual(other.Roots,StringComparer.OrdinalIgnoreCase) &&
            Errors.SequenceEqual(other.Errors,StringComparer.Ordinal);
    }
    internal sealed class BinResult {
        internal readonly List<string> Errors=new List<string>();
        internal int ClearedVolumes, SkippedVolumes;
        internal bool Cancelled;
        internal CleanupOutcome Outcome {get{return Cancelled?CleanupOutcome.Cancelled:
            Errors.Count>0 || SkippedVolumes>0?CleanupOutcome.Partial:CleanupOutcome.Completed;}}
        internal string State {get{return Outcome==CleanupOutcome.Cancelled?"Отменено":
            Outcome==CleanupOutcome.Partial?"Очищено частично":"Очистка завершена";}}
        internal string Text {get{return "Корзина: "+State+". Очищено томов: "+ClearedVolumes+
            ". Пропущено томов: "+SkippedVolumes+". Ошибок: "+Errors.Count+". "+String.Join("; ",Errors);}}
    }
    [ComVisible(true),Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags,IntPtr item,IntPtr name);
        [PreserveSig] int PostRenameItem(uint flags,IntPtr item,IntPtr name,int result,IntPtr newItem);
        [PreserveSig] int PreMoveItem(uint flags,IntPtr item,IntPtr destination,IntPtr name);
        [PreserveSig] int PostMoveItem(uint flags,IntPtr item,IntPtr destination,IntPtr name,int result,IntPtr newItem);
        [PreserveSig] int PreCopyItem(uint flags,IntPtr item,IntPtr destination,IntPtr name);
        [PreserveSig] int PostCopyItem(uint flags,IntPtr item,IntPtr destination,IntPtr name,int result,IntPtr newItem);
        [PreserveSig] int PreDeleteItem(uint flags,IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags,IntPtr item,int result,IntPtr newItem);
        [PreserveSig] int PreNewItem(uint flags,IntPtr destination,IntPtr name);
        [PreserveSig] int PostNewItem(uint flags,IntPtr destination,IntPtr name,IntPtr template,uint attributes,int result,IntPtr newItem);
        [PreserveSig] int UpdateProgress(uint total,uint complete);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    internal sealed class DirectoryRecycleProgress : IFileOperationProgressSink {
        internal int Failure {get;private set;}
        internal bool Confirmed {get;private set;}
        int IFileOperationProgressSink.StartOperations() {return 0;}
        int IFileOperationProgressSink.FinishOperations(int result) {return 0;}
        int IFileOperationProgressSink.PreRenameItem(uint flags,IntPtr item,IntPtr name) {return 0;}
        int IFileOperationProgressSink.PostRenameItem(uint flags,IntPtr item,IntPtr name,int result,IntPtr newItem) {return 0;}
        int IFileOperationProgressSink.PreMoveItem(uint flags,IntPtr item,IntPtr destination,IntPtr name) {return 0;}
        int IFileOperationProgressSink.PostMoveItem(uint flags,IntPtr item,IntPtr destination,IntPtr name,int result,IntPtr newItem) {return 0;}
        int IFileOperationProgressSink.PreCopyItem(uint flags,IntPtr item,IntPtr destination,IntPtr name) {return 0;}
        int IFileOperationProgressSink.PostCopyItem(uint flags,IntPtr item,IntPtr destination,IntPtr name,int result,IntPtr newItem) {return 0;}
        int IFileOperationProgressSink.PreDeleteItem(uint flags,IntPtr item) {return 0;}
        internal string RecycledPath {get;private set;}
        int IFileOperationProgressSink.PostDeleteItem(uint flags,IntPtr item,int result,IntPtr newItem) {
            if(result<0)Failure=result;
            // Shell reports success with S_OK or a positive success HRESULT
            // (for example 0x00270008 on recycle), not only with zero.
            Confirmed=result>=0 && newItem!=IntPtr.Zero;
            if(Confirmed && newItem.ToInt64()>0x10000) {
                // Capture the $R path so callers can post-verify that Shell moved
                // exactly the object that was verified (rename preserves file IDs).
                // The magnitude guard only skips capture for implausible
                // pointers; real Shell COM pointers are heap addresses.
                IShellItem shellItem=null;
                try {
                    shellItem=(IShellItem)Marshal.GetTypedObjectForIUnknown(newItem,typeof(IShellItem));
                    IntPtr value;
                    shellItem.GetDisplayName(0x80058000,out value);
                    try {RecycledPath=Marshal.PtrToStringUni(value);}
                    finally {Marshal.FreeCoTaskMem(value);}
                } catch(Exception) {
                    RecycledPath=null;
                } finally {
                    if(shellItem!=null)Marshal.ReleaseComObject(shellItem);
                }
            }
            return 0;
        }
        int IFileOperationProgressSink.PreNewItem(uint flags,IntPtr destination,IntPtr name) {return 0;}
        int IFileOperationProgressSink.PostNewItem(uint flags,IntPtr destination,IntPtr name,IntPtr template,uint attributes,int result,IntPtr newItem) {return 0;}
        int IFileOperationProgressSink.UpdateProgress(uint total,uint complete) {return 0;}
        int IFileOperationProgressSink.ResetTimer() {return 0;}
        int IFileOperationProgressSink.PauseTimer() {return 0;}
        int IFileOperationProgressSink.ResumeTimer() {return 0;}
    }

    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem {
        void BindToHandler(IntPtr context,ref Guid handler,ref Guid id,out IntPtr value);
        void GetParent(out IShellItem item);
        void GetDisplayName(uint kind,out IntPtr name);
    }

    internal sealed class RecycledVerificationException : IOException {
        internal RecycledVerificationException(string message) : base(message) { }
    }
    internal static class RecycleBin {
        internal static Task RunSta(Action action) {
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(()=>{
                try {action();completion.SetResult(true);}
                catch(Exception error) {completion.SetException(error);}
            }){IsBackground=true,Name="Cleanup Studio Shell"};
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return completion.Task;
        }
        [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation {
            void Advise(IntPtr sink,out uint cookie);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage(IntPtr message);
            void SetProgressDialog(IntPtr dialog);
            void SetProperties(IntPtr properties);
            void SetOwnerWindow(IntPtr window);
            void ApplyPropertiesToItem(IntPtr item);
            void ApplyPropertiesToItems(IntPtr items);
            void RenameItem(IntPtr item,IntPtr name,IntPtr sink);
            void RenameItems(IntPtr items,IntPtr name);
            void MoveItem(IntPtr item,IntPtr directory,IntPtr name,IntPtr sink);
            void MoveItems(IntPtr items,IntPtr directory);
            void CopyItem(IntPtr item,IntPtr directory,IntPtr name,IntPtr sink);
            void CopyItems(IntPtr items,IntPtr directory);
            void DeleteItem(IntPtr item,IntPtr sink);
            void DeleteItems(IntPtr items);
            void NewItem(IntPtr folder,uint attributes,IntPtr name,IntPtr template,IntPtr sink);
            [PreserveSig] int PerformOperations();
            [return:MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path,IntPtr bind,ref Guid iid,out IntPtr item);
        internal static bool TryMoveFile(string path,Func<bool> releaseVerifiedTarget) {return TryMove(path,false,releaseVerifiedTarget,null);}
        internal static bool TryMoveFile(string path,Func<bool> releaseVerifiedTarget,Func<string,bool> confirmRecycled) {return TryMove(path,false,releaseVerifiedTarget,confirmRecycled);}
        internal static bool TryMoveDirectory(string path,Func<bool> releaseVerifiedTarget) {return TryMove(path,true,releaseVerifiedTarget,null);}
        internal static bool TryMoveDirectory(string path,Func<bool> releaseVerifiedTarget,Func<string,bool> confirmRecycled) {return TryMove(path,true,releaseVerifiedTarget,confirmRecycled);}
        internal static void CompleteMove(string path,DirectoryRecycleProgress progress,Func<int> perform,Func<bool> aborted,Func<string,bool> confirmRecycled) {
            try {
                int operationResult=perform();
                if(progress.Failure<0)
                    throw new COMException("Не удалось безопасно перенести объект в Корзину.",progress.Failure);
                Marshal.ThrowExceptionForHR(operationResult,new IntPtr(-1));
                if(aborted())throw new IOException("Windows прервала перенос в Корзину.");
                if(!progress.Confirmed)throw new IOException("Результат переноса в Корзину неизвестен. Проверьте путь вручную: "+path);
                if(confirmRecycled!=null && !confirmRecycled(progress.RecycledPath))
                    throw new IOException("Содержимое или идентичность не совпали с проверенными.");
            } catch(Exception error) {
                if(progress.Confirmed)
                    throw new RecycledVerificationException("Объект уже перенесён в Корзину, но возникла ошибка: "+error.Message+" Проверьте Корзину вручную, исходный путь: "+path);
                throw;
            }
        }
        static bool TryMove(string path,bool directory,Func<bool> releaseVerifiedTarget,Func<string,bool> confirmRecycled) {
            // RECYCLEONDELETE requests recycling. Leave Shell confirmation enabled for any fallback.
            if(Environment.OSVersion.Version.Major<10 || Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA) {
                if(directory)throw new IOException("Системная операция переноса в Корзину недоступна.");
                return false;
            }
            if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path.Substring(8);
            else if(path.StartsWith(@"\\?\",StringComparison.OrdinalIgnoreCase))path=path.Substring(4);
            if(path.Length>259)throw new IOException("Корзина Windows не поддерживает путь длиннее 259 символов: "+path);
            IFileOperation shell=null;
            IntPtr item=IntPtr.Zero, sink=IntPtr.Zero;
            try {
                shell=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true));
                var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item));
                shell.SetOperationFlags(0x00080000|0x0040|0x0004|0x0400|0x00100000);
                var progress=new DirectoryRecycleProgress();
                sink=Marshal.GetComInterfaceForObject(progress,typeof(IFileOperationProgressSink));
                shell.DeleteItem(item,sink);
                if(!releaseVerifiedTarget())return false;
                CompleteMove(path,progress,()=>shell.PerformOperations(),()=>shell.GetAnyOperationsAborted(),confirmRecycled);
                return true;
            } catch(COMException error) {throw new IOException("Корзина: "+Describe(path,error.ErrorCode),error);}
            finally {
                if(shell!=null)Marshal.ReleaseComObject(shell);
                if(sink!=IntPtr.Zero)Marshal.Release(sink);
                if(item!=IntPtr.Zero)Marshal.Release(item);
            }
        }
        [StructLayout(LayoutKind.Sequential, Pack=8)]
        struct Query { public int Size; public long Bytes, Count; }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string root,ref Query result);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern int SHEmptyRecycleBin(IntPtr owner,string root,uint flags);
        internal static List<DriveRecycleInfo> QueryByDrive(CancellationToken token=default(CancellationToken)) {
            var list=new List<DriveRecycleInfo>();
            foreach(var drive in DriveInfo.GetDrives()) {
                token.ThrowIfCancellationRequested();
                try {
                    if(drive.DriveType!=DriveType.Fixed || !drive.IsReady)continue;
                    var record=new Query {Size=Marshal.SizeOf(typeof(Query))};
                    int resultCode=SHQueryRecycleBin(drive.Name,ref record);
                    if(resultCode!=0) {
                        list.Add(new DriveRecycleInfo {
                            RootPath=drive.Name,
                            ItemCount=0,
                            Bytes=0,
                            Error=Describe(drive.Name,resultCode)
                        });
                        continue;
                    }
                    list.Add(new DriveRecycleInfo {
                        RootPath=drive.Name,
                        ItemCount=record.Count,
                        Bytes=record.Bytes
                    });
                } catch(IOException error) {
                    list.Add(new DriveRecycleInfo {RootPath=drive.Name,Error=Describe(drive.Name,error.HResult)});
                } catch(UnauthorizedAccessException error) {
                    list.Add(new DriveRecycleInfo {RootPath=drive.Name,Error=Describe(drive.Name,error.HResult)});
                }
            }
            return list;
        }
        internal static string NormalizeDriveRoot(string rootPath) {
            if(String.IsNullOrWhiteSpace(rootPath))return null;
            string clean=FileGuard.StripExtendedPrefix(rootPath.Trim()).Replace('/','\\');
            if(clean.Length==2 && Char.IsLetter(clean[0]) && clean[1]==':')clean=clean+"\\";
            if(clean.Length==3 && Char.IsLetter(clean[0]) && clean[1]==':' && clean[2]=='\\')
                return Char.ToUpperInvariant(clean[0])+":\\";
            return null;
        }
        internal static BinResult EmptyDrive(string rootPath,CancellationToken token=default(CancellationToken)) {
            string normalized=NormalizeDriveRoot(rootPath);
            if(normalized==null)throw new ArgumentException("Указан некорректный корень диска для очистки Корзины: "+rootPath);
            var plan=new BinPlan();
            plan.Roots.Add(normalized);
            return Empty(plan,token);
        }
        internal static BinResult EmptyDrive(string rootPath,CancellationToken token,Func<string,int?> emptyVolume) {
            string normalized=NormalizeDriveRoot(rootPath);
            if(normalized==null)throw new ArgumentException("Указан некорректный корень диска для очистки Корзины: "+rootPath);
            var plan=new BinPlan();
            plan.Roots.Add(normalized);
            return Empty(plan,token,emptyVolume);
        }
        internal static BinPlan Scan(CancellationToken token) {
            var result=new BinPlan();
            foreach(var drive in DriveInfo.GetDrives()) {
                token.ThrowIfCancellationRequested();
                try {
                    if(drive.DriveType!=DriveType.Fixed || !drive.IsReady)continue;
                    var record=new Query {Size=Marshal.SizeOf(typeof(Query))};
                    int resultCode=SHQueryRecycleBin(drive.Name,ref record);
                    if(resultCode!=0) {result.Errors.Add(Describe(drive.Name,resultCode));continue;}
                    if(record.Count<=0)continue;
                    result.Roots.Add(drive.Name);
                    result.Count+=record.Count;
                    result.Bytes+=record.Bytes;
                } catch(IOException error) {result.Errors.Add(Describe(drive.Name,error.HResult));}
                catch(UnauthorizedAccessException error) {result.Errors.Add(Describe(drive.Name,error.HResult));}
            }
            return result;
        }
        internal static string Describe(string path,int code) {
            return path+" · HRESULT 0x"+code.ToString("X8");
        }
        internal static BinResult Empty(BinPlan selected,CancellationToken token) {
            return Empty(selected,token,root=>{
                var drive=new DriveInfo(root);
                return drive.DriveType==DriveType.Fixed && drive.IsReady?SHEmptyRecycleBin(IntPtr.Zero,root,7):(int?)null;
            });
        }
        internal static BinResult Empty(BinPlan selected,CancellationToken token,Func<string,int?> emptyVolume) {
            var result=new BinResult();
            result.Errors.AddRange(selected.Errors);
            for(int i=0;i<selected.Roots.Count;i++) {
                if(token.IsCancellationRequested) {
                    result.Cancelled=true;
                    result.SkippedVolumes+=selected.Roots.Count-i;
                    break;
                }
                string root=selected.Roots[i];
                try {
                    int? code=emptyVolume(root);
                    if(!code.HasValue){result.SkippedVolumes++;result.Errors.Add(root+" · том недоступен");}
                    else if(code.Value==0)result.ClearedVolumes++;
                    else result.Errors.Add(Describe(root,code.Value));
                } catch(IOException error) {result.Errors.Add(Describe(root,error.HResult));}
                catch(UnauthorizedAccessException error) {result.Errors.Add(Describe(root,error.HResult));}
            }
            return result;
        }
    }
}
