using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio;

internal sealed class SystemUpdate {
    public string Kind, Id, Name, Installed = "", Available = "", Description = "", DetailCode = "";
    public string Severity = "", Kb = "", UpdateId = "", DetailArg = "";
    public long SizeBytes;
    public bool RebootRequired, RequiresAdmin, CanInstall, ReadOnly;
    public string Source => Kind switch {
        "windows" => SystemUpdates.SourceWindows,
        "driver" => SystemUpdates.SourceDrivers,
        "defender" => SystemUpdates.SourceDefender,
        "wsl" => SystemUpdates.SourceWsl,
        _ => SystemUpdates.SourceRuntimes
    };
    public string Manager => Source;
    public string Key => "sys|" + Kind + "|" + Id;
    public string Change => Kind is "windows" or "driver" ? "system" : "component";
}

internal sealed class SystemProbeResult {
    internal readonly List<SystemUpdate> Rows = new();
    internal readonly List<SystemUpdate> Drivers = new();
    internal string State;
    internal string Reason;
    internal bool RebootRequired;
}

internal sealed class SystemScanResult {
    internal readonly Dictionary<string, List<SystemUpdate>> Rows = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, SystemProbeResult> States = new(StringComparer.OrdinalIgnoreCase);
    internal bool RebootRequired;
}

internal sealed class SystemApplyResult {
    internal bool Success, RebootRequired, Cancelled, Retryable;
    internal string State = "Failed", Reason = "failed", Detail = "";
    internal int? Code;
}

internal interface ISystemProbe {
    bool IsElevated();
    SystemProbeResult ScanWindows(CancellationToken token);
    SystemProbeResult ScanDefender(CancellationToken token);
    SystemProbeResult ScanWsl(CancellationToken token);
    SystemProbeResult ScanRuntimes(CancellationToken token);
    SystemApplyResult Apply(SystemUpdate row, CancellationToken token);
}

internal static class SystemUpdates {
    internal const string SourceWindows = "Windows Update";
    internal const string SourceDrivers = "Drivers";
    internal const string SourceDefender = "Defender";
    internal const string SourceWsl = "WSL";
    internal const string SourceRuntimes = "Runtimes";
    internal static readonly string[] Sources = [SourceWindows, SourceDrivers, SourceDefender, SourceWsl, SourceRuntimes];
    const string DefenderId = "defender", WslId = "wsl";
    static readonly Regex VersionPattern = new(@"\d+(?:\.\d+){2,3}", RegexOptions.CultureInvariant);

    internal static bool IsKnownSource(string name) =>
        name is SourceWindows or SourceDrivers or SourceDefender or SourceWsl or SourceRuntimes;

    internal static bool IsValidAction(string kind, string id) {
        if(kind is "windows" or "driver")return id != null && Guid.TryParseExact(id, "N", out _);
        if(kind is "defender" or "wsl")return id == (kind == "defender" ? DefenderId : WslId);
        return false;
    }

    internal static string ParseWslVersion(string output) {
        if(string.IsNullOrEmpty(output))return "";
        string cleaned = output.Replace("\0", "");
        foreach(Match match in VersionPattern.Matches(cleaned))return match.Value;
        return "";
    }

    internal static string ClassifyWuError(Exception error) {
        if(error is TimeoutException)return "timedOut";
        var com = error as COMException ?? error.InnerException as COMException;
        int hr = com?.HResult ?? error.HResult;
        return unchecked((uint)hr) switch {
            0x80070422 => "wuDisabled",
            0x80070005 => "adminRequired",
            0x8024402C or 0x8024401C or 0x8024402F or 0x80240438 or 0x80072EE2 or 0x80072EFD or 0x80072AF9 or 0x80072EE7 => "network",
            _ => "wuUnavailable"
        };
    }

    internal static async Task<SystemScanResult> ScanAsync(CancellationToken token, bool online = true, ISystemProbe probe = null, IReadOnlySet<string> sources = null) {
        probe ??= new NativeSystemProbe(online);
        bool Want(string source) => sources == null || sources.Contains(source);
        bool wantWin = Want(SourceWindows) || Want(SourceDrivers);
        var win = wantWin ? Task.Run(() => probe.ScanWindows(token), token) : Task.FromResult(new SystemProbeResult());
        var defender = Want(SourceDefender) ? Task.Run(() => probe.ScanDefender(token), token) : Task.FromResult(new SystemProbeResult());
        var wsl = Want(SourceWsl) ? Task.Run(() => probe.ScanWsl(token), token) : Task.FromResult(new SystemProbeResult());
        var runtimes = Want(SourceRuntimes) ? Task.Run(() => probe.ScanRuntimes(token), token) : Task.FromResult(new SystemProbeResult());
        await Task.WhenAll(win, defender, wsl, runtimes).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var result = new SystemScanResult();
        var winResult = await win.ConfigureAwait(false);
        if(Want(SourceWindows)) {
            result.Rows[SourceWindows] = winResult.Rows;
            if(winResult.State != null)result.States[SourceWindows] = winResult;
        }
        if(Want(SourceDrivers)) {
            result.Rows[SourceDrivers] = winResult.Drivers;
            if(winResult.State != null)result.States[SourceDrivers] = winResult;
        }
        result.RebootRequired = winResult.RebootRequired;
        void Add(string source, SystemProbeResult report) {
            if(!Want(source))return;
            result.Rows[source] = report.Rows;
            if(report.State != null)result.States[source] = report;
        }
        Add(SourceDefender, await defender.ConfigureAwait(false));
        Add(SourceWsl, await wsl.ConfigureAwait(false));
        Add(SourceRuntimes, await runtimes.ConfigureAwait(false));
        return result;
    }

    internal static SystemApplyResult Apply(SystemUpdate row, CancellationToken token, ISystemProbe probe = null) =>
        (probe ?? new NativeSystemProbe()).Apply(row, token);

    internal static int RunAction(string[] args, Func<bool> isElevated) {
        if(args == null || args.Length != 3 || args[0] != "--system-action" || !IsValidAction(args[1], args[2]))return 2;
        try { if(!isElevated())return 5; }
        catch(Exception error) when(error is InvalidOperationException or Win32Exception or UnauthorizedAccessException) { return 5; }
        string kind = args[1], id = args[2];
        if(kind == "windows" || kind == "driver")id = Guid.ParseExact(id, "N").ToString("N", CultureInfo.InvariantCulture);
        var row = new SystemUpdate { Kind = kind, Id = id, UpdateId = kind is "windows" or "driver" ? id : "", Name = kind, RequiresAdmin = false };
        var result = new NativeSystemProbe().Apply(row, CancellationToken.None, directOnly: true);
        return ActionExitCode(result);
    }

    internal static int ActionExitCode(SystemApplyResult result) {
        if(result.Success)return result.Code==1641 ? 1641 : result.RebootRequired ? 3010 : 0;
        if(result.Cancelled)return 1223;
        return result.Reason switch {
            "adminRequired" => 5,
            "timedOut" => 1460,
            "network" => 1231,
            "wuDisabled" => 1058,
            "wuUnavailable" => 1062,
            _ => 1
        };
    }

    internal static IEnumerable<object> ReadComCollection(object collection) => NativeSystemProbe.Items(collection);

    // A synchronous WUA search may outlive WaitAsync. Bound outstanding COM calls to one per mode.
    static readonly SemaphoreSlim onlineSlot=new(1,1), cacheSlot=new(1,1);
    internal static SystemProbeResult ScanWithCache(bool online,CancellationToken token,Func<bool,SystemProbeResult> search) {
        for(int attempt=0;;attempt++) {
            token.ThrowIfCancellationRequested();
            bool remote=online&&attempt==0;
            var slot=remote?onlineSlot:cacheSlot;
            SystemProbeResult result;
            try {
                if(!slot.Wait(0))throw new TimeoutException();
                var task=Task.Run(()=>{
                    try { token.ThrowIfCancellationRequested(); return search(remote); }
                    catch(Exception error) when(error is COMException or TargetInvocationException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or Win32Exception or IOException or TimeoutException or MissingMethodException) {
                        string reason=ClassifyWuError(error);
                        return new SystemProbeResult { State=reason=="timedOut"?"TimedOut":"Failed",Reason=reason };
                    } finally { slot.Release(); }
                });
                result=task.WaitAsync(TimeSpan.FromSeconds(remote?60:15),token).GetAwaiter().GetResult();
            } catch(TimeoutException) {
                result=new SystemProbeResult { State="TimedOut",Reason="timedOut" };
            }
            token.ThrowIfCancellationRequested();
            if(remote&&result.Reason is "network" or "timedOut")continue;
            if(attempt>0&&result.State==null){result.State="Partial";result.Reason="Cached Windows Update results";}
            return result;
        }
    }

    sealed class NativeSystemProbe : ISystemProbe {
        const string WuaSessionId = "Microsoft.Update.Session";
        const string WuaSystemInfoId = "Microsoft.Update.SystemInfo";
        const string WuaUpdateCollectionId = "Microsoft.Update.UpdateColl";
        readonly bool online;

        internal NativeSystemProbe(bool online = true) => this.online = online;
        public bool IsElevated() => SystemStorageAnalyzer.IsElevated();

        static object Get(object target, string name, params object[] args) =>
            target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, args.Length == 0 ? null : args, CultureInfo.InvariantCulture);
        static object Call(object target, string name, params object[] args) =>
            target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);
        static void Set(object target, string name, object value) =>
            target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value }, CultureInfo.InvariantCulture);
        static object TryGet(object target, string name) {
            try { return Get(target, name); }
            catch(Exception error) when(error is TargetInvocationException or COMException or MissingMethodException or InvalidOperationException or NotSupportedException) { return null; }
        }
        static string Text(object target, string name) {
            var value = TryGet(target, name);
            return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
        static int Int(object target, string name, int fallback = 0) {
            var value = TryGet(target, name);
            try { return value == null ? fallback : Convert.ToInt32(value, CultureInfo.InvariantCulture); }
            catch(Exception error) when(error is InvalidCastException or FormatException or OverflowException) { return fallback; }
        }
        static long Long(object target, string name) {
            var value = TryGet(target, name);
            try { return value == null ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture); }
            catch(Exception error) when(error is InvalidCastException or FormatException or OverflowException) { return 0; }
        }
        static bool Bool(object target, string name) {
            var value = TryGet(target, name);
            try { return value != null && Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch(Exception error) when(error is InvalidCastException or FormatException) { return false; }
        }
        internal static IEnumerable<object> Items(object collection) {
            if(collection == null)return Array.Empty<object>();
            int count;
            try { count = Convert.ToInt32(Get(collection, "Count"), CultureInfo.InvariantCulture); }
            catch(Exception error) when(error is COMException or TargetInvocationException or InvalidCastException or FormatException or InvalidOperationException) {
                Debug.WriteLine("WUA collection count: " + error.GetType().Name);
                return Array.Empty<object>();
            }
            var list = new List<object>(Math.Max(0, count));
            for(int i = 0; i < count; i++) {
                object item = null;
                try { item = Get(collection, "Item", i); }
                catch(Exception error) when(error is COMException or TargetInvocationException or MissingMethodException or InvalidOperationException or ArgumentException) {
                    Debug.WriteLine("WUA collection item: " + error.GetType().Name);
                }
                if(item != null)list.Add(item);
            }
            return list;
        }
        static string[] Strings(object collection) {
            var list = new List<string>();
            foreach(var item in Items(collection)) {
                string text = Convert.ToString(item, CultureInfo.InvariantCulture)?.Trim() ?? "";
                if(text.Length > 0)list.Add(text);
            }
            return list.ToArray();
        }
        static object CreateCom(string id) {
            var type = Type.GetTypeFromProgID(id, false);
            if(type == null)throw new NotSupportedException("COM class unavailable: " + id);
            return Activator.CreateInstance(type) ?? throw new InvalidOperationException("COM class unavailable: " + id);
        }

        static string Clean(string value, int max) {
            if(string.IsNullOrWhiteSpace(value))return "";
            string flattened = Regex.Replace(value, @"\s+", " ").Trim();
            return flattened.Length > max ? flattened[..max] : flattened;
        }

        static string NormalizeUpdateId(object update) {
            var identity = TryGet(update, "Identity");
            string raw = identity == null ? "" : Text(identity, "UpdateID");
            if(Guid.TryParse(raw, out var parsed))return parsed.ToString("N", CultureInfo.InvariantCulture);
            return "";
        }

        static bool IsDefenderDefinition(string kb, string categories) =>
            kb.Contains("2267602", StringComparison.Ordinal) ||
            categories.Contains("Definition Updates", StringComparison.OrdinalIgnoreCase) ||
            categories.Contains("Definition Update", StringComparison.OrdinalIgnoreCase);

        static List<SystemUpdate> SearchWua(string type, bool online) {
            var result = new List<SystemUpdate>();
            object session = CreateCom(WuaSessionId);
            try { Set(session, "ClientApplicationID", "Cleanup Studio"); }
            catch(Exception error) when(error is COMException or TargetInvocationException or MissingMethodException or InvalidOperationException or ArgumentException) { Debug.WriteLine("WUA ClientApplicationID: " + error.GetType().Name); }
            object searcher = Call(session, "CreateUpdateSearcher");
            Set(searcher, "Online", online);
            string criteria = "IsInstalled=0 and IsHidden=0 and Type='" + type + "'";
            object search = Call(searcher, "Search", criteria);
            object updates = Get(search, "Updates");
            foreach(var update in Items(updates)) {
                string id = NormalizeUpdateId(update);
                if(id.Length == 0)continue;
                string title = Clean(Text(update, "Title"), 240);
                if(title.Length == 0)title = type == "Driver" ? "Driver update" : "Windows update";
                string[] kb = Strings(TryGet(update, "KBArticleIDs"));
                string kbText = kb.Length > 0 ? string.Join(", ", kb.Select(x => x.StartsWith("KB", StringComparison.OrdinalIgnoreCase) ? x : "KB" + x)) : "";
                var categories = Items(TryGet(update, "Categories")).Select(x => Text(x, "Name")).Where(x => x.Length > 0).ToArray();
                string categoryText = string.Join(", ", categories);
                if(type == "Software" && IsDefenderDefinition(kbText, categoryText))continue;
                string severity = Clean(Text(update, "MsrcSeverity"), 40);
                bool mandatory = Bool(update, "IsMandatory");
                if(severity.Length == 0 && mandatory)severity = "Important";
                var behavior = TryGet(update, "InstallationBehavior");
                int rebootBehavior = behavior == null ? 0 : Int(behavior, "RebootBehavior");
                string description = Clean(Text(update, "Description"), 320);
                string driverClass = Clean(Text(update, "DriverClass"), 60);
                string hardware = Clean(Text(update, "DriverHardwareID"), 100);
                string detail = type == "Driver"
                    ? string.Join(" · ", new[] { driverClass, hardware, categoryText }.Where(x => !string.IsNullOrWhiteSpace(x)))
                    : description;
                result.Add(new SystemUpdate {
                    Kind = type == "Driver" ? "driver" : "windows",
                    Id = id, UpdateId = id, Name = title,
                    Installed = "", Available = "",
                    Description = detail,
                    Severity = severity,
                    Kb = kbText,
                    SizeBytes = Math.Max(0, Long(update, "MaxDownloadSize")),
                    RebootRequired = rebootBehavior != 0,
                    RequiresAdmin = true,
                    CanInstall = true,
                    ReadOnly = false
                });
            }
            return result;
        }

        static bool QueryRebootRequired() {
            try { return Bool(CreateCom(WuaSystemInfoId), "RebootRequired"); }
            catch(Exception error) when(error is COMException or TargetInvocationException or NotSupportedException or InvalidOperationException) {
                Debug.WriteLine("WUA reboot: " + error.GetType().Name);
                return false;
            }
        }

        public SystemProbeResult ScanWindows(CancellationToken token) =>
            ScanWithCache(online,token,useOnline=>{
                var result=new SystemProbeResult { RebootRequired=QueryRebootRequired() };
                result.Rows.AddRange(SearchWua("Software",useOnline));
                token.ThrowIfCancellationRequested();
                result.Drivers.AddRange(SearchWua("Driver",useOnline));
                return result;
            });

        static string ReadString(RegistryHive hive, RegistryView view, string path, string value) {
            try {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(path);
                return Convert.ToString(key?.GetValue(value), CultureInfo.InvariantCulture)?.Trim() ?? "";
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or PlatformNotSupportedException) {
                return "";
            }
        }

        static int ReadInt(RegistryHive hive, RegistryView view, string path, string value, int fallback = 0) {
            string raw = ReadString(hive, view, path, value);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : fallback;
        }

        static string DefenderExe() {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if(string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))return "";
            string path = Path.Combine(root, "Windows Defender", "MpCmdRun.exe");
            try {
                if(File.Exists(path) && !(File.GetAttributes(path) & FileAttributes.ReparsePoint).Equals(FileAttributes.ReparsePoint))return path;
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                Debug.WriteLine("DefenderExe: " + error.GetType().Name);
            }
            return "";
        }

        public SystemProbeResult ScanDefender(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var result = new SystemProbeResult();
            string exe = DefenderExe();
            bool disabled = ReadInt(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows Defender", "DisableAntiSpyware") == 1 ||
                ReadInt(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows Defender", "DisableAntiVirus") == 1;
            string version = ReadString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows Defender\Signature Updates", "AVSignatureVersion");
            if(version.Length == 0)
                version = ReadString(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows Defender\Signature Updates", "ASSignatureVersion");
            var row = new SystemUpdate {
                Kind = "defender", Id = DefenderId, Name = "Microsoft Defender Antivirus",
                Installed = version, Available = "",
                CanInstall = !disabled && exe.Length > 0,
                ReadOnly = disabled || exe.Length == 0,
                RequiresAdmin = true,
                DetailCode = disabled || exe.Length == 0 ? "defenderDisabled" : "defenderReady"
            };
            result.Rows.Add(row);
            return result;
        }

        public SystemProbeResult ScanWsl(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var result = new SystemProbeResult();
            string exe = Path.Combine(Environment.SystemDirectory, "wsl.exe");
            string version = "";
            bool found = false;
            try {
                if(File.Exists(exe)) {
                    var info = WinGet.StartInfo(exe, ["--version"]);
                    info.Environment.Remove("WSL_UTF8");
                    var output = WinGet.Capture(info, TimeSpan.FromSeconds(12), token, encoding: Encoding.Unicode);
                    if(output.ExitCode == 0 && !output.TimedOut) {
                        version = ParseWslVersion(output.Output + "\n" + output.Error);
                        found = version.Length > 0;
                    }
                }
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or NotSupportedException) {
                Debug.WriteLine("WSL probe: " + error.GetType().Name);
            }
            result.Rows.Add(new SystemUpdate {
                Kind = "wsl", Id = WslId, Name = "WSL 2",
                Installed = version, Available = "",
                CanInstall = found,
                ReadOnly = !found,
                RequiresAdmin = true,
                DetailCode = found ? "wslReady" : "wslMissing"
            });
            return result;
        }

        static IEnumerable<string> VersionDirectories(string path) {
            if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))return Array.Empty<string>();
            try {
                if(!Directory.Exists(path))return Array.Empty<string>();
                return Directory.EnumerateDirectories(path).Select(Path.GetFileName)
                    .Where(x => !string.IsNullOrWhiteSpace(x) && Version.TryParse(x, out _))
                    .OrderByDescending(x => Version.Parse(x!)).Take(1).ToArray()!;
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException) {
                return Array.Empty<string>();
            }
        }

        static string NetRuntimeVersion(string shared, params string[] names) {
            foreach(string name in names) {
                string found = VersionDirectories(Path.Combine(shared, name)).FirstOrDefault() ?? "";
                if(found.Length > 0)return found;
            }
            return "";
        }

        static string VcppVersion() {
            var versions = new List<string>();
            foreach(var (hive, view, path) in new[] {
                (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
            }) {
                try {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = baseKey.OpenSubKey(path);
                    if(uninstall == null)continue;
                    foreach(string sub in uninstall.GetSubKeyNames()) {
                        try {
                            using var entry = uninstall.OpenSubKey(sub);
                            string name = Convert.ToString(entry?.GetValue("DisplayName"), CultureInfo.InvariantCulture) ?? "";
                            if(!name.Contains("Visual C++", StringComparison.OrdinalIgnoreCase))continue;
                            string version = Convert.ToString(entry?.GetValue("DisplayVersion"), CultureInfo.InvariantCulture)?.Trim() ?? "";
                            if(version.Length > 0 && Version.TryParse(version, out _))versions.Add(version);
                        } catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) {
                            Debug.WriteLine("Vcpp subkey: " + error.GetType().Name);
                        }
                    }
                } catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) {
                    Debug.WriteLine("Vcpp registry: " + error.GetType().Name);
                }
            }
            return versions.OrderByDescending(x => Version.Parse(x)).FirstOrDefault() ?? "";
        }

        public SystemProbeResult ScanRuntimes(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var result = new SystemProbeResult();
            string webview = "";
            foreach(var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 }) {
                webview = ReadString(RegistryHive.LocalMachine, view, @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", "pv");
                if(webview.Length > 0 && webview != "0.0.0.0")break;
                webview = "";
            }
            if(webview.Length == 0) {
                foreach(var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 }) {
                    webview = ReadString(RegistryHive.CurrentUser, view, @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", "pv");
                    if(webview.Length > 0 && webview != "0.0.0.0")break;
                    webview = "";
                }
            }
            if(webview.Length > 0) {
                result.Rows.Add(new SystemUpdate {
                    Kind = "runtime", Id = "webview2", Name = "Microsoft Edge WebView2 Runtime",
                    Installed = webview, CanInstall = false, ReadOnly = true, DetailCode = "runtimeManaged"
                });
            }
            string shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared");
            string desktop = NetRuntimeVersion(shared, "Microsoft.WindowsDesktop.App");
            if(desktop.Length > 0) {
                result.Rows.Add(new SystemUpdate {
                    Kind = "runtime", Id = "dotnet-desktop", Name = ".NET Desktop Runtime",
                    Installed = desktop, CanInstall = false, ReadOnly = true, DetailCode = "runtimeManaged"
                });
            }
            string core = NetRuntimeVersion(shared, "Microsoft.NETCore.App");
            if(core.Length > 0 && core != desktop) {
                result.Rows.Add(new SystemUpdate {
                    Kind = "runtime", Id = "dotnet-runtime", Name = ".NET Runtime",
                    Installed = core, CanInstall = false, ReadOnly = true, DetailCode = "runtimeManaged"
                });
            }
            string vcpp = VcppVersion();
            if(vcpp.Length > 0) {
                result.Rows.Add(new SystemUpdate {
                    Kind = "runtime", Id = "vcpp", Name = "Microsoft Visual C++ Redistributable",
                    Installed = vcpp, CanInstall = false, ReadOnly = true, DetailCode = "runtimeManaged"
                });
            }
            return result;
        }

        static SystemApplyResult Success(bool reboot, string kind, int? code = null) => new() {
            Success = true, RebootRequired = reboot, State = reboot ? "RebootRequired" : kind is "windows" or "driver" ? "Updated" : "Completed",
            Reason = reboot ? "rebootRequired" : "ok", Code = code, Retryable = false
        };
        static SystemApplyResult Failure(string reason, string detail = "", int? code = null, bool cancelled = false, bool retryable = true) => new() {
            Success = false, Cancelled = cancelled, State = cancelled ? "Cancelled" : "Failed", Reason = reason,
            Detail = detail ?? "", Code = code, Retryable = retryable
        };

        static object WuaCollection(params object[] updates) {
            object collection = CreateCom(WuaUpdateCollectionId);
            foreach(var item in updates)Call(collection, "Add", item);
            return collection;
        }

        static SystemApplyResult WuaInstall(SystemUpdate row, CancellationToken token) {
            if(!Guid.TryParseExact(row.Id, "N", out _))return Failure("failed", "Invalid update id");
            try {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(20));
                var beforeInstall=deadline.Token;
                var task = Task.Run(() => {
                    object session = CreateCom(WuaSessionId);
                    object searcher = Call(session, "CreateUpdateSearcher");
                    Set(session,"ClientApplicationID","Cleanup Studio");
                    Set(searcher, "Online", false);
                    string criteria = "IsInstalled=0 and IsHidden=0 and Type='" + (row.Kind == "driver" ? "Driver" : "Software") + "'";
                    object search = Call(searcher, "Search", criteria);
                    object updates = Get(search, "Updates");
                    object chosen = null;
                    foreach(var update in Items(updates)) {
                        if(NormalizeUpdateId(update) == row.Id) { chosen = update; break; }
                    }
                    if(chosen == null)throw new InvalidOperationException("Update is no longer offered");
                    var pending = WuaCollection(chosen);
                    object downloader = Call(session, "CreateUpdateDownloader");
                    Set(downloader, "Updates", pending);
                    beforeInstall.ThrowIfCancellationRequested();
                    object downloaded = Call(downloader, "Download");
                    int downloadResult = Int(downloaded, "ResultCode");
                    if(downloadResult==3)downloadResult=Int(Call(downloaded,"GetUpdateResult",0),"ResultCode");
                    if(downloadResult != 2)return Failure("failed", "Download failed", downloadResult, retryable: true);
                    object installer = Call(session, "CreateUpdateInstaller");
                    Set(installer, "Updates", pending);
                    beforeInstall.ThrowIfCancellationRequested();
                    object installed = Call(installer, "Install");
                    int installResult = Int(installed, "ResultCode");
                    bool reboot = Bool(installed, "RebootRequired");
                    if(installResult==3)installResult=Int(Call(installed,"GetUpdateResult",0),"ResultCode");
                    if(installResult == 2)return Success(reboot, row.Kind, installResult);
                    int hr = Int(installed, "HResult");
                    if(hr == unchecked((int)0x80070005))return Failure("adminRequired", "", hr, retryable: false);
                    return Failure("failed", "Install did not complete", installResult != 0 ? installResult : hr, retryable: true);
                }, CancellationToken.None);
                return task.WaitAsync(beforeInstall).GetAwaiter().GetResult();
            } catch(OperationCanceledException) when(token.IsCancellationRequested) {
                return Failure("cancelled", "", cancelled: true, retryable: true);
            } catch(OperationCanceledException) {
                return Failure("timedOut", "Timed out waiting for Windows Update");
            } catch(Exception error) when(error is COMException or TargetInvocationException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or Win32Exception or IOException) {
                string reason = ClassifyWuError(error);
                return Failure(reason, "", retryable: reason != "adminRequired");
            }
        }

        static SystemApplyResult RunCommand(SystemUpdate row, string exe, string[] args, TimeSpan timeout, Encoding encoding, CancellationToken token) {
            if(string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))return Failure("failed", "Tool unavailable", retryable: false);
            var info = WinGet.StartInfo(exe, args);
            if(row.Kind == "wsl")info.Environment.Remove("WSL_UTF8");
            var output = WinGet.Capture(info, timeout, token, mutating: true, encoding: encoding);
            if(output.TimedOut)return Failure("timedOut", "", retryable: true);
            if(output.ExitCode == 0)return Success(false, row.Kind);
            if(output.ExitCode is 3010 or 1641)return Success(true, row.Kind, output.ExitCode);
            if(output.ExitCode == 1223)return Failure("cancelled", "", output.ExitCode, cancelled: true, retryable: true);
            string combined = (output.Output ?? "") + "\n" + (output.Error ?? "");
            string reason = UpdateAdvisor.ClassifyError(
                new Package { Manager = "WinGet", Scope = "System", Name = row.Name }, PackageUpdateState.Failed, output.ExitCode, output.Error ?? "", combined).ReasonCode;
            if(reason is not ("adminRequired" or "network" or "cancelled" or "timedOut" or "dependencyConflict" or "rateLimited" or "failed"))reason = "failed";
            return Failure(reason, "", output.ExitCode, retryable: reason != "adminRequired");
        }

        internal static SystemApplyResult ExecuteDirect(SystemUpdate row, CancellationToken token) {
            switch(row.Kind) {
                case "defender":
                    return RunCommand(row, DefenderExe(), ["-SignatureUpdate"], TimeSpan.FromMinutes(5), Encoding.UTF8, token);
                case "wsl":
                    return RunCommand(row, Path.Combine(Environment.SystemDirectory, "wsl.exe"), ["--update"], TimeSpan.FromMinutes(10), Encoding.Unicode, token);
                case "windows":
                case "driver":
                    return WuaInstall(row, token);
                default:
                    return Failure("failed", "Unsupported system action", retryable: false);
            }
        }

        static SystemApplyResult RunElevated(SystemUpdate row, CancellationToken token) {
            if(!IsValidAction(row.Kind, row.Id))return Failure("failed", "Invalid action", retryable: false);
            string exe = Environment.ProcessPath;
            if(string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))return Failure("failed", "Executable unavailable", retryable: false);
            try {
                var info = new ProcessStartInfo(exe, "--system-action " + row.Kind + " " + row.Id) {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory, WindowStyle = ProcessWindowStyle.Hidden
                };
                using var child = Process.Start(info) ?? throw new InvalidOperationException();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(20));
                try { child.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
                catch(OperationCanceledException) {
                    if(token.IsCancellationRequested)return Failure("cancelled", "", cancelled: true, retryable: true);
                    return Failure("timedOut", "", retryable: true);
                }
                int code = child.ExitCode;
                if(code == 0)return Success(false, row.Kind);
                if(code is 3010 or 1641)return Success(true, row.Kind, code);
                if(code == 1223)return Failure("cancelled", "", code, cancelled: true, retryable: true);
                if(code == 5)return Failure("adminRequired", "", code, retryable: false);
                if(code == 1460)return Failure("timedOut", "", code, retryable: true);
                if(code == 1231)return Failure("network", "", code, retryable: true);
                if(code == 1058)return Failure("wuDisabled", "", code, retryable: false);
                if(code == 1062)return Failure("wuUnavailable", "", code, retryable: true);
                return Failure("failed", "", code, retryable: true);
            } catch(Win32Exception error) {
                if(error.NativeErrorCode == 1223)return Failure("cancelled", "", 1223, cancelled: true, retryable: true);
                return Failure("failed", "", error.NativeErrorCode, retryable: true);
            } catch(Exception error) when(error is InvalidOperationException or IOException or UnauthorizedAccessException) {
                return Failure("failed", "", retryable: true);
            }
        }

        public SystemApplyResult Apply(SystemUpdate row, CancellationToken token) => Apply(row, token, directOnly: false);
        internal SystemApplyResult Apply(SystemUpdate row, CancellationToken token, bool directOnly) {
            if(row == null || !IsValidAction(row.Kind, row.Id))return Failure("failed", "Invalid action", retryable: false);
            if(directOnly || !row.RequiresAdmin || IsElevated())return ExecuteDirect(row, token);
            return RunElevated(row, token);
        }
    }
}
