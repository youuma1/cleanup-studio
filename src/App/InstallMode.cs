using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio;

internal enum InstallKind { Portable, Installer, Managed }

internal sealed record InstallContext(
    InstallKind Kind, string Scope, string Arch, string Flavor,
    string Command, string ArchiveVariant, string AppDir, bool NeedsAdmin) {
    internal bool IsPortable => Kind == InstallKind.Portable;
    internal bool IsInstaller => Kind == InstallKind.Installer;
    internal bool IsManaged => Kind == InstallKind.Managed;
    internal bool PortablePathTooLong => IsPortable &&
        (string.IsNullOrWhiteSpace(AppDir) || !InstallMode.PortablePathAllowed(Path.Combine(AppDir, UpdatePackage.Executable)));
}

internal static class InstallMode {
    internal const string AppId = "{8F3D2B9A-7C4E-4E7B-9A2D-6C1E5B4F7A11}";
    internal const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppId + "_is1";
    internal const string MarkerName = "install-info.json";

    static bool SameDir(string a, string b) {
        try {
            if(string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))return false;
            return string.Equals(Path.GetFullPath(FileGuard.StripExtendedPrefix(a)).TrimEnd('\\'),
                Path.GetFullPath(FileGuard.StripExtendedPrefix(b)).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        } catch(Exception error) when(error is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    static void DetectBinary(string exePath, out string arch, out string flavor) {
        arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        flavor = "Standalone";
        try {
            using var file = FileGuard.OpenRegularRead(exePath, true);
            string variant = UpdatePackage.Variant(file.Stream);
            flavor = variant.StartsWith("Standalone-", StringComparison.Ordinal) ? "Standalone" : "Lite";
            arch = variant.Contains("arm64", StringComparison.Ordinal) ? "arm64" : "x64";
        } catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception) {
            System.Diagnostics.Debug.WriteLine("InstallMode binary: " + error.GetType().Name);
        }
    }

    static bool TryMarker(string baseDir, out string scope, out string arch, out string flavor) {
        scope = arch = flavor = null;
        string path = Path.Combine(baseDir, MarkerName);
        try {
            if(!File.Exists(path))return false;
            using var file = FileGuard.OpenRegularRead(path);
            if(file.Stream.Length is <= 0 or > 8192)return false;
            using var doc = JsonDocument.Parse(file.Stream);
            var root = doc.RootElement;
            if(root.ValueKind != JsonValueKind.Object)return false;
            string mode = root.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "";
            string id = root.TryGetProperty("appId", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
            if(mode != "installer" || (id.Length > 0 && id != AppId))return false;
            string rawScope = root.TryGetProperty("scope", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "";
            string rawArch = root.TryGetProperty("arch", out var ar) && ar.ValueKind == JsonValueKind.String ? ar.GetString() : "";
            string rawFlavor = root.TryGetProperty("flavor", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : "";
            scope = rawScope == "machine" ? "machine" : "user";
            arch = rawArch is "x64" or "arm64" ? rawArch : null;
            flavor = rawFlavor is "Standalone" or "Lite" ? rawFlavor : null;
            return true;
        } catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) {
            System.Diagnostics.Debug.WriteLine("InstallMode marker: " + error.GetType().Name);
            return false;
        }
    }

    static bool TryRegistry(string baseDir, out string scope) {
        scope = null;
        foreach(var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach(var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 }) {
            try {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(UninstallKey);
                string location = Convert.ToString(key?.GetValue("InstallLocation"), System.Globalization.CultureInfo.InvariantCulture);
                if(key != null && SameDir(location, baseDir)) {
                    scope = hive == RegistryHive.CurrentUser ? "user" : "machine";
                    return true;
                }
            } catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) {
                System.Diagnostics.Debug.WriteLine("InstallMode registry: " + error.GetType().Name);
            }
        }
        return false;
    }

    internal static InstallContext Detect(string exePath = null, string baseDir = null, Func<bool> isElevated = null, Func<string, bool> writable = null) {
        exePath = string.IsNullOrWhiteSpace(exePath) ? Environment.ProcessPath ?? "" : exePath;
        baseDir = string.IsNullOrWhiteSpace(baseDir) ? Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory : baseDir;
        DetectBinary(exePath, out string isArch, out string isFlavor);
        string command = exePath.Length > 0 ? UpdatePackage.Manager(exePath) : "";
        if(command.Length > 0)
            return new(InstallKind.Managed, "managed", isArch, isFlavor, command, "", baseDir, false);
        string variant = $"{isFlavor}-{isArch}.zip";
        bool Elevated() {
            try { return (isElevated ?? SystemStorageAnalyzer.IsElevated)(); }
            catch(Exception error) when(error is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { return false; }
        }
        bool Writable() => exePath.Length > 0 && (writable ?? UpdateSwap.Writable)(exePath);
        if(TryMarker(baseDir, out string scope, out string arch, out string flavor) || TryRegistry(baseDir, out scope)) {
            arch ??= isArch;
            flavor ??= isFlavor;
            bool canWrite = Writable();
            return new(InstallKind.Installer, scope, arch, flavor, "", "", baseDir, (scope == "machine" && !Elevated()) || !canWrite);
        }
        return new(InstallKind.Portable, "user", isArch, isFlavor, "", variant, baseDir, !Writable());
    }

    internal static string AssetName(string latestVersion, InstallContext context) {
        if(context.IsManaged)throw new InvalidOperationException();
        if(context.IsInstaller) {
            if(context.Arch is not ("x64" or "arm64") || !Version.TryParse(latestVersion, out var version) || version.Revision >= 0)
                throw new InvalidDataException();
            return $"CleanupStudio-{version.ToString(3)}-Setup-{context.Arch}.exe";
        }
        if(context.ArchiveVariant is not ("Lite-x64.zip" or "Lite-arm64.zip" or "Standalone-x64.zip" or "Standalone-arm64.zip"))
            throw new InvalidDataException();
        return context.ArchiveVariant;
    }

    static string NormalizeInstallDir(string baseDir) {
        string trimmed = baseDir.TrimEnd('\\');
        return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + "\\" : trimmed;
    }

    internal static string[] SetupArguments(InstallContext context, string baseDir) {
        if(!context.IsInstaller || string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathFullyQualified(baseDir) ||
            baseDir.Any(c => c is '"' or '\r' or '\n' or '\0'))
            throw new InvalidDataException();
        return [
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CLOSEAPPLICATIONS",
            "/CLEANUPRELAUNCH=1",
            context.Scope == "machine" ? "/ALLUSERS" : "/CURRENTUSER",
            "/DIR=" + NormalizeInstallDir(baseDir)
        ];
    }

    internal static string SetupCommandLine(InstallContext context, string baseDir) {
        var args = SetupArguments(context, baseDir);
        var quoted = new string[args.Length];
        for(int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if(arg.StartsWith("/DIR=", StringComparison.Ordinal)) {
                string dir = arg[5..];
                if(dir.EndsWith('\\'))dir += "\\";
                quoted[i] = "/DIR=\"" + dir + "\"";
            } else {
                quoted[i] = arg;
            }
        }
        return string.Join(" ", quoted);
    }

    internal static bool NeedsRunAs(InstallContext context) => context.IsInstaller && context.Scope == "machine";

    // PowerShell 5.1 cannot start an executable whose path reaches MAX_PATH (error 206).
    internal const int PortablePathLimit = 260;
    internal static bool PortablePathAllowed(string exePath) =>
        !string.IsNullOrEmpty(exePath) && exePath.Length < PortablePathLimit;

    internal static void ValidateReleaseAsset(string name, InstallContext context) {
        if(string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException();
        if(context.IsInstaller ? !(name.StartsWith("CleanupStudio-", StringComparison.Ordinal) && name.EndsWith("-Setup-" + context.Arch + ".exe", StringComparison.Ordinal))
            : name != context.ArchiveVariant) throw new InvalidDataException();
    }
}
