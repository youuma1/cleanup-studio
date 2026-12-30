using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Net.Http;

namespace CleanupStudio;

internal sealed class UpdateException : Exception {
    internal readonly string Code;
    internal UpdateException(string code, Exception inner = null) : base(code, inner) => Code = code;
}

internal static class SelfUpdate {
    const string Exe = UpdatePackage.Executable;

    internal static string TempDir(Guid id) => Path.Combine(Path.GetTempPath(), "CleanupUpdate-" + id.ToString("N"));

    static void RequireSpace(string path, long needed, Func<string,long> available = null) {
        try {
            string root = Path.GetPathRoot(Path.GetFullPath(path));
            if(string.IsNullOrEmpty(root))return;
            long free = available?.Invoke(path) ?? new DriveInfo(root).AvailableFreeSpace;
            if(needed > 0 && free < needed)throw new UpdateException("disk");
        } catch(Exception error) when(error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) {
            Debug.WriteLine("Update space check: " + error.GetType().Name);
        }
    }

    static void Cleanup(string dir) {
        try {
            if(!Directory.Exists(FileGuard.NativePath(dir)))return;
            FileGuard.ValidateSettingsDirectory(dir);
            Directory.Delete(FileGuard.NativePath(dir), true);
        } catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception) {
            Debug.WriteLine("Update cleanup: " + error.GetType().Name);
        }
    }

    static void WrapIo(Exception error) {
        if(error is OperationCanceledException)throw error;
        if(error is UpdateException)throw error;
        if(error is TimeoutException)throw new UpdateException("network", error);
        if(error is PathTooLongException)throw new UpdateException("pathTooLong", error);
        if(error is Win32Exception native) {
            if(native.NativeErrorCode == 1223)throw new UpdateException("uacCancelled", error);
            if(native.NativeErrorCode is 5 or 740)throw new UpdateException("adminRequired", error);
            if(native.NativeErrorCode is 39 or 112)throw new UpdateException("disk", error);
            if(native.NativeErrorCode is 32 or 33)throw new UpdateException("busy", error);
            if(native.NativeErrorCode == 206)throw new UpdateException("pathTooLong", error);
            throw new UpdateException("installFailed", error);
        }
        if(error is IOException io && error is not FileNotFoundException) {
            int code = io.HResult & 0xFFFF;
            if(code is 39 or 112)throw new UpdateException("disk", error);
            if(code is 32 or 33)throw new UpdateException("busy", error);
            if(code == 206)throw new UpdateException("pathTooLong", error);
            throw new UpdateException("network", error);
        }
        if(error is HttpRequestException)throw new UpdateException("network", error);
        if(error is InvalidDataException)throw new UpdateException("checksum", error);
        if(error is UnauthorizedAccessException)throw new UpdateException("adminRequired", error);
        throw new UpdateException("installFailed", error);
    }

    internal static async Task ApplyInstaller(UpdatePackage plan, InstallContext context, Action<long> progress, Action<string, string> stage, CancellationToken token, HttpMessageHandler handler = null, Func<ProcessStartInfo, bool> starter = null) {
        if(!context.IsInstaller || plan == null)throw new UpdateException("installFailed");
        string baseDir = context.AppDir;
        if(string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathFullyQualified(baseDir) || !Directory.Exists(FileGuard.NativePath(baseDir)))
            throw new UpdateException("changed");
        var id = Guid.NewGuid();
        string dir = TempDir(id);
        string setup = Path.Combine(dir, "setup.exe");
        RequireSpace(dir, plan.Zip.Size + (32L << 20));
        RequireSpace(baseDir, plan.Zip.Size);
        bool launched=false;
        try {
            FileGuard.CreateSettingsDirectory(dir);
            FileGuard.ValidateSettingsDirectory(dir);
            using(var handle = FileGuard.CreateExclusiveNewFile(setup))
            using(var file = new FileStream(handle, FileAccess.ReadWrite)) {
                await plan.Download(file, progress, token, handler, s => stage(s, ""), hash => stage("verify", hash)).ConfigureAwait(false);
                file.Position = 0;
                Span<byte> magic = stackalloc byte[2];
                if(file.Read(magic) != 2 || magic[0] != (byte)'M' || magic[1] != (byte)'Z')
                    throw new InvalidDataException();
                file.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            stage("prepare", "");
            token.ThrowIfCancellationRequested();
            bool elevate = InstallMode.NeedsRunAs(context);
            var info = new ProcessStartInfo(setup) {
                WorkingDirectory = Path.GetTempPath(), UseShellExecute = elevate, CreateNoWindow = !elevate,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if(elevate) {
                info.Verb = "runas";
                info.Arguments = InstallMode.SetupCommandLine(context, baseDir);
            } else {
                foreach(string arg in InstallMode.SetupArguments(context, baseDir))info.ArgumentList.Add(arg);
            }
            if(starter != null) {
                if(!starter(info))throw new UpdateException("installFailed");
            } else {
                using var child = Process.Start(info) ?? throw new UpdateException("installFailed");
            }
            launched=true;
            stage("restart", "");
        } catch(Exception error) {
            if(!launched)Cleanup(dir);
            WrapIo(error);
        }
    }

    internal static async Task ApplyPortable(UpdatePackage plan, InstallContext context, Action<long> progress, Action<string, string> stage, CancellationToken token, HttpMessageHandler handler = null, Func<ProcessStartInfo, bool> starter = null, Func<string,long> available = null) {
        if(!context.IsPortable)throw new UpdateException("installFailed");
        string baseDir = context.AppDir;
        if(string.IsNullOrWhiteSpace(baseDir) || !Path.IsPathFullyQualified(baseDir))throw new UpdateException("installFailed");
        string targetExe = Path.Combine(baseDir, Exe);
        if(!InstallMode.PortablePathAllowed(targetExe))throw new UpdateException("pathTooLong");
        if(plan == null)throw new UpdateException("installFailed");
        if(!UpdateSwap.Writable(targetExe))throw new UpdateException(context.NeedsAdmin ? "busy" : "readOnly");
        var id = Guid.NewGuid();
        string dir = TempDir(id);
        string archive = Path.Combine(dir, "update.zip"), payload = Path.Combine(dir, "payload"), helper = Path.Combine(dir, "apply-update.ps1");
        RequireSpace(dir, plan.Zip.Size + (1L << 20), available);
        bool launched = false;
        try {
            FileGuard.CreateSettingsDirectory(dir);
            FileGuard.ValidateSettingsDirectory(dir);
            long expanded = 0, backup = 0;
            string baseRoot = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using(var handle = FileGuard.CreateExclusiveNewFile(archive))
            using(var file = new FileStream(handle, FileAccess.ReadWrite)) {
                FileGuard.DeleteOpenHandle(handle);
                await plan.Download(file, progress, token, handler, s => stage(s, ""), hash => stage("verify", hash)).ConfigureAwait(false);
                file.Position = 0;
                token.ThrowIfCancellationRequested();
                stage("prepare", "");
                await UpdatePackage.ExtractToDirectory(file, payload, token, entries => {
                    foreach(var entry in entries) {
                        string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string full = Path.GetFullPath(Path.Combine(baseDir, relative));
                        if(!full.StartsWith(baseRoot, StringComparison.OrdinalIgnoreCase) || full == baseRoot)throw new InvalidDataException();
                        var target = new FileInfo(full);
                        if(target.Exists)backup = checked(backup + target.Length);
                        expanded += entry.Length;
                    }
                    RequireSpace(dir, checked(backup + expanded + (1L << 20)), available);
                }).ConfigureAwait(false);
            }
            // Extraction already occupies TEMP. Allow a full staged copy on the target volume.
            bool sameVolume = string.Equals(Path.GetPathRoot(dir), Path.GetPathRoot(baseDir), StringComparison.OrdinalIgnoreCase);
            RequireSpace(baseDir, checked(expanded + (sameVolume ? backup : 0) + (1L << 20)), available);
            using(var extracted = FileGuard.OpenRegularRead(Path.Combine(payload, Exe), true)) {
                if(UpdatePackage.Variant(extracted.Stream) != context.ArchiveVariant)throw new InvalidDataException();
            }
            File.WriteAllText(helper, PortableScript, new UTF8Encoding(true));
            string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if(!File.Exists(powershell))throw new InvalidOperationException();
            string logDir = AppSettings.AppDataDirectory(Workflow.Local);
            var info = new ProcessStartInfo(powershell) {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetTempPath()
            };
            foreach(string arg in new[] {
                "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helper,
                Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                payload, baseDir, Exe, AppSettings.IsPortable ? "1" : "0", id.ToString("N"), logDir
            }) info.ArgumentList.Add(arg);
            token.ThrowIfCancellationRequested();
            if(starter != null) {
                if(!starter(info))throw new UpdateException("installFailed");
            } else {
                using var child = Process.Start(info) ?? throw new UpdateException("installFailed");
            }
            launched = true;
            stage("restart", "");
        } catch(Exception error) {
            if(!launched)Cleanup(dir);
            WrapIo(error);
        }
    }

    internal const string PortableScript = """
param(
    [int]$ParentPid,
    [string]$PayloadDir,
    [string]$TargetDir,
    [string]$ExeName,
    [int]$Portable,
    [string]$UpdateId,
    [string]$LogDir
)
$ErrorActionPreference = 'Stop'
if ($ParentPid -le 0 -or $UpdateId -notmatch '^[0-9a-f]{32}$' -or $ExeName -ne 'Cleanup Studio.exe' -or
    -not [IO.Path]::IsPathRooted($PayloadDir) -or -not [IO.Path]::IsPathRooted($TargetDir) -or $LogDir -eq '') { exit 2 }
function LongPath([string]$Path) {
    if ($Path.StartsWith('\\?\')) { return $Path }
    return '\\?\' + $Path
}
$Work = Split-Path -Parent $PSCommandPath
$Backup = Join-Path $Work 'backup'
$Payload = $PayloadDir
$TargetExe = Join-Path $TargetDir $ExeName
$LogFile = Join-Path $LogDir ('update-' + $UpdateId + '.txt')
function Write-Log([string]$Text) {
    try {
        [IO.Directory]::CreateDirectory((LongPath $LogDir)) | Out-Null
        [IO.File]::WriteAllText((LongPath $LogFile), $Text, [Text.Encoding]::UTF8)
    } catch { }
}
function Assert-RegularPath([string]$Path) {
    while ($Path) {
        $Long = LongPath $Path
        if (([IO.Directory]::Exists($Long) -or [IO.File]::Exists($Long)) -and
            ([IO.File]::GetAttributes($Long) -band [IO.FileAttributes]::ReparsePoint)) { throw 'redirected path' }
        $Path = [IO.Path]::GetDirectoryName($Path)
    }
}
function Remove-Work([string]$Path) {
    try {
        foreach ($Sub in 'payload','backup') {
            $Root = Join-Path $Path $Sub
            foreach ($Rel in $Files) {
                $File = Join-Path $Root $Rel
                Assert-RegularPath $File
                $Long = LongPath $File
                if ([IO.File]::Exists($Long)) {
                    [IO.File]::SetAttributes($Long, [IO.FileAttributes]::Normal)
                    [IO.File]::Delete($Long)
                }
            }
            foreach ($Dir in (Join-Path $Root 'packaging\licenses'),(Join-Path $Root 'packaging'),$Root) {
                Assert-RegularPath $Dir
                if ([IO.Directory]::Exists((LongPath $Dir))) { [IO.Directory]::Delete((LongPath $Dir)) }
            }
        }
        [IO.File]::Delete((LongPath $PSCommandPath))
        [IO.Directory]::Delete((LongPath $Path))
    } catch { }
}
function Copy-Retry([string]$Source, [string]$Destination) {
    Assert-RegularPath $Source
    Assert-RegularPath $Destination
    $SrcLong = LongPath $Source
    $DstLong = LongPath $Destination
    [IO.Directory]::CreateDirectory((LongPath (Split-Path -Parent $Destination))) | Out-Null
    $Stage = $DstLong + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::Copy($SrcLong, $Stage, $false)
        for ($i = 0; $i -lt 40; $i++) {
            try {
                if ([IO.File]::Exists($DstLong)) {
                    $Attr = [IO.File]::GetAttributes($DstLong)
                    $ReadOnly = $Attr -band [IO.FileAttributes]::ReadOnly
                    if ($ReadOnly) { [IO.File]::SetAttributes($DstLong, $Attr -band (-bnot [IO.FileAttributes]::ReadOnly)) }
                    try { [IO.File]::Replace($Stage, $DstLong, [NullString]::Value) }
                    catch {
                        if ($ReadOnly) { [IO.File]::SetAttributes($DstLong, $Attr) }
                        throw
                    }
                } else { [IO.File]::Move($Stage, $DstLong) }
                return
            } catch {
                if ($i -eq 39 -or ($_.Exception.GetBaseException().HResult -band 65535) -notin 32,33,5) { throw }
                Start-Sleep -Milliseconds (150 + $i * 50)
            }
        }
    } finally {
        if ([IO.File]::Exists($Stage)) {
            [IO.File]::SetAttributes($Stage, [IO.FileAttributes]::Normal)
            [IO.File]::Delete($Stage)
        }
    }
}
function Start-App([string]$ExePath, [string[]]$Extra) {
    $Flags = @()
    if ($Portable -eq 1) { $Flags += '--portable' }
    if ($Extra) { $Flags += $Extra }
    $Info = New-Object System.Diagnostics.ProcessStartInfo
    $Info.FileName = $ExePath
    $Info.WorkingDirectory = $TargetDir
    $Info.UseShellExecute = $false
    $Info.CreateNoWindow = $false
    $Info.Arguments = ($Flags -join ' ')
    $Process = [System.Diagnostics.Process]::Start($Info)
    if ($null -eq $Process) { throw 'start failed' }
    try {
        if ($Process.WaitForExit(6000) -and $Process.ExitCode -ne 0) { throw ('exit ' + $Process.ExitCode) }
    } finally { $Process.Dispose() }
}
function Get-RelativeFiles([string]$Root) {
    foreach ($Rel in $ExeName,'LICENSE','THIRD-PARTY-NOTICES.md') {
        if ([IO.File]::Exists((LongPath (Join-Path $Root $Rel)))) { $Rel }
    }
    $Licenses = LongPath (Join-Path $Root 'packaging\licenses')
    if ([IO.Directory]::Exists($Licenses)) {
        foreach ($File in [IO.Directory]::GetFiles($Licenses)) {
            $Name = [IO.Path]::GetFileName($File)
            if ($Name -cmatch '^[A-Za-z0-9-]+\.txt$') { 'packaging\licenses\' + $Name }
        }
    }
}
$Files = @()
$Copied = @()
try {
    $Parent = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
    if ($Parent -and -not $Parent.WaitForExit(60000)) { exit 2 }
    Start-Sleep -Milliseconds 250
    Assert-RegularPath (Join-Path $Payload 'packaging\licenses')
    $Files = @(Get-RelativeFiles $Payload)
    if ($Files -notcontains $ExeName) { throw 'payload executable missing' }
    if (-not [IO.File]::Exists((LongPath $TargetExe))) { throw 'target executable missing' }
    foreach ($Rel in $Files) {
        $Destination = Join-Path $TargetDir $Rel
        Assert-RegularPath $Destination
        if ([IO.File]::Exists((LongPath $Destination))) { Copy-Retry $Destination (Join-Path $Backup $Rel) }
    }
    foreach ($Rel in $Files) {
        Copy-Retry (Join-Path $Payload $Rel) (Join-Path $TargetDir $Rel)
        $Copied += $Rel
    }
    [void](Start-App $TargetExe @())
    Remove-Work $Work
    exit 0
} catch {
    $Failure = $_.Exception.GetBaseException()
    $ErrorText = 'Update failed: ' + $Failure.GetType().Name + ' (' + $Failure.HResult + ')'
    Write-Log $ErrorText
    if ($Copied.Count -eq 0) {
        if ([IO.File]::Exists((LongPath $TargetExe))) {
            try { [void](Start-App $TargetExe @('--update-rolled-back', $UpdateId)) }
            catch { $ErrorText = $ErrorText + "`r`nRelaunch failed: " + $_.Exception.GetBaseException().HResult }
        }
        Write-Log ('Update could not start: ' + $ErrorText)
        Remove-Work $Work
        exit 2
    }
    $RollbackOk = $true
    try {
        foreach ($Rel in $Copied) {
            $Destination = Join-Path $TargetDir $Rel
            $Saved = Join-Path $Backup $Rel
            if ([IO.File]::Exists((LongPath $Saved))) {
                Copy-Retry $Saved $Destination
            } elseif ([IO.File]::Exists((LongPath $Destination))) {
                [IO.File]::Delete((LongPath $Destination))
            }
        }
        if ([IO.File]::Exists((LongPath $TargetExe))) {
            try { [void](Start-App $TargetExe @('--update-rolled-back', $UpdateId)) }
            catch { $ErrorText = $ErrorText + "`r`nRelaunch failed: " + $_.Exception.GetBaseException().HResult }
        }
    } catch {
        $RollbackOk = $false
        $ErrorText = $ErrorText + "`r`nRollback failed: " + $_.Exception.GetBaseException().HResult
    }
    Write-Log $ErrorText
    if ($RollbackOk) {
        Remove-Work $Work
        exit 1
    }
    exit 3
}
""";
}
