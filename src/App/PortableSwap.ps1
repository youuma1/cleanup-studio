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