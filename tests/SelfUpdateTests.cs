using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class SelfUpdateTests {
    static string Metadata(bool withSetup = true, long setupSize = 1024) {
        string repo = "https://github.com/youuma1/cleanup-studio/releases/download/v2.2.0/";
        string api = "https://api.github.com/repos/youuma1/cleanup-studio/releases/assets/";
        var assets = new System.Collections.Generic.List<object> {
            new { name = "Lite-x64.zip", size = 500, browser_download_url = repo + "Lite-x64.zip", url = api + "1", id = 1 },
            new { name = "Standalone-x64.zip", size = 900, browser_download_url = repo + "Standalone-x64.zip", url = api + "2", id = 2 },
            new { name = "SHA256SUMS.txt", size = 100, browser_download_url = repo + "SHA256SUMS.txt", url = api + "3", id = 3 }
        };
        if(withSetup) assets.Add(new { name = "CleanupStudio-2.2.0-Setup-x64.exe", size = setupSize, browser_download_url = repo + "CleanupStudio-2.2.0-Setup-x64.exe", url = api + "4", id = 4 });
        return JsonSerializer.Serialize(new { tag_name = "v2.2.0", draft = false, prerelease = false, assets });
    }

    static ReleaseCheckResult Release(string metadata) =>
        new("2.1.0", "2.2.0", true, "", "https://github.com/youuma1/cleanup-studio/releases/tag/v2.2.0", "", metadata);

    internal static void Run(string root, Action<bool, string> check, Action<Action, string> reject) {
        string sys = Environment.SystemDirectory;
        string whoami = Path.Combine(sys, "whoami.exe");
        string binRoot = Directory.CreateDirectory(Path.Combine(root, "self-update")).FullName;
        string FakeExe(string dir, byte marker = 0) {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, UpdatePackage.Executable);
            byte[] data = new byte[64];
            data[0] = 0x4d; data[1] = 0x5a; data[^1] = marker;
            File.WriteAllBytes(path, data);
            return path;
        }

        // Install mode detection
        string portableDir = Path.Combine(binRoot, "portable");
        string portableExe = FakeExe(portableDir);
        var portable = InstallMode.Detect(portableExe, portableDir, () => false, _ => true);
        check(portable.Kind == InstallKind.Portable && portable.Scope == "user" && portable.ArchiveVariant == "Standalone-x64.zip" && !portable.NeedsAdmin,
            "InstallMode detects portable copy and archive variant");
        var readOnlyPortable = InstallMode.Detect(portableExe, portableDir, () => false, _ => false);
        check(readOnlyPortable.NeedsAdmin, "InstallMode flags read-only portable copy");
        var managed = InstallMode.Detect(@"C:\Users\x\scoop\apps\cleanup-studio\current\Cleanup Studio.exe", null, () => false, _ => true);
        check(managed.Kind == InstallKind.Managed && managed.IsManaged && managed.Command == "scoop update cleanup-studio",
            "InstallMode detects Scoop-managed copy");
        string markerDir = Path.Combine(binRoot, "installed-machine");
        string markerExe = FakeExe(markerDir);
        File.WriteAllText(Path.Combine(markerDir, InstallMode.MarkerName),
            """{"appId":"{8F3D2B9A-7C4E-4E7B-9A2D-6C1E5B4F7A11}","mode":"installer","scope":"machine","arch":"arm64","flavor":"Standalone"}""");
        var machine = InstallMode.Detect(markerExe, markerDir, () => false, _ => true);
        check(machine.Kind == InstallKind.Installer && machine.Scope == "machine" && machine.Arch == "arm64" && machine.NeedsAdmin && InstallMode.NeedsRunAs(machine),
            "InstallMode reads installer marker and flags machine scope for UAC");
        var machineElevated = InstallMode.Detect(markerExe, markerDir, () => true, _ => true);
        check(machineElevated.NeedsAdmin == false, "Elevated machine-scope install is writable without extra elevation");
        string userDir = Path.Combine(binRoot, "installed-user");
        string userExe = FakeExe(userDir);
        File.WriteAllText(Path.Combine(userDir, InstallMode.MarkerName),
            """{"mode":"installer","scope":"user","arch":"x64","flavor":"Standalone"}""");
        var user = InstallMode.Detect(userExe, userDir, () => false, _ => true);
        check(user.Kind == InstallKind.Installer && user.Scope == "user" && !user.NeedsAdmin && !InstallMode.NeedsRunAs(user),
            "InstallMode user-scope installer needs no elevation");
        check(InstallMode.Detect(userExe, userDir, () => false, _ => false).NeedsAdmin,
            "InstallMode user-scope installer flags unwritable folder");
        string strayMarker = Path.Combine(binRoot, "stray-marker");
        string strayExe = FakeExe(strayMarker);
        File.WriteAllText(Path.Combine(strayMarker, InstallMode.MarkerName), """{"appId":"other","mode":"installer"}""");
        check(InstallMode.Detect(strayExe, strayMarker, () => false, _ => true).Kind == InstallKind.Portable,
            "InstallMode ignores foreign installer markers");

        // Asset naming and installer arguments
        check(InstallMode.AssetName("2.2.0", user) == "CleanupStudio-2.2.0-Setup-x64.exe" &&
              InstallMode.AssetName("2.2.0", machine) == "CleanupStudio-2.2.0-Setup-arm64.exe" &&
              InstallMode.AssetName("2.2.0", portable) == "Standalone-x64.zip",
            "InstallMode picks setup and archive asset names");
        reject(() => InstallMode.AssetName("2.2.0.1", user), "InstallMode rejects four-part versions");
        reject(() => InstallMode.AssetName("2.2.0", managed), "InstallMode rejects managed asset selection");
        string spaced = Path.Combine(binRoot, "Program Files", "Cleanup Studio");
        var setup = InstallMode.SetupArguments(user, spaced);
        check(setup.Contains("/VERYSILENT") && setup.Contains("/CURRENTUSER") && setup.Contains("/DIR=" + spaced) &&
              setup.Contains("/CLEANUPRELAUNCH=1") &&
              InstallMode.SetupCommandLine(user, spaced).Contains("/DIR=\"" + spaced + "\"") &&
              InstallMode.SetupArguments(machine, spaced).Contains("/ALLUSERS"),
            "InstallMode builds silent current-user/all-users installer arguments with update-only relaunch");
        string longDir = Path.Combine(root, new string('a', 245));
        string longExe = Path.Combine(longDir, UpdatePackage.Executable);
        var longContext = new InstallContext(InstallKind.Portable, "user", "x64", "Lite", "", "Lite-x64.zip", longDir, false);
        check(longExe.Length >= InstallMode.PortablePathLimit && !InstallMode.PortablePathAllowed(longExe) &&
              InstallMode.PortablePathAllowed(portableExe) && longContext.PortablePathTooLong,
            "InstallMode blocks portable paths at MAX_PATH before update download");
        bool longPathRejected = false;
        try {
            UpdatePackage dummy = new(new Asset("Lite-x64.zip", 1, new Uri("https://github.com/x"), new Uri("https://api.github.com/x")),
                new Asset("SHA256SUMS.txt", 1, new Uri("https://github.com/x"), new Uri("https://api.github.com/x")));
            SelfUpdate.ApplyPortable(dummy, longContext, _ => { }, (_, _) => { }, default).GetAwaiter().GetResult();
        } catch(UpdateException error) { longPathRejected = error.Code == "pathTooLong"; }
        check(longPathRejected, "Portable self-update rejects MAX_PATH folders before download or swap");
        reject(() => InstallMode.SetupArguments(user, "relative\\dir"), "InstallMode rejects relative install dirs");
        reject(() => InstallMode.SetupArguments(user, "C:\\bad\"dir"), "InstallMode rejects quotes in install dirs");
        InstallMode.ValidateReleaseAsset("CleanupStudio-2.2.0-Setup-x64.exe", user);
        reject(() => InstallMode.ValidateReleaseAsset("../evil.exe", user), "InstallMode rejects path asset names");
        reject(() => InstallMode.ValidateReleaseAsset("CleanupStudio-2.2.0-Setup-arm64.exe", user), "InstallMode rejects wrong arch asset");
        reject(() => InstallMode.ValidateReleaseAsset("Lite-x64.zip", user), "InstallMode rejects archive for installer mode");

        // Release asset selection
        var release = Release(Metadata());
        string metadataMissing = Metadata(withSetup: false);
        var setupPkg = UpdatePackage.SelectFor(release, user);
        check(setupPkg.Zip.Name == "CleanupStudio-2.2.0-Setup-x64.exe" && setupPkg.Zip.Size == 1024 && setupPkg.Sums.Name == "SHA256SUMS.txt",
            "SelectFor chooses installer asset and SHA256SUMS for installer mode");
        var liteCtx = new InstallContext(InstallKind.Portable, "user", "x64", "Lite", "", "Lite-x64.zip", userDir, false);
        check(UpdatePackage.SelectFor(release, liteCtx).Zip.Name == "Lite-x64.zip" &&
              UpdatePackage.SelectFor(release, portable).Zip.Name == "Standalone-x64.zip",
            "SelectFor chooses portable Lite/Standalone archive");
        reject(() => UpdatePackage.SelectFor(Release(metadataMissing), user), "SelectFor rejects release without setup asset");
        reject(() => UpdatePackage.SelectFor(Release(Metadata(setupSize: (161L << 20))), user), "SelectFor rejects oversized setup asset");
        reject(() => UpdatePackage.SelectFor(release, managed), "SelectFor rejects managed copy");
        reject(() => UpdatePackage.SelectFor(release with { VersionOnly = true }, user), "SelectFor rejects version-only release");

        // Archive extraction
        string zipDir = Path.Combine(binRoot, "extract");
        byte[] MakeZip(bool extra = false, bool symlink = false) {
            using var ms = new MemoryStream();
            using(var zip = new ZipArchive(ms, ZipArchiveMode.Create, true)) {
                void Add(string name, string text, int flags = 0) {
                    var e = zip.CreateEntry(name);
                    e.ExternalAttributes = flags;
                    using var w = e.Open();
                    w.Write(Encoding.UTF8.GetBytes(text));
                }
                Add("Cleanup Studio.exe", "exe-data");
                Add("LICENSE", "license-data");
                Add("packaging/licenses/third-party.txt", "license-third");
                if(extra) Add("extra.bin", "x");
                if(symlink) Add("LICENSE", "x", unchecked((int)0xa0000000));
            }
            return ms.ToArray();
        }
        using(var archive = new MemoryStream(MakeZip())) {
            UpdatePackage.ExtractToDirectory(archive, zipDir, default).GetAwaiter().GetResult();
        }
        check(File.ReadAllText(Path.Combine(zipDir, UpdatePackage.Executable)) == "exe-data" &&
              File.ReadAllText(Path.Combine(zipDir, "packaging", "licenses", "third-party.txt")) == "license-third",
            "ExtractToDirectory writes allowlisted payload files");
        string extractBad = Path.Combine(binRoot, "extract-bad");
        using(var archive = new MemoryStream(MakeZip(extra: true)))
            reject(() => UpdatePackage.ExtractToDirectory(archive, extractBad, default).GetAwaiter().GetResult(), "ExtractToDirectory rejects extra files");
        using(var archive = new MemoryStream(MakeZip(symlink: true)))
            reject(() => UpdatePackage.ExtractToDirectory(archive, extractBad, default).GetAwaiter().GetResult(), "ExtractToDirectory rejects symlink entries");

        // Portable PowerShell helper: success and rollback
        string helperRoot = Directory.CreateDirectory(Path.Combine(binRoot, "ps")).FullName;
        string successTarget = Path.Combine(helperRoot, "target-success");
        Directory.CreateDirectory(Path.Combine(successTarget, "Data"));
        File.WriteAllText(Path.Combine(successTarget, "Data", "keep.txt"), "keep");
        File.Copy(whoami, Path.Combine(successTarget, UpdatePackage.Executable), true);
        File.WriteAllText(Path.Combine(successTarget, "LICENSE"), "old-license");
        string successWork = Path.Combine(helperRoot, "helper-success-ok");
        Directory.CreateDirectory(Path.Combine(successWork, "payload"));
        File.WriteAllText(Path.Combine(successWork, "apply-update.ps1"), SelfUpdate.PortableScript, new UTF8Encoding(false));
        File.Copy(whoami, Path.Combine(successWork, "payload", UpdatePackage.Executable), true);
        File.WriteAllText(Path.Combine(successWork, "payload", "LICENSE"), "new-license");
        Directory.CreateDirectory(Path.Combine(successWork, "payload", "packaging", "licenses"));
        File.WriteAllText(Path.Combine(successWork, "payload", "packaging", "licenses", "new.txt"), "new-third");
        int RunScript(string script, string payload, string target, string id, string logDir) {
            string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var info = new ProcessStartInfo(ps) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach(string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "999999", payload, target, "Cleanup Studio.exe", "0", id, logDir }) info.ArgumentList.Add(arg);
            using var p = Process.Start(info) ?? throw new Exception("helper start");
            string err = p.StandardError.ReadToEnd();
            if(!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new Exception("helper timeout"); }
            if(err.Length > 0) Console.WriteLine("ps helper stderr: " + err);
            return p.ExitCode;
        }
        string logDir = Path.Combine(helperRoot, "logs");
        string successId = Guid.NewGuid().ToString("N");
        int code = RunScript(Path.Combine(successWork, "apply-update.ps1"), Path.Combine(successWork, "payload"), successTarget, successId, logDir);
        check(code == 0 && File.ReadAllText(Path.Combine(successTarget, "LICENSE")) == "new-license" &&
              File.Exists(Path.Combine(successTarget, "packaging", "licenses", "new.txt")) &&
              File.ReadAllText(Path.Combine(successTarget, "Data", "keep.txt")) == "keep" && !Directory.Exists(successWork),
            "Portable helper replaces allowlisted files, preserves Data and cleans its work folder");

        string rollbackTarget = Path.Combine(helperRoot, "target-rollback");
        Directory.CreateDirectory(Path.Combine(rollbackTarget, "Data"));
        File.WriteAllText(Path.Combine(rollbackTarget, "Data", "keep.txt"), "keep-rollback");
        File.Copy(whoami, Path.Combine(rollbackTarget, UpdatePackage.Executable), true);
        File.WriteAllText(Path.Combine(rollbackTarget, "LICENSE"), "old-rollback-license");
        string rollbackWork = Path.Combine(helperRoot, "helper-rollback");
        Directory.CreateDirectory(Path.Combine(rollbackWork, "payload"));
        File.WriteAllText(Path.Combine(rollbackWork, "apply-update.ps1"), SelfUpdate.PortableScript, new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(rollbackWork, "payload", UpdatePackage.Executable), new byte[] { 0x4d, 0x5a, 0, 0, 0, 0 });
        File.WriteAllText(Path.Combine(rollbackWork, "payload", "LICENSE"), "new-rollback-license");
        string rollbackId = Guid.NewGuid().ToString("N");
        int rollback = RunScript(Path.Combine(rollbackWork, "apply-update.ps1"), Path.Combine(rollbackWork, "payload"), rollbackTarget, rollbackId, logDir);
        check(rollback == 1 && File.ReadAllText(Path.Combine(rollbackTarget, "LICENSE")) == "old-rollback-license" &&
              File.ReadAllBytes(Path.Combine(rollbackTarget, UpdatePackage.Executable))[0] == 0x4d &&
              File.ReadAllText(Path.Combine(rollbackTarget, "Data", "keep.txt")) == "keep-rollback" &&
              Directory.GetFiles(logDir, "update-*").Any(f => f.Contains(rollbackId, StringComparison.Ordinal)),
            "Portable helper rolls back files and logs when new executable fails to start");
        check(RollbackCodeIsMapped(), "Update error codes map to stable UI codes");
    }

    static bool RollbackCodeIsMapped() {
        return Shell.ErrorCode(new UpdateException("checksum"), true, 1) == -32013 &&
               Shell.ErrorCode(new UpdateException("uacCancelled"), true, 1) == -32016 &&
               Shell.ErrorCode(new UpdateException("managed"), true, 1) == -32019 &&
               Shell.ErrorCode(new UpdateException("readOnly"), true, 1) == -32022 &&
               Shell.ErrorCode(new UpdateException("pathTooLong"), true, 1) == -32026 &&
               Shell.ErrorCode(new InvalidDataException(), true, 1) == -32000;
    }
}
