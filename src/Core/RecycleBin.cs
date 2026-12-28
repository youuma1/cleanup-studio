using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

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
    internal static class RecycleBin {
        // Only inspect or empty existing bins. Shell transfers resolve paths
        // after validation and cannot guarantee the identity of the target.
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
                    var record=new Query {Size=Marshal.SizeOf<Query>()};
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
            if(clean.Length==2 && Char.IsAsciiLetter(clean[0]) && clean[1]==':')clean=clean+"\\";
            if(clean.Length==3 && Char.IsAsciiLetter(clean[0]) && clean[1]==':' && clean[2]=='\\')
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
                    var record=new Query {Size=Marshal.SizeOf<Query>()};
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
            return path+" · HRESULT 0x"+code.ToString("X8",System.Globalization.CultureInfo.InvariantCulture);
        }
        internal static BinResult Empty(BinPlan selected,CancellationToken token) {
            return Empty(selected,token,root=>{
                var drive=new DriveInfo(root);
                return drive.DriveType==DriveType.Fixed && drive.IsReady?SHEmptyRecycleBin(IntPtr.Zero,root,7):(int?)null;
            });
        }
        internal static BinResult Empty(BinPlan selected,CancellationToken token,Func<string,int?> emptyVolume) {
            ArgumentNullException.ThrowIfNull(selected);
            var result=new BinResult();
            result.Errors.AddRange(selected.Errors);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<selected.Roots.Count;i++) {
                if(token.IsCancellationRequested) {
                    result.Cancelled=true;
                    result.SkippedVolumes+=selected.Roots.Count-i;
                    break;
                }
                string root=NormalizeDriveRoot(selected.Roots[i]);
                if(root==null){result.SkippedVolumes++;result.Errors.Add(selected.Roots[i]+" · некорректный корень");continue;}
                if(!seen.Add(root))continue;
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
