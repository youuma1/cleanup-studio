using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Win32.SafeHandles;

namespace CleanupStudio {
    internal sealed class Package {
        public string Name, Id, Installed, Available, Source, Scope;
        public string Environment, RiskTag;
        internal string Manager="WinGet";
        internal string Key=>string.IsNullOrEmpty(Environment)?Manager+"|"+Source+"|"+Id:Manager+"|"+Source+"|"+Environment+"|"+Id;
        public bool Pinned, PinsUnknown;
    }
    internal sealed class PinnedPackage {
        public string Name, Id, Version, Source, PinType;
    }
    internal sealed class PinListResult {
        public readonly List<PinnedPackage> Pins = new List<PinnedPackage>();
        public bool Supported = true;
        public bool Incomplete;
        public string Status;
    }
    internal sealed class PackageDetails {
        public string Id, Publisher, Version, Homepage, License, ReleaseNotesUrl, ReleaseNotes, Description, RawText, Error;
        public bool Success;
    }
    public sealed class WinGetHistoryEntry {
        public string Manager {get;set;}
        public string Utc {get;set;}
        public string SessionId {get;set;}
        public string Id {get;set;}
        public string Name {get;set;}
        public string FromVersion {get;set;}
        public string ToVersion {get;set;}
        public string Source {get;set;}
        public bool Success {get;set;}
        public string Message {get;set;}
    }
    public sealed class WinGetHistoryFile {
        public int Version {get;set;}
        public WinGetHistoryEntry[] Entries {get;set;}
    }
    internal sealed record ClippedWinGetRow(string Name,string PrefixId,string Installed,string Available,string Source,string Scope);
    internal sealed class PackageScan {
        public readonly List<Package> Packages = new List<Package>();
        public readonly List<ClippedWinGetRow> Clipped = new List<ClippedWinGetRow>();
        public string Status;
        public bool Failed;
        public bool Partial;
        public long ElapsedMs;
        public int ExitCode;
        public bool TimedOut;
        public string SafeError;
    }
    internal enum PackageUpdateState { Completed, Updated, Current, RebootRequired, Failed, TimedOut, Cancelled }
    internal sealed class PackageUpdate {
        public Package Package;
        public string Status;
        public string ReasonCode;
        public string SafeDetail;
        public bool Retryable;
        public bool StopQueue;
        public PackageUpdateState State;
        public int? ErrorCode;
    }
    internal sealed class UpdateQueueGate : IDisposable {
        readonly ManualResetEventSlim resume = new(true);
        volatile bool paused;
        internal bool Paused => paused;
        internal void Pause() { paused = true; resume.Reset(); }
        internal void Resume() { paused = false; resume.Set(); }
        internal void Wait(CancellationToken token) {
            if(paused)resume.Wait(token);
            else token.ThrowIfCancellationRequested();
        }
        public void Dispose() => resume.Dispose();
    }
    internal sealed class WinGetOutput {
        internal int ExitCode;
        internal string Output, Error;
        internal bool Truncated, TimedOut;
    }
    internal static partial class WinGet {
        const uint OpenReparsePoint=0x00200000;
        const uint FsctlGetReparsePoint=0x000900A8;
        const uint ReparseTagAppExecLink=0x8000001B;
        static readonly SecurityIdentifier TrustedInstallerSid=
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle device,uint code,IntPtr input,uint inputSize,
            byte[] output,uint outputSize,out uint bytesReturned,IntPtr overlapped);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityInfo(SafeFileHandle handle,int type,uint information,out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
        [DllImport("advapi32.dll")]
        static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        public static string PathToExe {
            get {
                var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
                return ValidateExecutable(path) ? path : null;
            }
        }
        internal static bool ValidateExecutable(string aliasPath,string programFilesRoot=null) {
            if(String.IsNullOrWhiteSpace(aliasPath))return false;
            try {
                using(var handle=CreateFile(FileGuard.NativePath(aliasPath),0x80u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                    if(handle.IsInvalid)return false;
                    var buffer=new byte[16384];
                    uint returned;
                    if(!DeviceIoControl(handle,FsctlGetReparsePoint,IntPtr.Zero,0,buffer,(uint)buffer.Length,out returned,IntPtr.Zero))
                        return false;
                    string packageFamily,targetPath;
                    if(!ParseAppExecLink(buffer,(int)returned,out packageFamily,out targetPath))return false;
                    if(!IsTrustedAppExecTarget(packageFamily,targetPath,programFilesRoot))return false;
                    return ValidateTargetSecurity(targetPath);
                }
            } catch(Exception error) {
                if(error is IOException || error is UnauthorizedAccessException || error is Win32Exception || error is ArgumentException)
                    return false;
                throw;
            }
        }
        internal static bool ParseAppExecLink(byte[] buffer,int length,out string packageFamily,out string targetPath) {
            packageFamily=null;targetPath=null;
            if(buffer==null || length<12 || buffer.Length<length)return false;
            uint tag=BitConverter.ToUInt32(buffer,0);
            if(tag!=ReparseTagAppExecLink)return false;
            ushort dataLength=BitConverter.ToUInt16(buffer,4);
            int end=Math.Min(length,8+dataLength);
            if(end<12)return false;
            uint version=BitConverter.ToUInt32(buffer,8);
            if(version==0)return false;
            int pos=12;
            string[] strings=new string[3];
            for(int i=0;i<3;i++) {
                int start=pos;
                while(pos+1<end && (buffer[pos]!=0 || buffer[pos+1]!=0))pos+=2;
                if(pos+1>=end)return false;
                strings[i]=Encoding.Unicode.GetString(buffer,start,pos-start);
                pos+=2;
            }
            if(String.IsNullOrWhiteSpace(strings[0]) || String.IsNullOrWhiteSpace(strings[2]))return false;
            packageFamily=strings[0];
            targetPath=strings[2];
            return true;
        }
        internal static bool IsTrustedAppExecTarget(string packageFamily,string targetPath,string programFilesRoot=null) {
            if(String.IsNullOrWhiteSpace(packageFamily) || String.IsNullOrWhiteSpace(targetPath))return false;
            if(!packageFamily.StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase))return false;
            string cleanTarget=FileGuard.StripExtendedPrefix(targetPath);
            if(!FileGuard.IsAbsoluteDrivePath(cleanTarget))return false;
            string fullTarget;
            try { fullTarget=Path.GetFullPath(cleanTarget); }
            catch(ArgumentException) { return false; }
            catch(NotSupportedException) { return false; }
            catch(PathTooLongException) { return false; }
            if(!String.Equals(fullTarget,cleanTarget,StringComparison.OrdinalIgnoreCase))return false;
            string root=Path.Combine(programFilesRoot??Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps").TrimEnd('\\')+"\\";
            if(!fullTarget.StartsWith(root,StringComparison.OrdinalIgnoreCase))return false;
            string relative=fullTarget.Substring(root.Length);
            if(!relative.StartsWith("Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase))return false;
            return String.Equals(Path.GetFileName(fullTarget),"winget.exe",StringComparison.OrdinalIgnoreCase);
        }
        static bool TrustedSystemSid(SecurityIdentifier sid) {
            return sid!=null && (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
                sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                sid.Equals(TrustedInstallerSid));
        }
        internal static bool ValidateTargetAcl(FileSystemSecurity acl) {
            if(acl==null)return false;
            var owner=acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if(!TrustedSystemSid(owner))return false;
            const FileSystemRights modify=(FileSystemRights)0x52000000 | FileSystemRights.WriteData | FileSystemRights.AppendData |
                FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
                FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))) {
                var sid=rule.IdentityReference as SecurityIdentifier;
                if(rule.AccessControlType==AccessControlType.Allow && (rule.FileSystemRights & modify)!=0 && !TrustedSystemSid(sid))
                    return false;
            }
            return true;
        }
        static bool ValidateTargetSecurity(string targetPath) {
            FileAttributes attributes;
            try { attributes=File.GetAttributes(targetPath); }
            catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
            if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))!=0)return false;
            using(var handle=CreateFile(FileGuard.NativePath(targetPath),0x00020080u,7u,IntPtr.Zero,3,OpenReparsePoint,IntPtr.Zero)) {
                if(handle.IsInvalid)return false;
                IntPtr owner,group,dacl,sacl,descriptor;
                uint error=GetSecurityInfo(handle,1,5,out owner,out group,out dacl,out sacl,out descriptor);
                if(error!=0)return false;
                try {
                    var bytes=new byte[GetSecurityDescriptorLength(descriptor)];
                    Marshal.Copy(descriptor,bytes,0,bytes.Length);
                    var acl=new FileSecurity();
                    acl.SetSecurityDescriptorBinaryForm(bytes);
                    return ValidateTargetAcl(acl);
                } finally { LocalFree(descriptor); }
            }
        }
        static readonly Regex Token = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z",RegexOptions.CultureInvariant);
        internal static readonly Regex Escape = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]");
        const int NoUpdate = unchecked((int)0x8A15002B); // -1978335189 APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE
        const int PinDoesNotExist = unchecked((int)0x8A150063); // -1978335133 APPINSTALLER_CLI_ERROR_PIN_DOES_NOT_EXIST
        internal const int RebootRequiredToFinish = unchecked((int)0x8A150109); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_TO_FINISH
        internal const int RebootRequiredForInstall = unchecked((int)0x8A15010A); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_REQUIRED_FOR_INSTALL
        internal const int RebootInitiated = unchecked((int)0x8A15010B); // APPINSTALLER_CLI_ERROR_INSTALL_REBOOT_INITIATED
        internal const int ErrorSuccessRebootRequired = 3010;
        static readonly char[] LineBreaks=['\n','\r'];
        static readonly System.Buffers.SearchValues<char> ColonChars=System.Buffers.SearchValues.Create(":\uFF1A");
        public static PackageScan Parse(string content,int code,bool truncated=false) => Parse(content,code,truncated,null);
        internal static PackageScan Parse(string content,int code,bool truncated,string defaultSource) {
            var scan = new PackageScan{ExitCode=code};
            if (code == NoUpdate) { scan.Status="WinGet не нашёл применимых обновлений."; return scan; }
            if (code != 0) { scan.Failed=true; scan.Status="Проверка WinGet не завершилась. Проверьте App Installer и доступность источников. Код 0x"+code.ToString("X8",CultureInfo.InvariantCulture); return scan; }
            var lines = Escape.Replace(content ?? "", "").Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            var ids = new Dictionary<string,Package>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool invalidRows = truncated;
            bool allowFour = !string.IsNullOrEmpty(defaultSource) && Identifier(defaultSource);
            for (int i=0;i+1<lines.Length;i++) {
                if (!Regex.IsMatch(lines[i+1],@"^\s*-{8,}(?:\s+-+)*\s*$")) continue;
                var header = Regex.Matches(lines[i],@"\S+(?: \S+)*(?=\s{2,}|$)");
                bool alignedColumns = (allowFour && header.Count==4) || header.Count==5 || header.Count==6;
                if (!alignedColumns) header=Regex.Matches(lines[i],@"\S+");
                int[] columns=header.Cast<Match>().Select(m=>DisplayPosition(lines[i],m.Index)).ToArray();
                for (int j=i+2;j<lines.Length;j++) {
                    if (IsProgress(lines[j]))continue;
                    if (Regex.IsMatch(lines[j],@"^\s*-{8,}\s*$")) break;
                    var fields=(columns.Length==4 && allowFour) || columns.Length==5 || columns.Length==6 ? SplitColumns(lines[j],columns) : [];
                    if (!ValidRow(fields,allowFour)) {
                        if(fields.Length>=4 && Clipped(fields[1]) && fields[0].Length>0 && fields[2].Length>0 && Regex.IsMatch(fields[3],@"\d")) {
                            string src=fields.Length==4?defaultSource:fields[fields.Length-1];
                            if(Identifier(src)) {
                                string prefix=fields[1].Replace("...","",StringComparison.Ordinal).TrimEnd('…').Trim();
                                if(prefix.Length>=3)scan.Clipped.Add(new ClippedWinGetRow(fields[0],prefix,fields[2],fields[3],src,"Неизвестно"));
                            }
                            invalidRows=true;
                            continue;
                        }
                        if(fields.Length>1 && (Clipped(fields[1]) || Clipped(fields[fields.Length-1]))) {
                            invalidRows=true;
                            continue;
                        }
                        if(alignedColumns && fields.Length>=5 && fields[0].Length>0 && fields[1].Length>0 &&
                            !fields[1].AsSpan().ContainsAny(" \t") && fields[2].Length>0 &&
                            Regex.IsMatch(fields[3],@"\d") && Identifier(fields[fields.Length-1]) && !Identifier(fields[1])) {
                            invalidRows=true;
                            continue;
                        }
                        fields=allowFour ? FallbackColumns4(lines[j]) : FallbackColumns(lines[j]);
                    }
                    if (!ValidRow(fields,allowFour)) {
                        if (!IsSummary(lines[j]))invalidRows=true;
                        if(scan.Packages.Count>0 && j+1<lines.Length && Regex.IsMatch(lines[j+1],@"^\s*-{8,}\s*$")) break;
                        continue;
                    }
                    string source,scope;
                    if(fields.Length==4 && allowFour) {
                        source=defaultSource;
                        scope="Неизвестно";
                    } else {
                        bool sourceFirst=fields.Length==6 && (ScopeName(fields[5])!="Неизвестно" ||
                            (header.Count==6 && Regex.IsMatch(header[4].Value,@"^(source|источник)$",RegexOptions.IgnoreCase)));
                        scope=fields.Length==6?ScopeName(fields[sourceFirst?5:4]):"Неизвестно";
                        source=fields[sourceFirst?4:fields.Length-1];
                    }
                    if (!Identifier(source)) {invalidRows=true;continue;}
                    var key = fields[1] + "|" + source;
                    if(ambiguous.Contains(key))continue;
                    Package first;
                    if(ids.TryGetValue(key,out first)) {
                        if(first.Installed!=fields[2] || first.Available!=fields[3] || first.Scope!=scope) {
                            scan.Packages.Remove(first);
                            ambiguous.Add(key);
                            invalidRows=true;
                        }
                    } else {
                        var package=new Package{Name=SupportDiagnostics.DisplayLine(fields[0]).Trim(),Id=fields[1],Installed=fields[2],Available=fields[3],Source=source,Scope=scope};
                        ids.Add(key,package);
                        scan.Packages.Add(package);
                    }
                }
                break;
            }
            // Resolve conflicting duplicate IDs first, even when one row reports no change.
            scan.Packages.RemoveAll(x=>string.Equals(x.Installed.Trim(),x.Available.Trim(),StringComparison.OrdinalIgnoreCase));
            scan.Partial=invalidRows;
            scan.Status = (scan.Packages.Count == 0 ? "Список обновлений недоступен или пуст. Проверьте App Installer." :
                "Доступно обновлений: "+scan.Packages.Count+".")+(invalidRows?" Часть списка не прочитана.":"");
            return scan;
        }
        internal static int RecoverClippedIds(PackageScan scan,IEnumerable<string> fullIds) {
            if(scan==null || scan.Clipped.Count==0 || fullIds==null)return 0;
            var pool=fullIds.Where(Identifier).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(pool.Length==0)return 0;
            var existing=scan.Packages.Select(p=>p.Id+"|"+p.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int recovered=0;
            var remaining=new List<ClippedWinGetRow>();
            foreach(var row in scan.Clipped) {
                var matches=pool.Where(id=>id.StartsWith(row.PrefixId,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(matches.Length==1) {
                    string fullId=matches[0];
                    if(existing.Add(fullId+"|"+row.Source) && !string.Equals(row.Installed.Trim(),row.Available.Trim(),StringComparison.OrdinalIgnoreCase)) {
                        scan.Packages.Add(new Package{Name=SupportDiagnostics.DisplayLine(row.Name).Trim(),Id=fullId,Installed=row.Installed,Available=row.Available,Source=row.Source,Scope=row.Scope});
                    }
                    recovered++;
                } else {
                    remaining.Add(row);
                }
            }
            scan.Clipped.Clear();
            scan.Clipped.AddRange(remaining);
            if(recovered>0 && remaining.Count==0)scan.Partial=false;
            return recovered;
        }
        static bool IsProgress(string line) {
            return Regex.IsMatch(line.Trim(),@"^(?:[|/\\-]|[█▒░▓].*|working[\s.…]*|выполняется[\s.…]*|загрузка[\s.…]*)$",RegexOptions.IgnoreCase);
        }
        static bool IsSummary(string line) {
            return Regex.IsMatch(line.Trim(),
                @"^(?:\d+\s+(?:upgrades? available|Aktualisierungen? verf\u00fcgbar|mises? \u00e0 niveau disponibles?|actualizaciones? disponibles?|atualiza\u00e7(?:\u00e3o|\u00f5es) dispon\u00edve(?:l|is)|aktualizac[\u00edei]\s+k\s+dispozici)\.?|" +
                @"(?:Доступны обновления|Aktualisierungen verf\u00fcgbar|Mises \u00e0 niveau disponibles|Actualizaciones disponibles):\s*\d+\.?|" +
                @"\d+\s*(?:個のアップグレード|个升级可用).*|" +
                @".*\bwinget\s+pin\b.*|.*--include-pinned.*|" +
                @"Несколько.*--include-unknown.*|.*--include-unknown.*)$",
                RegexOptions.IgnoreCase);
        }
        static bool ValidRow(string[] fields,bool allowFour=false) {
            if((fields.Length!=5 && fields.Length!=6 && !(allowFour && fields.Length==4)) || fields[0].Length==0 ||
                !Identifier(fields[1]) || fields[2].Length==0 || !Regex.IsMatch(fields[3],@"\d"))return false;
            if(fields.Length==4)return allowFour;
            if(fields.Length==5)return Identifier(fields[4]);
            return Identifier(fields[5]) || (ScopeName(fields[5])!="Неизвестно" && Identifier(fields[4]));
        }
        static string[] FallbackColumns(string line) {
            var m=Regex.Match(line,@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*)\s+(\S+)\s+(\S*\d\S*)\s+(?:(user|machine|system)\s+)?([A-Za-z0-9][A-Za-z0-9._-]*)\s*$",RegexOptions.IgnoreCase);
            if(!m.Success)return [];
            return Enumerable.Range(1,6).Where(i=>i!=5 || m.Groups[5].Success).Select(i=>m.Groups[i].Value).ToArray();
        }
        static string[] FallbackColumns4(string line) {
            var m=Regex.Match(line,@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*\.[A-Za-z0-9._-]+|[A-Za-z0-9]{10,16})\s+(\S+)\s+(\S*\d\S*)\s*$",RegexOptions.IgnoreCase);
            if(!m.Success)return [];
            return [m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Value,m.Groups[4].Value];
        }
        static string ScopeName(string value) {
            if (Regex.IsMatch(value,@"^(user|пользователь|benutzer|utilisateur|usuario|u\u017eivatel|usu\u00e1rio|ユーザー|用户)$",RegexOptions.IgnoreCase)) return "User";
            if (Regex.IsMatch(value,@"^(machine|system|система|системная|computer|ordinateur|m\u00e1quina|maquina|po\u010d\u00edta\u010d|コンピューター|计算机)$",RegexOptions.IgnoreCase)) return "System";
            return "Неизвестно";
        }
        static int DisplayPosition(string text,int end) {
            int position=0;
            for(int i=0;i<end;i++) position+=CellWidth(text[i]);
            return position;
        }
        static int CellWidth(char c) {
            var category=CharUnicodeInfo.GetUnicodeCategory(c);
            if (category==UnicodeCategory.NonSpacingMark || category==UnicodeCategory.EnclosingMark) return 0;
            return c>=0x1100 && c<=0x115f || c>=0x2e80 && c<=0xa4cf || c>=0xac00 && c<=0xd7a3 ||
                c>=0xf900 && c<=0xfaff || c>=0xff01 && c<=0xff60 ? 2 : 1;
        }
        static string[] SplitColumns(string value,int[] start) {
            var fields = new StringBuilder[start.Length];
            for (int i=0;i<fields.Length;i++) fields[i]=new StringBuilder();
            int column=0, position=0;
            for (int i=0;i<value.Length;i++) {
                var c=value[i];
                while (column<start.Length-1 && position>=start[column+1]) column++;
                fields[column].Append(c);
                if (Char.IsHighSurrogate(c) && i+1<value.Length && Char.IsLowSurrogate(value[i+1])) {
                    fields[column].Append(value[++i]); position+=2;
                } else {
                    position+=CellWidth(c);
                }
            }
            return fields.Select(x=>x.ToString().Trim()).ToArray();
        }
        internal static string[] UpdateArguments(Package row,bool includeUnknown=false) {
            if (row==null || !Identifier(row.Id) || !Identifier(row.Source)) throw new InvalidOperationException("Неверная запись WinGet.");
            return ["upgrade","--id",row.Id,"--exact","--source",row.Source,
                ..includeUnknown?new[]{"--include-unknown"}:Array.Empty<string>(),
                "--silent","--accept-package-agreements","--accept-source-agreements","--disable-interactivity"];
        }
        internal static bool IsValidPackageId(string text) {
            return Identifier(text);
        }
        static bool Clipped(string text) {
            return text.Contains("...",StringComparison.Ordinal) || text.Contains('…',StringComparison.Ordinal);
        }
        static bool Identifier(string text) {
            return text!=null && Token.IsMatch(text) && !Clipped(text);
        }
        static string Diagnostic(string text) {
            if(String.IsNullOrWhiteSpace(text))return "";
            var clean=Escape.Replace(text.Trim(),"");
            return " WinGet: "+(clean.Length>360?string.Concat(clean.AsSpan(0,360),"…"):clean);
        }
        public static Task<PackageScan> Check(CancellationToken token) {
            return Check(token,false);
        }
        public static Task<PackageScan> Check(CancellationToken token,bool includeUnknown) {
            return CheckWithRunner(token,includeUnknown,(args,ct)=>Execute(args,ct,true),ReadExportedPackageIds);
        }
        internal static Task<PackageScan> CheckWithRunner(
            CancellationToken token,
            bool includeUnknown,
            Func<string[],CancellationToken,WinGetOutput> run,
            Func<CancellationToken,string[]> fullIdProvider=null) {
            return Task.Run(() => {
                var sw=Stopwatch.StartNew();
                string[] MakeArgs(string source)=>includeUnknown
                    ?["upgrade","--source",source,"--include-unknown","--accept-source-agreements","--disable-interactivity"]
                    :["upgrade","--source",source,"--accept-source-agreements","--disable-interactivity"];
                // Query winget and msstore independently so an msstore failure/timeout never hides winget packages.
                WinGetOutput Query(string source){
                    try{return run(MakeArgs(source),token);}
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){
                        return new WinGetOutput{Output="",Error=e.GetType().Name,ExitCode=-1};
                    }
                }
                var tWinget=Task.Run(()=>Query("winget"),token);
                var tStore=Task.Run(()=>Query("msstore"),token);
                Task.WaitAll([tWinget,tStore],token);
                var wgOut=tWinget.Result;
                var msOut=tStore.Result;
                var wgScan=Parse(wgOut.Output,wgOut.ExitCode,wgOut.Truncated,"winget");
                var msScan=Parse(msOut.Output,msOut.ExitCode,msOut.Truncated,"msstore");
                if(wgOut.TimedOut){wgScan.Failed=true;wgScan.TimedOut=true;}
                if(msOut.TimedOut){msScan.Failed=true;msScan.TimedOut=true;}

                var merged=new PackageScan{ElapsedMs=sw.ElapsedMilliseconds,ExitCode=wgOut.ExitCode,TimedOut=wgOut.TimedOut&&msOut.TimedOut};
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Merge(PackageScan part){
                    foreach(var p in part.Packages)if(seen.Add(p.Id+"|"+p.Source))merged.Packages.Add(p);
                    merged.Clipped.AddRange(part.Clipped);
                }
                if(!wgScan.Failed)Merge(wgScan);
                if(!msScan.Failed)Merge(msScan);

                // Recover any clipped IDs (e.g. TashfeenAhmed.FreeLLMA…) from winget export JSON.
                if(merged.Clipped.Count>0 && fullIdProvider!=null) {
                    try { RecoverClippedIds(merged,fullIdProvider(token)); }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or System.Text.Json.JsonException) {
                        Debug.WriteLine("RecoverClippedIds: "+ex.GetType().Name);
                    }
                }

                merged.Failed=wgScan.Failed && msScan.Failed;
                merged.Partial=(!merged.Failed && (wgScan.Failed || msScan.Failed || wgScan.Partial || msScan.Partial || merged.Clipped.Count>0));
                if(merged.Failed) {
                    merged.Status=merged.TimedOut?"WinGet не ответил за две минуты.":wgScan.Status+Diagnostic(wgOut.Error);
                } else {
                    merged.Status=(merged.Packages.Count==0?"Список обновлений недоступен или пуст. Проверьте App Installer.":"Доступно обновлений: "+merged.Packages.Count+".")+
                        (merged.Partial?" Часть списка не прочитана.":"");
                }
                string errText=!string.IsNullOrWhiteSpace(wgOut.Error)?wgOut.Error:msOut.Error;
                if(!string.IsNullOrWhiteSpace(errText))merged.SafeError=SupportDiagnostics.MaskPaths(Escape.Replace(errText.Trim(),""));
                sw.Stop();
                merged.ElapsedMs=sw.ElapsedMilliseconds;
                return merged;
            },token);
        }

        static string[] ReadExportedPackageIds(CancellationToken token) {
            string tmp=Path.Combine(Path.GetTempPath(),"cs-wg-ids-"+Guid.NewGuid().ToString("N")+".json");
            try {
                var res=Execute(["export","-o",tmp,"--accept-source-agreements","--disable-interactivity"],token,true);
                if(res.TimedOut||res.ExitCode!=0||!File.Exists(tmp))return [];
                using var opened=FileGuard.OpenRegularRead(tmp);
                if(opened.Stream.Length is <=0 or >2*1024*1024)return [];
                using var doc=System.Text.Json.JsonDocument.Parse(opened.Stream);
                if(!doc.RootElement.TryGetProperty("Sources",out var sources)||sources.ValueKind!=System.Text.Json.JsonValueKind.Array)return [];
                var ids=new List<string>();
                foreach(var s in sources.EnumerateArray()) {
                    if(!s.TryGetProperty("Packages",out var pkgs)||pkgs.ValueKind!=System.Text.Json.JsonValueKind.Array)continue;
                    foreach(var p in pkgs.EnumerateArray()) {
                        if(p.TryGetProperty("PackageIdentifier",out var idEl)&&idEl.ValueKind==System.Text.Json.JsonValueKind.String) {
                            string id=idEl.GetString()?.Trim();
                            if(Identifier(id))ids.Add(id);
                        }
                    }
                }
                return ids.ToArray();
            } finally {
                try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
        }

        internal static bool IsIndexStale(string localAppData,int maxHours=18) {
            try {
                string meta=Path.Combine(AppSettings.AppDataDirectory(localAppData),"winget-index-meta.txt");
                if(!File.Exists(meta))return true;
                string txt=File.ReadAllText(meta).Trim();
                return !DateTime.TryParse(txt,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var last) ||
                    (DateTime.UtcNow-last).TotalHours>=maxHours;
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return true; }
        }

        internal static Task<(bool Ok,long ElapsedMs,string Detail)> RefreshIndexesAsync(CancellationToken token,string localAppData=null) {
            return Task.Run(()=>{
                var sw=Stopwatch.StartNew();
                var path=PathToExe;
                if(path==null)return (false,0L,"missing");
                var res=Capture(StartInfo(path,["source","update","--disable-interactivity"]),TimeSpan.FromSeconds(45),token);
                sw.Stop();
                bool ok=!res.TimedOut&&res.ExitCode==0;
                if(ok&&!string.IsNullOrEmpty(localAppData)) {
                    try {
                        string dir=AppSettings.AppDataDirectory(localAppData);
                        Directory.CreateDirectory(dir);
                        File.WriteAllText(Path.Combine(dir,"winget-index-meta.txt"),DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture));
                    } catch(Exception ex) { Debug.WriteLine("RefreshIndexesAsync: "+ex.GetType().Name); }
                }
                string detail=res.TimedOut?"timedOut":ok?"ok":SupportDiagnostics.MaskPaths(Escape.Replace((res.Error??res.Output??"").Trim(),""));
                return (ok,sw.ElapsedMilliseconds,detail);
            },token);
        }
        public static Task<List<PackageUpdate>> Update(IEnumerable<Package> chosen,CancellationToken token,IProgress<(int step,int total,string name)> progress,
            Action<int,int> onProgress=null,bool includeUnknown=false,Action<CancellationToken> wait=null,Action<UpdateLiveProgress> onLive=null) {
            return Task.Run(()=>RunQueue(chosen,token,progress,(args,cancel)=>Execute(args,cancel,false,onLive),onProgress,includeUnknown,wait,onLive));
        }
        internal static List<PackageUpdate> RunQueue(IEnumerable<Package> chosen,CancellationToken token,IProgress<(int step,int total,string name)> progress,
            Func<string[],CancellationToken,WinGetOutput> run,Action<int,int> onProgress=null,bool includeUnknown=false,Action<CancellationToken> wait=null,Action<UpdateLiveProgress> onLive=null) {
            var results=new List<PackageUpdate>();
            var queue=chosen.ToList();
            if(onProgress!=null && queue.Count>0)onProgress(0,queue.Count);
            for(int index=0;index<queue.Count;index++) {
                if(token.IsCancellationRequested)break;
                try { wait?.Invoke(token); }
                catch(OperationCanceledException) { break; }
                if(token.IsCancellationRequested)break;
                var package=queue[index];
                progress?.Report((index+1,queue.Count,package.Name));
                onLive?.Invoke(new UpdateLiveProgress("checking",null,""));
                var update=new PackageUpdate{Package=package};
                try {
                    var result=package.Manager=="WinGet"
                        ?run(UpdateArguments(package,includeUnknown),token)
                        :UpdateSources.Apply(package,token,onLive==null?null:line=>{
                            var parsed=ParseLiveProgressLine(line);
                            if(parsed!=null)onLive(parsed);
                        });
                    update.ErrorCode=result.ExitCode;
                    if(result.TimedOut) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.TimedOut;
                        update.Status="Превышено 15 минут. Операция может продолжаться в фоне — проверьте установленную версию позже.";
                    } else if(result.ExitCode==0) {
                        bool manual=package.Manager!="WinGet"&&string.IsNullOrEmpty(package.Available);
                        update.State=manual?PackageUpdateState.Completed:PackageUpdateState.Updated;
                        update.Status=manual?"Выполнено":"Обновлено";
                    } else if(result.ExitCode is ErrorSuccessRebootRequired or 1641) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Обновление установлено; для завершения требуется перезагрузка Windows.";
                    } else if(package.Manager!="WinGet"){
                        update.State=PackageUpdateState.Failed;
                        update.Status=string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error;
                    } else if(result.ExitCode==NoUpdate) {
                        update.State=PackageUpdateState.Current;
                        update.Status="Уже актуальна";
                    } else if(result.ExitCode==RebootRequiredToFinish) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Обновление установлено; для завершения требуется перезагрузка Windows.";
                    } else if(result.ExitCode==RebootRequiredForInstall) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Ожидающая перезагрузка Windows блокирует установку. Перезагрузите ПК и повторите.";
                    } else if(result.ExitCode==RebootInitiated) {
                        update.StopQueue=true;
                        update.State=PackageUpdateState.RebootRequired;
                        update.Status="Установщик инициировал перезагрузку Windows. Очередь остановлена.";
                    } else {
                        update.State=PackageUpdateState.Failed;
                        update.Status="Сбой 0x"+result.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+Diagnostic(string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error);
                    }
                    string errorSource=string.IsNullOrWhiteSpace(result.Error)?result.Output:result.Error;
                    var diag=UpdateAdvisor.ClassifyError(package,update.State,update.ErrorCode,errorSource,update.Status);
                    update.ReasonCode=diag.ReasonCode;
                    update.SafeDetail=diag.SafeDetail;
                    update.Retryable=diag.Retryable;
                } catch(Exception error) {
                    if(!(error is InvalidOperationException || error is IOException || error is System.ComponentModel.Win32Exception ||
                        error is OperationCanceledException || error is TimeoutException || error is UnauthorizedAccessException))throw;
                    update.ErrorCode=error is System.ComponentModel.Win32Exception native?native.NativeErrorCode:error.HResult;
                    bool continueQueue=error is InvalidOperationException&&error.Message is "versionUnchanged" or "staleItem" or "Invalid package metadata";
                    if(!continueQueue)update.StopQueue=true;
                    update.State=error is OperationCanceledException?PackageUpdateState.Cancelled:PackageUpdateState.Failed;
                    update.Status=error is OperationCanceledException?"Ожидание отменено. Установка может продолжаться в фоне — проверьте установленную версию позже.":
                        "Сбой выполнения: "+error.Message;
                    var diag=UpdateAdvisor.ClassifyError(package,update.State,update.ErrorCode,error.Message,update.Status);
                    update.ReasonCode=diag.ReasonCode;
                    update.SafeDetail=diag.SafeDetail;
                    update.Retryable=diag.Retryable;
                }
                results.Add(update);
                if(onProgress!=null)onProgress(index+1,queue.Count);
                if(update.StopQueue)break;
            }
            return results;
        }

        static bool IsPinUnsupportedOutput(string output,string error) {
            string combined=((output??"")+"\n"+(error??"")).ToLowerInvariant();
            return combined.Contains("unrecognized command",StringComparison.Ordinal) ||
                combined.Contains("unknown command",StringComparison.Ordinal) ||
                combined.Contains("нераспознанная команда",StringComparison.Ordinal) ||
                combined.Contains("неизвестная команда",StringComparison.Ordinal);
        }

        internal static PinListResult ParsePinList(string content,int code,string error=null) {
            var result=new PinListResult();
            if(code==PinDoesNotExist) {
                result.Status="Закреплённых пакетов нет.";
                return result;
            }
            if(code!=0) {
                if(IsPinUnsupportedOutput(content,error)) {
                    result.Supported=false;
                    result.Status="Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                    return result;
                }
                string cleanOut=Escape.Replace(content??"","").Trim();
                if(cleanOut.Contains("No pins",StringComparison.OrdinalIgnoreCase) ||
                    cleanOut.Contains("Нет закреп",StringComparison.OrdinalIgnoreCase) ||
                    cleanOut.Contains("не найдено",StringComparison.OrdinalIgnoreCase)) {
                    result.Status="Закреплённых пакетов нет.";
                    return result;
                }
                result.Incomplete=true;
                result.Status="Не удалось получить список закреплений WinGet (код 0x"+code.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(error);
                return result;
            }
            var lines=Escape.Replace(content??"","").Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i+1<lines.Length;i++) {
                if(!Regex.IsMatch(lines[i+1],@"^\s*-{8,}(?:\s+-+)*\s*$"))continue;
                var header=Regex.Matches(lines[i],@"\S+(?: \S+)*(?=\s{2,}|$)");
                bool alignedColumns=header.Count>=4 && header.Count<=5;
                if(!alignedColumns)header=Regex.Matches(lines[i],@"\S+");
                int[] columns=header.Cast<Match>().Select(m=>DisplayPosition(lines[i],m.Index)).ToArray();
                for(int j=i+2;j<lines.Length;j++) {
                    if(IsProgress(lines[j]))continue;
                    if(Regex.IsMatch(lines[j],@"^\s*-{8,}\s*$"))break;
                    var fields=columns.Length>=4 && columns.Length<=5 ? SplitColumns(lines[j],columns) : [];
                    if(alignedColumns && fields.Length>=4 && fields[0].Length>0 && fields[1].Length>0 &&
                        !fields[1].AsSpan().ContainsAny(" \t") && fields[2].Length>0 &&
                        Identifier(fields[3]) && !Identifier(fields[1])) {
                        result.Incomplete=true;continue;
                    }
                    if(fields.Length<4 || !Identifier(fields[1])) {
                        var m=Regex.Match(lines[j],@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*)\s+(\S+)\s+([A-Za-z0-9][A-Za-z0-9._-]*)(?:\s+(.+?))?\s*$");
                        if(m.Success) {
                            fields=new[]{m.Groups[1].Value.Trim(),m.Groups[2].Value.Trim(),m.Groups[3].Value.Trim(),m.Groups[4].Value.Trim(),m.Groups[5].Success?m.Groups[5].Value.Trim():""};
                        } else {
                            result.Incomplete=true;continue;
                        }
                    }
                    if(!Identifier(fields[1]) || !Identifier(fields[3])){result.Incomplete=true;continue;}
                    if(seen.Add(fields[1])) {
                        result.Pins.Add(new PinnedPackage {
                            Name=fields[0],
                            Id=fields[1],
                            Version=fields.Length>2?fields[2]:"",
                            Source=fields.Length>3?fields[3]:"",
                            PinType=fields.Length>4?fields[4]:""
                        });
                    }
                }
                break;
            }
            if(result.Pins.Count==0&&!Regex.IsMatch(content??"",
                @"(?i)No pins|Закрепления не настроены|Нет закреп|Keine Pins|No hay.*(?:pin|anclaj)|Aucune\s+\u00e9pingle|Aucun\s+pin|Nenhum\s+(?:pin|fixado)|N\u00e3o\s+h\u00e1\s+pins|Nejsou\s+nakonfigurov\u00e1ny|\u017d\u00e1dn\u00e9\s+(?:piny|p\u0159ipnut)|ピンは構成されていません|ピンがありません|未配置任何固定|没有固定"))
                result.Incomplete=true;
            result.Status=result.Incomplete?"Не удалось прочитать все закрепления.":result.Pins.Count==0?"Закреплённых пакетов нет.":"Закреплено пакетов: "+result.Pins.Count+".";
            return result;
        }

        internal static Task<PinListResult> ListPinnedAsync(CancellationToken token) {
            return Task.Run(()=>{
                var output=Execute(["pin","list","--disable-interactivity"],token,true);
                if(output.TimedOut||output.Truncated)return new PinListResult {Incomplete=true,Status="WinGet не ответил при чтении списка закреплений."};
                return ParsePinList(output.Output,output.ExitCode,output.Error);
            },token);
        }

        internal static Task<string> PinPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["pin","add","--id",id,"--exact","--blocking","--disable-interactivity"],token,true);
                if(output.TimedOut)return "Превышено время ожидания WinGet при закреплении пакета.";
                if(output.ExitCode==0)return null;
                if(IsPinUnsupportedOutput(output.Output,output.Error))
                    return "Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                return "Не удалось закрепить пакет (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
            },token);
        }

        internal static Task<string> UnpinPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["pin","remove","--id",id,"--exact","--disable-interactivity"],token,true);
                if(output.TimedOut)return "Превышено время ожидания WinGet при снятии закрепления.";
                if(output.ExitCode==0 || output.ExitCode==PinDoesNotExist)return null;
                if(IsPinUnsupportedOutput(output.Output,output.Error))
                    return "Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                return "Не удалось снять закрепление (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
            },token);
        }

        internal static PackageDetails ParseShowOutput(string id,string content,int code,string error=null) {
            var details=new PackageDetails {Id=id};
            if(code!=0) {
                details.Error="Не удалось получить сведения о пакете (код 0x"+code.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(error);
                return details;
            }
            string clean=Escape.Replace(content??"","").Trim();
            details.RawText=clean;
            details.Success=true;
            var lines=clean.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            bool inNotes=false;
            var notesLines=new List<string>();
            foreach(string raw in lines) {
                if(inNotes) {
                    if(raw.Length>0 && (raw[0]==' ' || raw[0]=='\t') && notesLines.Count<15) {
                        string line=raw.Trim();
                        if(line.Length>0)notesLines.Add(line);
                        continue;
                    }
                    inNotes=false;
                }
                int colon=raw.AsSpan().IndexOfAny(ColonChars);
                if(colon<=0)continue;
                string key=raw.Substring(0,colon).Trim().ToLowerInvariant();
                string val=raw.Substring(colon+1).Trim();
                if(key=="release notes" || key=="заметки о выпуске" || key=="примечания к выпуску" || key=="versionshinweise" || key=="notas de la versión" || key=="notes de publication" || key=="リリース ノート" || key=="发行说明") {
                    inNotes=true;
                    if(val.Length>0)notesLines.Add(val);
                    continue;
                }
                if(String.IsNullOrEmpty(val))continue;
                if((key=="publisher" || key=="издатель" || key=="herausgeber" || key=="éditeur" || key=="editor" || key=="vydavatel" || key=="発行元" || key=="发布者") && String.IsNullOrEmpty(details.Publisher))details.Publisher=val;
                else if((key=="version" || key=="версия" || key=="versión" || key=="versão" || key=="verze" || key=="バージョン" || key=="版本") && String.IsNullOrEmpty(details.Version))details.Version=val;
                else if((key=="homepage" || key=="домашняя страница" || key=="publisher url" || key=="url издателя" || key=="startseite" || key=="page d'accueil" || key=="página principal" || key=="domovská stránka" || key=="ホームページ" || key=="主页") && String.IsNullOrEmpty(details.Homepage))details.Homepage=val;
                else if((key=="license" || key=="лицензия" || key=="lizenz" || key=="licence" || key=="licencia" || key=="licença" || key=="ライセンス" || key=="许可证") && String.IsNullOrEmpty(details.License))details.License=val;
                else if((key=="release notes url" || key=="url заметок о выпуске" || key=="url примечаний к выпуску") && String.IsNullOrEmpty(details.ReleaseNotesUrl))details.ReleaseNotesUrl=val;
                else if((key=="description" || key=="описание" || key=="beschreibung" || key=="descripción" || key=="descrição" || key=="popis" || key=="説明" || key=="说明") && String.IsNullOrEmpty(details.Description))details.Description=val;
            }
            if(notesLines.Count>0) {
                string joined=String.Join("\n",notesLines);
                details.ReleaseNotes=joined.Length>1500?joined[..1500]+"…":joined;
            }
            return details;
        }

        internal static Task<PackageDetails> ShowPackageAsync(string id,CancellationToken token) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["show","--id",id,"--exact","--disable-interactivity","--accept-source-agreements"],token,true);
                if(output.TimedOut)return new PackageDetails {Id=id,Error="WinGet не ответил за две минуты."};
                return ParseShowOutput(id,output.Output,output.ExitCode,output.Error);
            },token);
        }

        internal static Task<(bool Success,string Status,string Reason,bool Retryable,string Detail)> InstallPackageAsync(
            string id,CancellationToken token,Action<UpdateLiveProgress> onLive=null) {
            if(!Identifier(id))throw new ArgumentException("Некорректный идентификатор пакета WinGet.");
            return Task.Run(()=>{
                var output=Execute(["install","--id",id,"--exact","--source","winget","--accept-package-agreements","--accept-source-agreements","--disable-interactivity"],token,false,onLive);
                if(output.TimedOut)return (false,"TimedOut","timedOut",true,(string)null);
                if(output.ExitCode==0)return (true,"Completed","ok",false,(string)null);
                if(output.ExitCode is RebootRequiredToFinish or ErrorSuccessRebootRequired)
                    return (true,"RebootRequired","rebootRequired",false,(string)null);
                string combined=(output.Error??"")+"\n"+(output.Output??"");
                string reason=ClassifyFailure(output.ExitCode,combined,out bool retryable);
                string detail=string.IsNullOrWhiteSpace(output.Error)?null:SanitizeDetail(output.Error);
                return (false,"Failed",reason,retryable,detail);
            },token);
        }

        static string ClassifyFailure(int code,string text,out bool retryable) {
            string low=(text??"").ToLowerInvariant();
            if(code==unchecked((int)0x8A150044)||low.Contains("hash")) { retryable=false; return "hashMismatch"; }
            if(low.Contains("network")||low.Contains("internet")||low.Contains("0x80072")) { retryable=true; return "network"; }
            if(low.Contains("running")||low.Contains("in use")) { retryable=true; return "appRunning"; }
            if(low.Contains("admin")||low.Contains("elevation")||code==1223) { retryable=false; return "adminRequired"; }
            retryable=true;
            return "failed";
        }

        static string SanitizeDetail(string raw) {
            string clean=SupportDiagnostics.DisplayLine(raw).Trim();
            clean=Regex.Replace(clean,@"[A-Za-z]:\\[^\r\n\s""]+","[path]");
            return clean.Length>200?clean[..200]+"…":clean;
        }

        internal static Task<string> ExportPackagesAsync(string outputPath,CancellationToken token,bool includeVersions=false) {
            if(String.IsNullOrWhiteSpace(outputPath) || !FileGuard.IsAbsoluteDrivePath(outputPath))
                throw new ArgumentException("Ожидался локальный путь к JSON-файлу экспорта.");
            string fullPath=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(outputPath));
            if(!String.Equals(Path.GetExtension(fullPath),".json",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Ожидался файл с расширением .json.");
            if(fullPath.Contains('"',StringComparison.Ordinal) || fullPath.Contains('\r',StringComparison.Ordinal) || fullPath.Contains('\n',StringComparison.Ordinal))
                throw new ArgumentException("Недопустимые символы в пути экспорта.");
            return Task.Run(()=>{
                string parent=Path.GetDirectoryName(fullPath);
                if(String.IsNullOrEmpty(parent))throw new IOException("Некорректная папка для экспорта.");
                using(FileGuard.HoldDirectory(parent,reportPathErrors:true)) {
                    if(FileGuard.PathExists(fullPath))
                        throw new IOException("Файл назначения уже существует.");
                }
                string staging=Path.Combine(Path.GetTempPath(),"cs-winget-"+Guid.NewGuid().ToString("N")+".json");
                try {
                    string[] arguments=includeVersions
                        ?["export","-o",staging,"--accept-source-agreements","--disable-interactivity","--include-versions"]
                        :["export","-o",staging,"--accept-source-agreements","--disable-interactivity"];
                    var output=Execute(arguments,token,true);
                    if(output.TimedOut)return "Превышено время ожидания при экспорте списка ПО.";
                    if(output.ExitCode!=0)return "Не удалось экспортировать список ПО (код 0x"+output.ExitCode.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(output.Error);
                    using(var input=FileGuard.OpenRegularRead(staging))
                        FileGuard.WriteNewExport(fullPath,".json",stream=>input.Stream.CopyTo(stream));
                    return null;
                } finally {
                    if(FileGuard.PathExists(staging))try {FileGuard.RemoveFileSafe(staging);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception) { Debug.WriteLine(ex.GetType().Name); }
                }
            },token);
        }

        const int HistoryLimitBytes=524288;
        const int DefaultMaxHistoryEntries=200;
        static readonly Encoding Utf8NoBom=new UTF8Encoding(false,true);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern int MultiByteToWideChar(uint codePage,uint flags,byte[] bytes,int byteCount,char[] chars,int charCount);

        internal static string DecodeConsoleBytes(byte[] bytes,uint oemCodePage=866,uint ansiCodePage=1251) {
            if(bytes==null || bytes.Length==0)return "";
            try { return Utf8NoBom.GetString(bytes).TrimStart('\uFEFF'); }
            catch(DecoderFallbackException) { }
            foreach(uint cp in new[]{oemCodePage,ansiCodePage}) {
                int len=MultiByteToWideChar(cp,0x00000008,bytes,bytes.Length,null,0);
                if(len>0) {
                    var buf=new char[len];
                    if(MultiByteToWideChar(cp,0x00000008,bytes,bytes.Length,buf,len)==len)
                        return new string(buf);
                }
            }
            return Encoding.UTF8.GetString(bytes);
        }

        internal static string HistoryFilePath(string localAppData=null) {
            return Path.Combine(AppSettings.AppDataDirectory(localAppData),"logs","winget-history.json");
        }

        internal static WinGetHistoryEntry[] ReadHistory(string localAppData=null) {
            string path=HistoryFilePath(localAppData);
            string dir=Path.GetDirectoryName(path);
            if(String.IsNullOrEmpty(dir) || !Directory.Exists(dir))return [];
            try {
                using(FileGuard.LockSettings(dir)) {
                    if(!Directory.Exists(dir))return [];
                    FileGuard.ValidateSettingsDirectory(dir);
                    using(var existing=AppSettings.OpenExisting(path,false)) {
                        if(existing==null)return [];
                        FileGuard.ValidateSettingsFile(existing);
                        if(existing.Stream.Length<=0 || existing.Stream.Length>HistoryLimitBytes)return [];
                        string text;
                        using(var reader=new StreamReader(existing.Stream,Utf8NoBom,false)) {
                            text=reader.ReadToEnd().TrimStart('\uFEFF');
                        }
                        if(String.IsNullOrWhiteSpace(text))return [];
                        var serializer=new LegacyJson {MaxJsonLength=HistoryLimitBytes};
                        var file=serializer.Deserialize<WinGetHistoryFile>(text);
                        if(file==null || file.Version!=1 || file.Entries==null)return [];
                        return file.Entries.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)).ToArray();
                    }
                }
            } catch(Exception error) {
                var root=error.GetBaseException();
                if(!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
                    error is ArgumentException || error is InvalidOperationException ||
                    root is FormatException || root is OverflowException))throw;
                Trace.TraceWarning("WinGet history read fallback: {0}",error.Message);
                return [];
            }
        }

        internal static void AppendHistory(IEnumerable<WinGetHistoryEntry> added,string localAppData=null,int maxEntries=DefaultMaxHistoryEntries) {
            if(added==null)return;
            var batch=added.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)).ToList();
            if(batch.Count==0)return;
            int limit=Math.Max(1,maxEntries);
            string path=HistoryFilePath(localAppData);
            string logsDir=Path.GetDirectoryName(path);
            string appDir=Path.GetDirectoryName(logsDir);
            string localRoot=Path.GetDirectoryName(appDir);

            using(FileGuard.LockSettings(logsDir)) {
                if(!String.IsNullOrEmpty(localRoot) && Directory.Exists(localRoot)) {
                    using(FileGuard.HoldDirectory(localRoot,reportPathErrors:true)) {
                        FileGuard.CreateSettingsDirectory(appDir);
                        FileGuard.ValidateSettingsDirectory(appDir);
                        using(FileGuard.HoldDirectory(appDir,reportPathErrors:true)) {
                            FileGuard.CreateSettingsDirectory(logsDir);
                            FileGuard.ValidateSettingsDirectory(logsDir);
                        }
                    }
                } else {
                    FileGuard.CreateSettingsDirectory(logsDir);
                    FileGuard.ValidateSettingsDirectory(logsDir);
                }

                var current=new List<WinGetHistoryEntry>();
                FileGuard.VerifiedRead existing=null;
                try {
                    existing=AppSettings.OpenExisting(path,true);
                    if(existing!=null) {
                        FileGuard.ValidateSettingsFile(existing);
                        if(existing.Stream.Length>0 && existing.Stream.Length<=HistoryLimitBytes) {
                            try {
                                using(var reader=new StreamReader(existing.Stream,Utf8NoBom,false,4096,true)) {
                                    string text=reader.ReadToEnd().TrimStart('\uFEFF');
                                    if(!String.IsNullOrWhiteSpace(text)) {
                                        var serializer=new LegacyJson {MaxJsonLength=HistoryLimitBytes};
                                        var parsed=serializer.Deserialize<WinGetHistoryFile>(text);
                                        if(parsed!=null && parsed.Version==1 && parsed.Entries!=null) {
                                            current.AddRange(parsed.Entries.Where(x=>x!=null && !String.IsNullOrWhiteSpace(x.Id)));
                                        }
                                    }
                                }
                            } catch(Exception error) {
                                var root=error.GetBaseException();
                                if(!(error is ArgumentException || error is InvalidOperationException ||
                                    root is FormatException || root is OverflowException))throw;
                                Trace.TraceWarning("Corrupt winget-history.json overwritten: {0}",error.Message);
                            }
                        }
                    }

                    current.AddRange(batch);
                    if(current.Count>limit) {
                        current=current.Skip(current.Count-limit).ToList();
                    }
                    var payload=new WinGetHistoryFile {Version=1,Entries=current.ToArray()};
                    string json=LegacyJson.Serialize(payload);
                    using(FileGuard.HoldDirectory(logsDir,reportPathErrors:true)) {
                        string temp=Path.Combine(logsDir,"winget-history."+Guid.NewGuid().ToString("N")+".tmp");
                        try {
                            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            using(var writer=new StreamWriter(stream,Utf8NoBom,4096,true)) {
                                writer.Write(json);
                                writer.Flush();
                                stream.Flush(true);
                            }
                            FileGuard.PublishSettingsFile(temp,path,existing);
                        } finally {
                            if(File.Exists(temp)) {
                                try {FileGuard.RemoveFileSafe(temp);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception) { Debug.WriteLine(ex.GetType().Name); }
                            }
                        }
                    }
                } finally {
                    if(existing!=null)existing.Dispose();
                }
            }
        }
        static WinGetOutput Execute(string[] arguments,CancellationToken token,bool preview,Action<UpdateLiveProgress> onLive=null) {
            var path=PathToExe;
            if(path==null)throw new InvalidOperationException("WinGet недоступен. Откройте App Installer или включите псевдоним winget.exe.");
            Action<string> onLine=onLive==null?null:line=>{
                var parsed=ParseLiveProgressLine(line);
                if(parsed!=null)onLive(parsed);
            };
            return Capture(StartInfo(path,arguments),preview?TimeSpan.FromMinutes(2):TimeSpan.FromMinutes(15),token,mutating:!preview,onLine:onLine);
        }
        internal static ProcessStartInfo StartInfo(string path,string[] arguments) {
            var info=new ProcessStartInfo(path){UseShellExecute=false};
            foreach(string argument in arguments)info.ArgumentList.Add(argument);
            return info;
        }
        internal static WinGetOutput Capture(ProcessStartInfo info,TimeSpan timeout,CancellationToken cancel,bool mutating=false,Encoding encoding=null,Action<string> onLine=null) {
            cancel.ThrowIfCancellationRequested();
            info.UseShellExecute=false;
            info.CreateNoWindow=true;
            info.RedirectStandardOutput=true;
            info.RedirectStandardError=true;
            info.StandardOutputEncoding=encoding??Encoding.UTF8;
            info.StandardErrorEncoding=encoding??Encoding.UTF8;
            var process=new Process{StartInfo=info};
            bool detach=false;
            try {
                if(!process.Start())throw new InvalidOperationException("WinGet не запустился.");
                using var job=mutating?null:ChildProcessJob.Attach(process);
                var stdout=process.StandardOutput;
                var stderr=process.StandardError;
                var output=new CapturedStream();
                var errors=new CapturedStream();
                var drain=Task.WhenAll(output.Drain(stdout,onLine),errors.Drain(stderr,onLine));
                try {
                    var watch=Stopwatch.StartNew();
                    while(!process.WaitForExit(150)) {
                        cancel.ThrowIfCancellationRequested();
                        if(watch.Elapsed>=timeout)return new WinGetOutput{TimedOut=true};
                    }
                    if(!drain.Wait(2000))output.Incomplete();
                    bool truncated, errorTruncated;
                    string text=output.Snapshot(out truncated);
                    string detail=errors.Snapshot(out errorTruncated);
                    return new WinGetOutput{ExitCode=process.ExitCode,Output=text,Error=detail,Truncated=truncated || errorTruncated};
                } finally {
                    if(mutating && !process.HasExited) {
                        // Keep draining mutating child pipes until exit to prevent ERROR_BROKEN_PIPE.
                        detach=true;
                        _ = drain.ContinueWith(_=>{
                            try { process.WaitForExit(); }
                            catch(Exception ex) when(ex is InvalidOperationException or Win32Exception) { Trace.TraceInformation(ex.Message); }
                            finally { stdout.Dispose(); stderr.Dispose(); process.Dispose(); }
                        },TaskScheduler.Default);
                    } else {
                        if(!mutating && !process.HasExited) {
                            try {process.Kill(true);process.WaitForExit(3000);}
                            catch(InvalidOperationException error) {
                                Trace.TraceWarning(error.Message);
                            } catch(Win32Exception error) {
                                Trace.TraceInformation(error.Message);
                            }
                        }
                        stdout.Dispose();
                        stderr.Dispose();
                    }
                }
            } finally {
                if(!detach)process.Dispose();
            }
        }
        sealed class CapturedStream {
            const int Limit=524288;
            readonly StringBuilder text=new StringBuilder();
            bool truncated;
            internal void Incomplete() {lock(text)truncated=true;}
            internal string Snapshot(out bool partial) {
                lock(text) {
                    partial=truncated;
                    return text.ToString();
                }
            }
            internal async Task Drain(StreamReader stream,Action<string> onLine=null) {
                var chunk=new char[4096];
                var pending=onLine!=null?new StringBuilder(256):null;
                try {
                    int count;
                    while((count=await stream.ReadAsync(chunk,0,chunk.Length).ConfigureAwait(false))>0) {
                        lock(text) {
                            int room=Limit-text.Length;
                            if(count>room)truncated=true;
                            if(room>0)text.Append(chunk,0,Math.Min(room,count));
                        }
                        if(pending!=null) {
                            for(int i=0;i<count;i++) {
                                char c=chunk[i];
                                if(c is '\r' or '\n') {
                                    if(pending.Length>0) {
                                        string line=pending.ToString();
                                        pending.Clear();
                                        try { onLine(line); } catch(Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                                    }
                                } else if(pending.Length<512) {
                                    pending.Append(c);
                                }
                            }
                        }
                    }
                    if(pending is {Length:>0}) {
                        try { onLine(pending.ToString()); } catch(Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                        pending.Clear();
                    }
                } catch(IOException) {Incomplete();}
                catch(ObjectDisposedException) {Incomplete();}
            }
        }
    }
}
