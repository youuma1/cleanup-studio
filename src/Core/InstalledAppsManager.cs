using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CleanupStudio {
    internal sealed class InstalledAppEntry {
        public string DisplayName {get;set;}
        public string Publisher {get;set;}
        public string DisplayVersion {get;set;}
        public string InstallDate {get;set;}
        public long EstimatedSizeBytes {get;set;}
        public string InstallLocation {get;set;}
        public string UninstallString {get;set;}
        public string QuietUninstallString {get;set;}
        public string Scope {get;set;}
        public string RegistryKeyName {get;set;}

        internal DateTime? InstallDateParsed {
            get {
                DateTime dt;
                if(!String.IsNullOrEmpty(InstallDate) && InstallDate.Length==8 &&
                    DateTime.TryParseExact(InstallDate,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out dt))
                    return dt;
                return null;
            }
        }

        internal string InstallDateFormatted {
            get {
                var parsed=InstallDateParsed;
                if(parsed.HasValue)return parsed.Value.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture);
                return String.IsNullOrWhiteSpace(InstallDate)?"":InstallDate.Trim();
            }
        }
    }

    internal sealed class ParsedUninstallCommand {
        internal string FileName;
        internal string Arguments;
    }

    internal sealed class UninstallLaunchResult {
        internal bool Started;
        internal bool Completed;
        internal bool WaitCancelled;
        internal int ExitCode;
        internal string Error;
    }

    internal static class InstalledAppsManager {
        const string UninstallSubKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        static readonly Regex KbKeyPattern=new Regex(@"^KB\d{5,}$",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ExecutableSplitPattern=new Regex(@"^(.+?\.(?:exe|msi|msc))(?:\s+(.*))?$",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly System.Buffers.SearchValues<char> ForbiddenFileSearch=System.Buffers.SearchValues.Create(['|','&','>','<',';','\r','\n','\0','*','?']);
        static readonly HashSet<string> BlockedShellInterpreters=new(StringComparer.OrdinalIgnoreCase){
            "cmd","cmd.exe","powershell","powershell.exe","pwsh","pwsh.exe",
            "wscript","wscript.exe","cscript","cscript.exe","mshta","mshta.exe"
        };

        internal static InstalledAppEntry[] LoadAll(CancellationToken token) {
            var map=new Dictionary<string,InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);
            var queries=new List<Tuple<RegistryHive,RegistryView,string>>();
            if(Environment.Is64BitOperatingSystem) {
                queries.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Registry64,"HKLM 64"));
                queries.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Registry32,"HKLM 32"));
                queries.Add(Tuple.Create(RegistryHive.CurrentUser,RegistryView.Registry64,"HKCU"));
            } else {
                queries.Add(Tuple.Create(RegistryHive.LocalMachine,RegistryView.Registry32,"HKLM 32"));
                queries.Add(Tuple.Create(RegistryHive.CurrentUser,RegistryView.Registry32,"HKCU"));
            }

            foreach(var query in queries) {
                token.ThrowIfCancellationRequested();
                ReadUninstallHive(query.Item1,query.Item2,query.Item3,map,token);
            }

            return map.Values
                .OrderBy(a=>a.DisplayName,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a=>a.DisplayVersion??"",StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        static void ReadUninstallHive(RegistryHive hive,RegistryView view,string scope,
            Dictionary<string,InstalledAppEntry> map,CancellationToken token) {
            try {
                using(var baseKey=RegistryKey.OpenBaseKey(hive,view))
                using(var key=baseKey.OpenSubKey(UninstallSubKey)) {
                    if(key==null)return;
                    foreach(string subName in key.GetSubKeyNames()) {
                        token.ThrowIfCancellationRequested();
                        try {
                            using(var product=key.OpenSubKey(subName)) {
                                if(product==null)continue;
                                var entry=ReadEntry(product,subName,scope);
                                if(entry==null)continue;
                                string dedupKey=BuildDedupKey(entry);
                                InstalledAppEntry existing;
                                if(!map.TryGetValue(dedupKey,out existing) || EntryScore(entry)>EntryScore(existing)) {
                                    map[dedupKey]=entry;
                                }
                            }
                        } catch(SecurityException error) {
                            Trace.TraceWarning("Недоступный ключ Uninstall {0}: {1}",subName,error.Message);
                        } catch(UnauthorizedAccessException error) {
                            Trace.TraceWarning("Недоступный ключ Uninstall {0}: {1}",subName,error.Message);
                        }
                    }
                }
            } catch(SecurityException error) {
                Trace.TraceWarning("Недоступный раздел Uninstall {0}/{1}: {2}",hive,view,error.Message);
            } catch(UnauthorizedAccessException error) {
                Trace.TraceWarning("Недоступный раздел Uninstall {0}/{1}: {2}",hive,view,error.Message);
            }
        }

        static InstalledAppEntry ReadEntry(RegistryKey product,string subKeyName,string scope) {
            string displayName=ReadString(product,"DisplayName");
            if(String.IsNullOrWhiteSpace(displayName))return null;

            object sysComp=product.GetValue("SystemComponent");
            if(sysComp is int && (int)sysComp==1)return null;

            string parentKey=ReadString(product,"ParentKeyName");
            string parentDisplay=ReadString(product,"ParentDisplayName");
            if(!String.IsNullOrWhiteSpace(parentKey) || !String.IsNullOrWhiteSpace(parentDisplay))return null;

            string releaseType=ReadString(product,"ReleaseType");
            if(!String.IsNullOrWhiteSpace(releaseType) &&
                (releaseType.Contains("Update",StringComparison.OrdinalIgnoreCase) ||
                 releaseType.Contains("Hotfix",StringComparison.OrdinalIgnoreCase) ||
                 releaseType.Contains("Security",StringComparison.OrdinalIgnoreCase)))
                return null;

            if(KbKeyPattern.IsMatch(subKeyName))return null;

            string uninstall=ReadString(product,"UninstallString");
            string quietUninstall=ReadString(product,"QuietUninstallString");
            if(String.IsNullOrWhiteSpace(uninstall) && String.IsNullOrWhiteSpace(quietUninstall))return null;

            long sizeBytes=0;
            object estSize=product.GetValue("EstimatedSize");
            if(estSize is int) {
                int kb=(int)estSize;
                if(kb>0)sizeBytes=(long)kb*1024L;
            } else if(estSize is long) {
                long kb=(long)estSize;
                if(kb>0)sizeBytes=kb>long.MaxValue/1024L?long.MaxValue:kb*1024L;
            } else if(estSize is string) {
                long kb;
                if(Int64.TryParse((string)estSize,NumberStyles.Integer,CultureInfo.InvariantCulture,out kb) && kb>0)
                    sizeBytes=kb>long.MaxValue/1024L?long.MaxValue:kb*1024L;
            }

            string installLoc=LeftoverScanner.InstallPath(ReadString(product,"InstallLocation"))??"";
            return new InstalledAppEntry {
                DisplayName=displayName.Trim(),
                Publisher=ReadString(product,"Publisher").Trim(),
                DisplayVersion=ReadString(product,"DisplayVersion").Trim(),
                InstallDate=ReadString(product,"InstallDate").Trim(),
                EstimatedSizeBytes=sizeBytes,
                InstallLocation=installLoc,
                UninstallString=uninstall.Trim(),
                QuietUninstallString=quietUninstall.Trim(),
                Scope=scope,
                RegistryKeyName=subKeyName
            };
        }

        internal static (bool MissingLocation,bool BrokenUninstall) AuditEntryHealth(
            InstalledAppEntry entry,
            Func<string,bool> dirExists=null,
            Func<string,bool> fileExists=null) {
            if(entry==null)return (false,false);
            dirExists??=Directory.Exists;
            fileExists??=File.Exists;
            bool missingLoc=!string.IsNullOrWhiteSpace(entry.InstallLocation)&&
                FileGuard.IsAbsoluteDrivePath(entry.InstallLocation)&&
                !dirExists(entry.InstallLocation);
            bool brokenUninst=false;
            string rawUninst=!string.IsNullOrWhiteSpace(entry.UninstallString)?entry.UninstallString:entry.QuietUninstallString;
            if(!string.IsNullOrWhiteSpace(rawUninst)) {
                string trimmed=rawUninst.Trim();
                // Never flag MSIExec, rundll32, Store/AppX or shell wrappers as broken uninstallers.
                bool isSystemInstaller=
                    trimmed.Contains("msiexec",StringComparison.OrdinalIgnoreCase)||
                    trimmed.Contains("rundll32",StringComparison.OrdinalIgnoreCase)||
                    trimmed.StartsWith("ms-settings:",StringComparison.OrdinalIgnoreCase);
                if(!isSystemInstaller&&LeftoverScanner.TryExtractCommandExecutable(trimmed,out var exePath)) {
                    brokenUninst=!fileExists(exePath);
                }
            }
            return (missingLoc,brokenUninst);
        }

        static string ReadString(RegistryKey key,string name) {
            object val=key.GetValue(name);
            return val as string ?? "";
        }

        static string BuildDedupKey(InstalledAppEntry entry) {
            return (entry.DisplayName??"").Trim()+"|"+
                (entry.DisplayVersion??"").Trim()+"|"+
                (entry.Publisher??"").Trim()+"|"+
                (entry.Scope??"");
        }

        static int EntryScore(InstalledAppEntry entry) {
            int score=0;
            if(!String.IsNullOrEmpty(entry.InstallLocation))score+=4;
            if(entry.EstimatedSizeBytes>0)score+=2;
            if(!String.IsNullOrEmpty(entry.QuietUninstallString))score+=1;
            if(!String.IsNullOrEmpty(entry.InstallDate))score+=1;
            return score;
        }

        internal static ParsedUninstallCommand ParseUninstallCommand(string raw) {
            if(String.IsNullOrWhiteSpace(raw))return null;
            string text=raw.Trim();
            for(int i=0;i<text.Length;i++) {
                if(text[i]<' ')return null;
            }

            string fileName;
            string arguments="";

            if(text[0]=='"') {
                int closeQuote=text.IndexOf('"',1);
                if(closeQuote<=1)return null;
                fileName=text.Substring(1,closeQuote-1).Trim();
                if(closeQuote+1<text.Length)arguments=text.Substring(closeQuote+1).Trim();
            } else {
                // Reject stray unmatched quote before splitting
                int firstQuote=text.IndexOf('"');
                int firstSpace=text.IndexOf(' ');
                if(firstQuote>=0 && (firstSpace<0 || firstQuote<firstSpace))return null;

                var exeMatch=ExecutableSplitPattern.Match(text);
                if(exeMatch.Success) {
                    fileName=exeMatch.Groups[1].Value.Trim();
                    arguments=exeMatch.Groups[2].Success?exeMatch.Groups[2].Value.Trim():"";
                } else if(firstSpace>0) {
                    fileName=text.Substring(0,firstSpace).Trim();
                    arguments=text.Substring(firstSpace+1).Trim();
                } else {
                    fileName=text;
                    arguments="";
                }
            }

            if(String.IsNullOrWhiteSpace(fileName))return null;
            if(fileName.Contains('%',StringComparison.Ordinal)) {
                fileName=Environment.ExpandEnvironmentVariables(fileName).Trim();
            }
            if(String.IsNullOrWhiteSpace(fileName))return null;
            if(fileName.AsSpan().ContainsAny(ForbiddenFileSearch))return null;
            if(fileName.IndexOfAny(Path.GetInvalidPathChars())>=0)return null;

            string baseName=Path.GetFileName(fileName);
            if(String.IsNullOrWhiteSpace(baseName))return null;
            // Disallow shell/script wrappers for safety
            if(BlockedShellInterpreters.Contains(baseName))
                return null;

            if(String.Equals(baseName,"msiexec",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(baseName,"msiexec.exe",StringComparison.OrdinalIgnoreCase)) {
                return new ParsedUninstallCommand {
                    FileName="msiexec.exe",
                    Arguments=arguments
                };
            }

            return new ParsedUninstallCommand {
                FileName=fileName,
                Arguments=arguments
            };
        }

        internal static bool IsBlockedShellUninstall(string raw) {
            if(String.IsNullOrWhiteSpace(raw))return false;
            string text=raw.Trim();
            string fileName;
            if(text[0]=='"') {
                int closeQuote=text.IndexOf('"',1);
                if(closeQuote<=1)return false;
                fileName=text.Substring(1,closeQuote-1).Trim();
            } else {
                var exeMatch=ExecutableSplitPattern.Match(text);
                if(exeMatch.Success)fileName=exeMatch.Groups[1].Value.Trim();
                else {
                    int space=text.IndexOf(' ');
                    fileName=space>0?text.Substring(0,space).Trim():text;
                }
            }
            if(fileName.Contains('%',StringComparison.Ordinal))fileName=Environment.ExpandEnvironmentVariables(fileName).Trim();
            string baseName=Path.GetFileName(fileName);
            return !String.IsNullOrEmpty(baseName) && BlockedShellInterpreters.Contains(baseName);
        }

        internal static bool CanLaunchUninstall(InstalledAppEntry app,out string blockReason) {
            blockReason=null;
            if(app==null || String.IsNullOrWhiteSpace(app.UninstallString)) {
                blockReason="empty";
                return false;
            }
            if(IsBlockedShellUninstall(app.UninstallString)) {
                blockReason="shell-wrapper";
                return false;
            }
            var parsed=ParseUninstallCommand(app.UninstallString);
            if(parsed==null) {
                blockReason="invalid";
                return false;
            }
            string exe=parsed.FileName;
            if(String.Equals(exe,"msiexec.exe",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(exe,"rundll32.exe",StringComparison.OrdinalIgnoreCase) ||
               String.Equals(exe,"rundll32",StringComparison.OrdinalIgnoreCase))
                return true;
            if(!FileGuard.IsAbsoluteDrivePath(exe) || !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) {
                blockReason="invalid";
                return false;
            }
            return true;
        }

        internal static Task<UninstallLaunchResult> LaunchUninstall(InstalledAppEntry app,CancellationToken ct) {
            return Task.Run(()=>{
                if(app==null)return new UninstallLaunchResult {Error="Программа не выбрана."};
                string raw=!String.IsNullOrWhiteSpace(app.UninstallString)?app.UninstallString:app.QuietUninstallString;
                var parsed=ParseUninstallCommand(raw);
                if(parsed==null) {
                    return new UninstallLaunchResult {
                        Error="Не удалось безопасно разобрать команду удаления программы."
                    };
                }

                string executable=parsed.FileName;
                if(String.Equals(executable,"msiexec.exe",StringComparison.OrdinalIgnoreCase)) {
                    executable=Path.Combine(Environment.SystemDirectory,"msiexec.exe");
                } else if(String.Equals(executable,"rundll32.exe",StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(executable,"rundll32",StringComparison.OrdinalIgnoreCase)) {
                    executable=Path.Combine(Environment.SystemDirectory,"rundll32.exe");
                } else if(FileGuard.IsAbsoluteDrivePath(executable)) {
                    if(!FileGuard.PathExists(executable)) {
                        return new UninstallLaunchResult {
                            Error="Файл деинсталлятора не найден: "+executable
                        };
                    }
                    try {
                        var attrs=File.GetAttributes(FileGuard.NativePath(FileGuard.NormalizePath(executable)));
                        if(attrs.HasFlag(FileAttributes.Directory) || attrs.HasFlag(FileAttributes.ReparsePoint) || FileGuard.IsCloud((uint)attrs)) {
                            return new UninstallLaunchResult {Error="Unsupported executable"};
                        }
                    } catch(Exception) {
                        return new UninstallLaunchResult {Error="Unsupported executable"};
                    }
                }

                if(!FileGuard.IsAbsoluteDrivePath(executable)||!executable.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
                    BlockedShellInterpreters.Contains(Path.GetFileName(executable)))
                    return new UninstallLaunchResult {Error="Unsupported executable"};
                try {
                    ct.ThrowIfCancellationRequested();
                    var info=new ProcessStartInfo(executable,parsed.Arguments??"") {
                        UseShellExecute=true
                    };
                    using(var process=Process.Start(info)) {
                        if(process==null) {
                            return new UninstallLaunchResult {
                                Error="Деинсталлятор не запустился."
                            };
                        }
                        while(!process.WaitForExit(200)) {
                            if(ct.IsCancellationRequested) {
                                return new UninstallLaunchResult {
                                    Started=true,
                                    Completed=false,
                                    WaitCancelled=true
                                };
                            }
                        }
                        return new UninstallLaunchResult {
                            Started=true,
                            Completed=true,
                            ExitCode=process.ExitCode
                        };
                    }
                } catch(OperationCanceledException) {
                    return new UninstallLaunchResult {
                        Started=false,
                        Completed=false,
                        WaitCancelled=true
                    };
                } catch(Win32Exception error) {
                    if(error.NativeErrorCode==1223) {
                        return new UninstallLaunchResult {
                            Started=false,
                            Completed=false,
                            WaitCancelled=true,
                            Error="Запуск деинсталлятора отменён пользователем (UAC)."
                        };
                    }
                    return new UninstallLaunchResult {
                        Error="Не удалось запустить деинсталлятор: "+error.Message
                    };
                } catch(Exception error) {
                    if(!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException))throw;
                    return new UninstallLaunchResult {
                        Error="Не удалось запустить деинсталлятор: "+error.Message
                    };
                }
            },ct);
        }

        internal sealed record AppFootprint(long TotalBytes,long InstallBytes,long AppDataBytes,int Files,bool Truncated);

        static readonly System.Text.Json.JsonSerializerOptions InventoryJson=new(){WriteIndented=true};

        static (long Bytes,int Files,bool Truncated) MeasureDirectoryBounded(string path,CancellationToken token,int maxFiles=15000) {
            if(string.IsNullOrWhiteSpace(path))return (0,0,false);
            string clean=FileGuard.StripExtendedPrefix(path.Trim().Trim('"')).TrimEnd('\\');
            if(clean.Length<=3 || !FileGuard.IsAbsoluteDrivePath(clean) || !Directory.Exists(FileGuard.NativePath(clean)) || !FileGuard.SafeDirectory(clean))
                return (0,0,false);
            string winDir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if(!string.IsNullOrEmpty(winDir) && ProtectedPaths.IsUnderRoot(clean,winDir))return (0,0,false);
            // Refuse measuring shared container roots (Program Files, AppData, UserProfile, Windows, drive roots) directly.
            string[] sharedRoots=new[]{
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                winDir
            };
            foreach(string root in sharedRoots) {
                if(!string.IsNullOrEmpty(root) && clean.Equals(root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                    return (0,0,false);
            }
            long bytes=0;
            int files=0;
            bool truncated=false;
            var totals=new ScanTotals();
            foreach(var item in FastScanner.Walk(clean,totals,token,false,false,DateTime.MinValue,false)) {
                token.ThrowIfCancellationRequested();
                if(item.Directory)continue;
                bytes+=item.Length;
                files++;
                if(files>=maxFiles){truncated=true;break;}
            }
            return (bytes,files,truncated);
        }

        internal static AppFootprint EstimateFootprint(InstalledAppEntry app,Func<string,bool> excluded,CancellationToken token,string[] extraAppDataRoots=null) {
            ArgumentNullException.ThrowIfNull(app);
            long installBytes=0,appDataBytes=0;
            int files=0;
            bool truncated=false;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(!string.IsNullOrWhiteSpace(app.InstallLocation)) {
                var r=MeasureDirectoryBounded(app.InstallLocation,token);
                installBytes=r.Bytes;files+=r.Files;truncated|=r.Truncated;
                seen.Add(FileGuard.StripExtendedPrefix(app.InstallLocation.Trim().Trim('"')).TrimEnd('\\'));
            }
            if(extraAppDataRoots!=null) {
                foreach(string dir in extraAppDataRoots) {
                    token.ThrowIfCancellationRequested();
                    if(string.IsNullOrWhiteSpace(dir))continue;
                    string key=FileGuard.StripExtendedPrefix(dir.Trim().Trim('"')).TrimEnd('\\');
                    if(!seen.Add(key))continue;
                    var r=MeasureDirectoryBounded(key,token,5000);
                    appDataBytes+=r.Bytes;files+=r.Files;truncated|=r.Truncated;
                }
            } else {
                var found=LeftoverScanner.ScanForRemovedApp(app,excluded??(_=>false),token).Candidates;
                foreach(var c in found) {
                    token.ThrowIfCancellationRequested();
                    string key=FileGuard.StripExtendedPrefix(c.Path).TrimEnd('\\');
                    if(!seen.Add(key))continue;
                    appDataBytes+=Math.Max(0,c.SizeBytes);
                    files+=Math.Max(0,c.FileCount);
                    truncated|=c.SizeTruncated;
                }
            }
            return new AppFootprint(installBytes+appDataBytes,installBytes,appDataBytes,files,truncated);
        }

        static string CsvCell(string raw) => SupportDiagnostics.CsvCell(raw);

        internal static string FormatInventory(InstalledAppEntry[] apps,string format) {
            apps??=[];
            string fmt=(format??"json").Trim().TrimStart('.').ToLowerInvariant();
            if(fmt=="csv") {
                var sb=new System.Text.StringBuilder();
                sb.AppendLine("Name,Publisher,Version,Scope,InstallDate,EstimatedBytes");
                foreach(var a in apps) {
                    sb.Append(CsvCell(a.DisplayName)).Append(',')
                      .Append(CsvCell(a.Publisher)).Append(',')
                      .Append(CsvCell(a.DisplayVersion)).Append(',')
                      .Append(CsvCell(a.Scope)).Append(',')
                      .Append(CsvCell(a.InstallDateFormatted)).Append(',')
                      .Append(Math.Max(0,a.EstimatedSizeBytes)).AppendLine();
                }
                return sb.ToString();
            }
            if(fmt=="html") {
                static string H(string s)=>System.Net.WebUtility.HtmlEncode(SupportDiagnostics.DisplayLine(s));
                var sb=new System.Text.StringBuilder();
                sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
                sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">");
                sb.Append("<title>Cleanup Studio — Installed Software Inventory</title>");
                sb.Append("<style>body{font:13px/1.45 system-ui,-apple-system,Segoe UI,sans-serif;margin:24px;color:#142029;background:#fff}");
                sb.Append("h1{font-size:18px;margin:0 0 6px}small{color:#5a6b77}table{width:100%;border-collapse:collapse;margin-top:14px}");
                sb.Append("th,td{padding:7px 10px;border-bottom:1px solid #d9e2e8;text-align:left;vertical-align:top}th{background:#f3f7f9;font-weight:600}");
                sb.Append("td.num,th.num{text-align:right;font-variant-numeric:tabular-nums}@media print{body{margin:10mm}}</style></head><body>");
                sb.Append("<h1>Cleanup Studio — Installed Software Inventory</h1><small>").Append(apps.Length).Append(" apps · ")
                  .Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'",CultureInfo.InvariantCulture)).Append("</small>");
                sb.Append("<table><thead><tr><th>Name</th><th>Publisher</th><th>Version</th><th>Scope</th><th>Installed</th><th class=\"num\">Size</th></tr></thead><tbody>");
                foreach(var a in apps) {
                    sb.Append("<tr><td>").Append(H(a.DisplayName)).Append("</td><td>").Append(H(a.Publisher))
                      .Append("</td><td>").Append(H(a.DisplayVersion)).Append("</td><td>").Append(H(a.Scope))
                      .Append("</td><td>").Append(H(a.InstallDateFormatted)).Append("</td><td class=\"num\">")
                      .Append(a.EstimatedSizeBytes>0?H(Engine.Size(a.EstimatedSizeBytes)):"—").Append("</td></tr>");
                }
                sb.Append("</tbody></table></body></html>");
                return sb.ToString();
            }
            return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,object>{
                ["schemaVersion"]=1,
                ["generatedUtc"]=DateTime.UtcNow.ToString("O"),
                ["count"]=apps.Length,
                ["apps"]=apps.Select(a=>new Dictionary<string,object>{
                    ["name"]=a.DisplayName,
                    ["publisher"]=a.Publisher,
                    ["version"]=a.DisplayVersion,
                    ["scope"]=a.Scope,
                    ["installDate"]=a.InstallDateFormatted,
                    ["estimatedBytes"]=Math.Max(0,a.EstimatedSizeBytes)
                }).ToArray()
            },InventoryJson);
        }
    }
}
