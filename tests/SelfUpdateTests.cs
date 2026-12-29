using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CleanupStudio;

internal static class SelfUpdateTests {
    sealed class FakeUpdateHandler(Dictionary<string, byte[]> payloads) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            string path = request.RequestUri?.AbsolutePath ?? "";
            foreach(var kv in payloads) {
                if(path.EndsWith("/" + kv.Key, StringComparison.OrdinalIgnoreCase)) {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                        Content = new ByteArrayContent(kv.Value)
                    });
                }
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    static byte[] SyntheticSingleFileBundle(bool standalone) {
        byte[] config = Encoding.UTF8.GetBytes(standalone
            ? """{"runtimeOptions":{"includedFrameworks":[]}}"""
            : """{"runtimeOptions":{"frameworks":[]}}""");
        byte[] sig = Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE");
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, true);
        // DOS header (64 bytes) with PE offset at 60 -> 64
        w.Write((ushort)0x5a4d);
        w.Write(new byte[58]);
        w.Write((uint)64);
        // PE signature + Machine x64 (0x8664)
        w.Write((uint)0x4550);
        w.Write((ushort)0x8664);
        // Bundle header starts right after sig placeholder
        long placeholderPos = ms.Position;
        w.Write((long)0); // bundle header offset (patched below)
        w.Write(sig);
        long bundleHeaderOffset = ms.Position;
        ms.Position = placeholderPos;
        w.Write(bundleHeaderOffset);
        ms.Position = bundleHeaderOffset;
        // .NET single-file v6 header
        w.Write((ulong)6); // major=6, minor=0
        w.Write(0);        // file count
        w.Write((byte)1);  // bundle id length
        w.Write((byte)'x');
        w.Write(new byte[16]); // deps offset + size
        long configOffsetPos = ms.Position;
        w.Write((long)0);
        w.Write((long)config.Length);
        long configOffset = ms.Position;
        w.Write(config);
        ms.Position = configOffsetPos;
        w.Write(configOffset);
        return ms.ToArray();
    }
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

        string rollbackTarget = Path.Combine(helperRoot, "откат с пробелами");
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
        string rollbackLog = Path.Combine(logDir, $"update-{rollbackId}.txt");
        UpdateSwap.PruneStaleArtifacts(rollbackTarget, helperRoot, TimeSpan.Zero);
        check(!Directory.Exists(rollbackWork) && File.ReadAllText(rollbackLog).Contains("Update failed:") &&
              !File.ReadAllText(rollbackLog).Contains(helperRoot) &&
              !Directory.EnumerateFiles(rollbackTarget, "*.tmp").Any(), "Rollback log survives cleanup without disclosing paths");
        check(RollbackCodeIsMapped(), "Update error codes map to stable UI codes");

        // Regression tests: false-positive Scoop path, drive root escaping, E2E ApplyInstaller & ApplyPortable
        check(UpdatePackage.Manager(@"D:\Apps\cleanup-studio\Cleanup Studio.exe") == "" &&
              UpdatePackage.Manager(@"C:\Users\x\scoop\apps\cleanup-studio\current\Cleanup Studio.exe") == "scoop update cleanup-studio",
            "UpdatePackage.Manager ignores generic apps\\cleanup-studio folders outside Scoop");
        check(InstallMode.SetupArguments(user, @"D:\").Contains(@"/DIR=D:\") &&
              InstallMode.SetupCommandLine(user, @"D:\").Contains("/DIR=\"D:\\\\\""),
            "InstallMode preserves drive-root trailing slash and escapes quotes properly");

        // End-to-end ApplyInstaller: setup.exe MUST remain on disk at Process.Start and emit verify SHA-256 stage
        byte[] fakeSetup = new byte[512];
        fakeSetup[0] = (byte)'M'; fakeSetup[1] = (byte)'Z';
        string setupHash = Convert.ToHexString(SHA256.HashData(fakeSetup)).ToLowerInvariant();
        string setupAssetName = "CleanupStudio-2.2.0-Setup-x64.exe";
        string setupSums = $"{setupHash}  {setupAssetName}\n";
        var installerPkg = new UpdatePackage(
            new Asset(setupAssetName, fakeSetup.Length, new Uri("https://github.com/youuma1/cleanup-studio/releases/download/v2.2.0/" + setupAssetName), new Uri("https://api.github.com/repos/youuma1/cleanup-studio/releases/assets/10")),
            new Asset("SHA256SUMS.txt", setupSums.Length, new Uri("https://github.com/youuma1/cleanup-studio/releases/download/v2.2.0/SHA256SUMS.txt"), new Uri("https://api.github.com/repos/youuma1/cleanup-studio/releases/assets/11")));
        var installerStages = new List<(string Stage, string Detail)>();
        string launchedSetupPath = null;
        bool setupExistedAtLaunch = false;
        string installerTempDir = null;
        using(var handler = new FakeUpdateHandler(new Dictionary<string, byte[]> {
            [setupAssetName] = fakeSetup,
            ["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(setupSums)
        })) {
            SelfUpdate.ApplyInstaller(installerPkg, user, _ => { }, (s, d) => installerStages.Add((s, d)), default, handler, info => {
                launchedSetupPath = info.FileName;
                setupExistedAtLaunch = File.Exists(info.FileName) && new FileInfo(info.FileName).Length == fakeSetup.Length;
                installerTempDir = Path.GetDirectoryName(info.FileName);
                return info.ArgumentList.Contains("/VERYSILENT") && info.ArgumentList.Contains("/CLEANUPRELAUNCH=1");
            }).GetAwaiter().GetResult();
        }
        try {
            check(setupExistedAtLaunch && launchedSetupPath != null &&
                  installerStages.Any(x => x.Stage == "download") &&
                  installerStages.Any(x => x.Stage == "verify" && x.Detail.Equals(setupHash, StringComparison.OrdinalIgnoreCase)) &&
                  installerStages.Any(x => x.Stage == "prepare") &&
                  installerStages.Any(x => x.Stage == "restart"),
                "ApplyInstaller keeps setup.exe on disk for launch and reports download/verify/prepare/restart stages");
        } finally {
            if(installerTempDir != null && Directory.Exists(installerTempDir)) Directory.Delete(installerTempDir, true);
        }

        using(var refusal=new FakeUpdateHandler(new Dictionary<string,byte[]>{
            [setupAssetName]=fakeSetup, ["SHA256SUMS.txt"]=Encoding.UTF8.GetBytes(setupSums)
        })){
            string refused=null;
            bool cancelled=false;
            try {
                SelfUpdate.ApplyInstaller(installerPkg,user,_=>{},(_,_)=>{},default,refusal,info=>{
                    refused=Path.GetDirectoryName(info.FileName);
                    throw new System.ComponentModel.Win32Exception(1223);
                }).GetAwaiter().GetResult();
            } catch(UpdateException e){cancelled=e.Code=="uacCancelled";}
            check(cancelled&&refused!=null&&!Directory.Exists(refused),"Setup refusal 1223 removes the staged installer");
        }

        // End-to-end ApplyPortable: accepts valid .zip without PE-checking zip, sets WorkingDirectory to temp, cleans ReadOnly targets
        byte[] syntheticLiteExe = SyntheticSingleFileBundle(standalone: false);
        byte[] portableZipBytes;
        using(var ms = new MemoryStream()) {
            using(var z = new ZipArchive(ms, ZipArchiveMode.Create, true)) {
                var e1 = z.CreateEntry(UpdatePackage.Executable);
                using(var s = e1.Open()) s.Write(syntheticLiteExe);
                var e2 = z.CreateEntry("LICENSE");
                using(var s = e2.Open()) s.Write(Encoding.UTF8.GetBytes("v2.2.0-license"));
            }
            portableZipBytes = ms.ToArray();
        }
        string zipHash = Convert.ToHexString(SHA256.HashData(portableZipBytes)).ToLowerInvariant();
        string zipSums = $"{zipHash}  Lite-x64.zip\n";
        var e2ePortableDir = Directory.CreateDirectory(Path.Combine(binRoot, "e2e-portable")).FullName;
        File.WriteAllBytes(Path.Combine(e2ePortableDir, UpdatePackage.Executable), syntheticLiteExe);
        string roLicense = Path.Combine(e2ePortableDir, "LICENSE");
        File.WriteAllText(roLicense, "old-ro-license");
        File.SetAttributes(roLicense, FileAttributes.ReadOnly);
        var e2ePortableCtx = new InstallContext(InstallKind.Portable, "user", "x64", "Lite", "", "Lite-x64.zip", e2ePortableDir, false);
        var e2ePortablePkg = new UpdatePackage(
            new Asset("Lite-x64.zip", portableZipBytes.Length, new Uri("https://github.com/youuma1/cleanup-studio/releases/download/v2.2.0/Lite-x64.zip"), new Uri("https://api.github.com/repos/youuma1/cleanup-studio/releases/assets/20")),
            new Asset("SHA256SUMS.txt", zipSums.Length, new Uri("https://github.com/youuma1/cleanup-studio/releases/download/v2.2.0/SHA256SUMS.txt"), new Uri("https://api.github.com/repos/youuma1/cleanup-studio/releases/assets/21")));
        foreach(string mode in new[]{"target","temp","cancel","prepare","duplicate"}) {
            using var cancel = new CancellationTokenSource();
            using var fake = new FakeUpdateHandler(new Dictionary<string, byte[]> {
                ["Lite-x64.zip"] = portableZipBytes,
                ["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(mode=="duplicate" ? zipSums+zipSums : zipSums)
            });
            var pkg = mode=="duplicate" ? e2ePortablePkg with { Sums=e2ePortablePkg.Sums with {Size=zipSums.Length*2} } : e2ePortablePkg;
            string work=null;
            bool launched=false, expected=false;
            try {
                SelfUpdate.ApplyPortable(pkg,e2ePortableCtx, n=>{if(n>0&&mode=="cancel")cancel.Cancel();},
                    (stage,_)=>{if(stage=="prepare"&&mode=="prepare")cancel.Cancel();},cancel.Token,fake,
                    _=>launched=true, path=>{
                        if(path==e2ePortableDir)return mode=="target"?0:long.MaxValue;
                        work=path;
                        return mode=="temp"?0:long.MaxValue;
                    }).GetAwaiter().GetResult();
            } catch(OperationCanceledException) { expected=mode is "cancel" or "prepare"; }
              catch(UpdateException e) { expected=e.Code==(mode=="duplicate"?"checksum":"disk"); }
            check(expected&&!launched&&work!=null&&!Directory.Exists(work)&&File.ReadAllText(roLicense)=="old-ro-license",
                "Portable failure before launch leaves no staging or target changes: "+mode);
        }
        string helperWorkDir = null;
        string helperWorkingDir = null;
        using(var handler = new FakeUpdateHandler(new Dictionary<string, byte[]> {
            ["Lite-x64.zip"] = portableZipBytes,
            ["SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(zipSums)
        })) {
            SelfUpdate.ApplyPortable(e2ePortablePkg, e2ePortableCtx, _ => { }, (_, _) => { }, default, handler, info => {
                helperWorkingDir = info.WorkingDirectory;
                int fileIdx = info.ArgumentList.IndexOf("-File");
                if(fileIdx >= 0 && fileIdx + 1 < info.ArgumentList.Count)
                    helperWorkDir = Path.GetDirectoryName(info.ArgumentList[fileIdx + 1]);
                return helperWorkDir != null && File.Exists(Path.Combine(helperWorkDir, "payload", UpdatePackage.Executable));
            }).GetAwaiter().GetResult();
        }
        try {
            bool wdOutsideWork = !string.IsNullOrEmpty(helperWorkingDir) && helperWorkDir != null &&
                !helperWorkingDir.TrimEnd('\\').Equals(helperWorkDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            check(wdOutsideWork, "ApplyPortable extracts ZIP, verifies extracted PE variant, and launches helper outside temp work dir");
            // Replace payload exe with runnable whoami so live PS helper can verify ReadOnly LICENSE overwrite & $Work deletion
            File.Copy(whoami, Path.Combine(helperWorkDir, "payload", UpdatePackage.Executable), true);
            int roExit = RunScript(Path.Combine(helperWorkDir, "apply-update.ps1"), Path.Combine(helperWorkDir, "payload"), e2ePortableDir, Guid.NewGuid().ToString("N"), logDir);
            check(roExit == 0 && File.ReadAllText(roLicense) == "v2.2.0-license" && !Directory.Exists(helperWorkDir),
                "Portable helper clears ReadOnly attribute on target files and deletes its temp work folder");
        } finally {
            if(File.Exists(roLicense)) File.SetAttributes(roLicense, FileAttributes.Normal);
            if(helperWorkDir != null && Directory.Exists(helperWorkDir)) Directory.Delete(helperWorkDir, true);
        }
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
