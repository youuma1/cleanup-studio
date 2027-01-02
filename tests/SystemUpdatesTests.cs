using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using CleanupStudio;

internal static class SystemUpdatesTests {
    sealed class FakeProbe : ISystemProbe {
        internal SystemUpdate Applied;
        internal int WindowsScans, DefenderScans;
        public bool IsElevated() => false;
        public SystemProbeResult ScanWindows(CancellationToken token) {
            WindowsScans++;
            var result = new SystemProbeResult { RebootRequired = true };
            result.Rows.Add(new SystemUpdate { Kind = "windows", Id = Guid.NewGuid().ToString("N"), Name = "Cumulative update", Kb = "KB5000001", RequiresAdmin = true, CanInstall = true });
            result.Drivers.Add(new SystemUpdate { Kind = "driver", Id = Guid.NewGuid().ToString("N"), Name = "Wi-Fi driver", RequiresAdmin = true, CanInstall = true });
            return result;
        }
        public SystemProbeResult ScanDefender(CancellationToken token) {
            DefenderScans++;
            var result = new SystemProbeResult();
            result.Rows.Add(new SystemUpdate { Kind = "defender", Id = "defender", Name = "Microsoft Defender Antivirus", DetailCode = "defenderReady", RequiresAdmin = true, CanInstall = true });
            return result;
        }
        public SystemProbeResult ScanWsl(CancellationToken token) {
            var result = new SystemProbeResult();
            result.Rows.Add(new SystemUpdate { Kind = "wsl", Id = "wsl", Name = "WSL 2", Installed = "2.7.11.0", DetailCode = "wslReady", CanInstall = true });
            return result;
        }
        public SystemProbeResult ScanRuntimes(CancellationToken token) {
            var result = new SystemProbeResult();
            result.Rows.Add(new SystemUpdate { Kind = "runtime", Id = "webview2", Name = "Microsoft Edge WebView2 Runtime", Installed = "159.0.0.1", ReadOnly = true, DetailCode = "runtimeManaged" });
            return result;
        }
        public SystemApplyResult Apply(SystemUpdate row, CancellationToken token) {
            Applied = row;
            return new SystemApplyResult { Success = true, State = "Updated", Reason = "ok" };
        }
    }

    internal static void Run(Action<bool, string> check,bool includeCom=true) {
        check(SystemUpdates.ParseWslVersion("W\0S\0L\0 \0v\0e\0r\0s\0i\0o\0n\0:\0 \02\0.\07\0.\01\01\0.\00\0") == "2.7.11.0",
            "WSL version parser handles UTF-16 style NUL output");
        check(SystemUpdates.ParseWslVersion("Версия WSL: 2.7.11.0\nВерсия ядра: 6.18.33.2") == "2.7.11.0" &&
              SystemUpdates.ParseWslVersion("no version here") == "",
            "WSL version parser handles localized output and missing versions");
        check(SystemUpdates.ClassifyWuError(new COMException("x", unchecked((int)0x80070422))) == "wuDisabled" &&
              SystemUpdates.ClassifyWuError(new COMException("x", unchecked((int)0x80070005))) == "adminRequired" &&
              SystemUpdates.ClassifyWuError(new COMException("x", unchecked((int)0x8024402C))) == "network" &&
              SystemUpdates.ClassifyWuError(new COMException("x", unchecked((int)0x80244001))) == "wuUnavailable" &&
              SystemUpdates.ClassifyWuError(new TimeoutException()) == "timedOut",
            "Windows Update COM errors map to canonical reasons");
        check(SystemUpdates.IsValidAction("windows", Guid.NewGuid().ToString("N")) &&
              SystemUpdates.IsValidAction("driver", Guid.NewGuid().ToString("N")) &&
              SystemUpdates.IsValidAction("defender", "defender") &&
              SystemUpdates.IsValidAction("wsl", "wsl") &&
              !SystemUpdates.IsValidAction("windows", "not-a-guid") &&
              !SystemUpdates.IsValidAction("runtime", "webview2") &&
              !SystemUpdates.IsValidAction("defender", "wsl"),
            "system actions validate kinds and single ids");
        string[] valid = ["--system-action", "defender", "defender"];
        check(SystemUpdates.RunAction(valid, () => false) == 5 &&
              SystemUpdates.RunAction(["--system-action", "windows", "bad"], () => true) == 2 &&
              SystemUpdates.RunAction(["--system-action", "runtime", "webview2"], () => true) == 2,
            "elevated system action refuses non-admin and invalid requests");
        bool rejectedElevated = false;
        try {
            var preflight = CleanupStudio.Program.Preflight(["--system-action", "windows", Guid.NewGuid().ToString("N")], () => false);
            rejectedElevated = preflight == 5;
        } catch(Exception error) when(error is InvalidOperationException or FormatException) { }
        check(rejectedElevated, "Preflight forwards a single validated system action without opening the UI");
        var fake = new FakeProbe();
        var scan = SystemUpdates.ScanAsync(CancellationToken.None, probe: fake).GetAwaiter().GetResult();
        check(scan.RebootRequired &&
              scan.Rows[SystemUpdates.SourceWindows].Single().Kind == "windows" &&
              scan.Rows[SystemUpdates.SourceDrivers].Single().Kind == "driver" &&
              scan.Rows[SystemUpdates.SourceDefender].Single().Id == "defender" &&
              scan.Rows[SystemUpdates.SourceWsl].Single().Installed == "2.7.11.0" &&
              scan.Rows[SystemUpdates.SourceRuntimes].Single().Id == "webview2" &&
              scan.States.Count == 0,
            "System scan groups Windows updates, drivers, Defender, WSL and runtimes");
        var update = scan.Rows[SystemUpdates.SourceWindows].Single();
        var applied = SystemUpdates.Apply(update, CancellationToken.None, fake);
        check(applied.Success && ReferenceEquals(fake.Applied, update),
            "System apply delegates the exact validated row to the probe");
        var systemRow = new SystemUpdate { Kind = "windows", Id = Guid.NewGuid().ToString("N"), Name = "x", CanInstall = true };
        var driverRow = new SystemUpdate { Kind = "driver", Id = Guid.NewGuid().ToString("N"), Name = "y", CanInstall = true };
        var readonlyRow = new SystemUpdate { Kind = "runtime", Id = "webview2", Name = "WebView2", CanInstall = false, ReadOnly = true };
        var pkg = new Package { Manager = "WinGet", Id = "Demo.App", Source = "winget", Name = "Demo" };
        check(Shell.HubPlan.ValidRows(Shell.HubAction.Update, [systemRow]) &&
              Shell.HubPlan.ValidRows(Shell.HubAction.Update, [pkg]) &&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Update, [readonlyRow]) &&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Update, [systemRow, driverRow]) &&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Update, [systemRow, pkg]) &&
              !Shell.HubPlan.ValidRows(Shell.HubAction.Copy, [systemRow]),
            "Hub update plans allow one system update at a time and never batch drivers");
        check(UpdateAdvisor.QueueRank(new Package { Manager = "WinGet", Installed = "1.2.3", Available = "1.2.4" }) == 0 &&
              UpdateAdvisor.QueueRank(new Package { Manager = "WinGet", Installed = "1.9.0", Available = "2.0.0" }) == 2 &&
              UpdateAdvisor.QueueRank(new Package { Manager = "pipx", Installed = "1.0.0", Available = "" }) == 5,
            "Update queue ranks safe patch/minor updates before unknown and major upgrades");
        check(systemRow.Source == "Windows Update" && systemRow.Change == "system" &&
              driverRow.Source == "Drivers" && driverRow.Change == "system" &&
              scan.Rows[SystemUpdates.SourceDefender].Single().Change == "component",
            "System rows expose stable source, key and change categories");
        string body = """{"jsonrpc":"2.0","id":1,"method":"hub.list","params":{"tab":"center","unknown":false,"sources":["Windows Update","Defender"]}}""";
        var request = Rpc.Parse(Rpc.Origin, body);
        check(request.Method == "hub.list", "RPC accepts system sources for targeted refresh");
        bool unknownRejected = false;
        try { Rpc.Parse(Rpc.Origin, body.Replace("Windows Update", "Unknown Source", StringComparison.Ordinal)); }
        catch(FormatException) { unknownRejected = true; }
        check(unknownRejected, "RPC rejects unknown update sources");

        // Targeted system source scan must skip unrequested probes (e.g. skip slow WUA when refreshing Defender only)
        var targetedProbe = new FakeProbe();
        var defenderOnly = SystemUpdates.ScanAsync(CancellationToken.None,
            sources: new HashSet<string>(StringComparer.Ordinal) { SystemUpdates.SourceDefender },
            probe: targetedProbe).GetAwaiter().GetResult();
        check(targetedProbe.DefenderScans == 1 && targetedProbe.WindowsScans == 0 &&
              defenderOnly.Rows.ContainsKey(SystemUpdates.SourceDefender) &&
              !defenderOnly.Rows.ContainsKey(SystemUpdates.SourceWindows),
            "Targeted SystemUpdates.ScanAsync runs only requested source probes");

        foreach(var (reason,code) in new[]{("timedOut",1460),("network",1231),("wuDisabled",1058),("wuUnavailable",1062)})
            check(SystemUpdates.ActionExitCode(new(){Reason=reason})==code,"System action preserves "+reason);
        check(SystemUpdates.ActionExitCode(new(){Cancelled=true})==1223&&
              SystemUpdates.ActionExitCode(new(){Success=true,RebootRequired=true})==3010&&
              SystemUpdates.ActionExitCode(new(){Success=true,RebootRequired=true,Code=1641})==1641,"System action cancellation and reboot exit codes");
        foreach(Exception fault in new Exception[]{new TimeoutException(),new COMException("offline",unchecked((int)0x80072EE7))}) {
            var attempts=new List<bool>();
            var cached=SystemUpdates.ScanWithCache(true,default,remote=>{
                attempts.Add(remote);
                if(remote)throw fault;
                return new SystemProbeResult { RebootRequired=true };
            });
            check(attempts.SequenceEqual([true,false])&&cached.State=="Partial"&&cached.RebootRequired,"Label cached WUA fallback on "+fault.GetType().Name);
        }
        using(var cancel=new CancellationTokenSource()){
            int calls=0;
            try { SystemUpdates.ScanWithCache(true,cancel.Token,_=>{calls++;cancel.Cancel();throw new TimeoutException();}); }
            catch(OperationCanceledException) { check(calls==1,"WUA cancellation never starts another search"); }
        }

        // Live Windows WUA COM collection indexing (0-based GetProperty Item)
        var strCollType = includeCom ? Type.GetTypeFromProgID("Microsoft.Update.StringColl", false) : null;
        if(strCollType != null) {
            object coll = Activator.CreateInstance(strCollType);
            strCollType.InvokeMember("Add", System.Reflection.BindingFlags.InvokeMethod, null, coll, new object[] { "KB5000001" });
            strCollType.InvokeMember("Add", System.Reflection.BindingFlags.InvokeMethod, null, coll, new object[] { "KB5000002" });
            var items = SystemUpdates.ReadComCollection(coll).Select(x => Convert.ToString(x)).ToArray();
            check(items.SequenceEqual(["KB5000001", "KB5000002"]),
                "WUA COM collection reader uses 0-based GetProperty Item indexing");
        }

        // WinGet / manager live progress parser (EN + RU stages, % / MB ratio, spinner filtering, path scrubbing)
        check(WinGet.ParseLiveProgressLine("   \\   ") == null && WinGet.ParseLiveProgressLine("  ███████▒▒▒  ") == null,
            "Live progress parser ignores bare spinner ticks and empty progress blocks");
        var dl = WinGet.ParseLiveProgressLine("  ██████▒▒▒▒ 24.5 MB / 98.0 MB");
        check(dl is { Stage: "downloading", Percent: 25 },
            "Live progress parser computes downloading stage and percentage from MB/MB transfer output");
        var verRu = WinGet.ParseLiveProgressLine("Хэш установщика успешно проверен");
        check(verRu is { Stage: "verifying" },
            "Live progress parser recognizes Russian hash verification line");
        var inst = WinGet.ParseLiveProgressLine("\x1b[32mStarting package install... C:\\Users\\Alice\\Temp\\setup.exe\x1b[0m");
        check(inst is { Stage: "installing" } && !inst.Detail.Contains("Alice") && inst.Detail.Contains("••••"),
            "Live progress parser recognizes installing stage, strips ANSI codes, and masks user profile paths");
        check(WinGet.ParseLiveProgressLine("⠙ 99,9 ％")?.Percent==99 &&
              WinGet.ParseLiveProgressLine("123%")?.Percent==null &&
              WinGet.ParseLiveProgressLine("⠇⠏")==null,"Fractional progress, invalid percentages and spinners");
        check(WinGet.ParseLiveProgressLine("512 МБ / 1 ГБ")?.Percent==50 &&
              WinGet.ParseLiveProgressLine("0,25 Go / 1 Go")?.Percent==25,"Localized transfer units");
        foreach(string prefix in new[]{@"\\host\share\",@"D:/", @"C:\\Users\\", "https://example.invalid/", "%TEMP%\\"})
            check(WinGet.ParseLiveProgressLine("Downloading "+prefix+"Private Name/🛠.exe") is {Stage:"downloading"} line &&
                !line.Detail.Contains("Private"),"Progress hides local, network and URL tails");
        check(Enumerable.Range(0,101).All(i=>WinGet.ParseLiveProgressLine($"█ {i} MiB / 100 MiB")?.Percent==i)
            && WinGet.ParseLiveProgressLine(new string('9',100000))==null,"Bounded manager frames and transfer ratios");
        var fin = WinGet.ParseLiveProgressLine("Successfully installed (100%)");
        check(fin is { Stage: "finishing", Percent: 100 },
            "Live progress parser recognizes finishing stage and explicit percentage");
    }
}
