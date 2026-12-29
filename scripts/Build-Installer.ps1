param(
    [ValidateSet('x64','arm64','all')][string]$Architecture='all',
    [string]$ReleaseDirectory='release',
    [string]$Version,
    [string]$Iscc
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if(!$Version){
        $Version=([xml](Get-Content -Raw -LiteralPath 'Directory.Build.props')).Project.PropertyGroup.Version
    }
    if($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$'){throw "Invalid version: $Version"}
    $iss=Join-Path $root 'installer\CleanupStudio.iss'
    if(!(Test-Path -LiteralPath $iss -PathType Leaf)){throw "Inno Setup script missing: $iss"}
    $candidates=@()
    if($Iscc){$candidates+=$Iscc}
    $command=Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if($command){$candidates+=$command.Source}
    $programFilesX86=[Environment]::GetFolderPath('ProgramFilesX86')
    $programFiles=[Environment]::GetFolderPath('ProgramFiles')
    if($programFilesX86){$candidates+=Join-Path $programFilesX86 'Inno Setup 6\ISCC.exe'}
    if($programFiles){$candidates+=Join-Path $programFiles 'Inno Setup 6\ISCC.exe'}
    if($env:LOCALAPPDATA){$candidates+=Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'}
    $compiler=$candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if(!$compiler){
        throw 'Inno Setup 6 compiler (ISCC.exe) was not found. Install Inno Setup 6 or pass -Iscc <path>.'
    }
    if(!(Test-Path -LiteralPath $ReleaseDirectory)){New-Item -ItemType Directory -Force -Path $ReleaseDirectory | Out-Null}
    $release=(Resolve-Path -LiteralPath $ReleaseDirectory).Path
    $arches=if($Architecture -eq 'all'){@('x64','arm64')}else{@($Architecture)}
    foreach($arch in $arches){
        $payload=Join-Path $root "artifacts\installer\payload-$arch"
        $output=Join-Path $root "artifacts\installer\output-$arch"
        if(Test-Path -LiteralPath $payload){Remove-Item -LiteralPath $payload -Recurse -Force}
        if(Test-Path -LiteralPath $output){Remove-Item -LiteralPath $output -Recurse -Force}
        New-Item -ItemType Directory -Force -Path $payload,$output | Out-Null
        $source=Join-Path $release "Standalone-$arch\Cleanup Studio.exe"
        if(!(Test-Path -LiteralPath $source -PathType Leaf)){
            throw "Standalone-$arch payload not found: $source. Run Build.ps1 first or pass -ReleaseDirectory."
        }
        Copy-Item -LiteralPath $source -Destination (Join-Path $payload 'Cleanup Studio.exe') -Force
        $archAllowed=if($arch -eq 'x64'){'x64compatible and not arm64'}else{'arm64'}
        $archMode=if($arch -eq 'x64'){'x64compatible'}else{'arm64'}
        $arguments=@(
            '/Qp',
            "/DAppVersion=$Version",
            "/DArch=$arch",
            "/DArchAllowed=$archAllowed",
            "/DArchMode=$archMode",
            "/DPayloadDir=..\artifacts\installer\payload-$arch",
            '/DRepoRoot=..',
            "/DOutputDir=..\artifacts\installer\output-$arch",
            (Join-Path $root 'installer\CleanupStudio.iss')
        )
        $info=[Diagnostics.ProcessStartInfo]::new($compiler)
        $info.UseShellExecute=$false
        $info.WorkingDirectory=$root
        $info.CreateNoWindow=$true
        # Windows PowerShell 5.1 (used by CI) has no ProcessStartInfo.ArgumentList.
        function Quote-IsccArgument([string]$value){
            if($value -notmatch '[\s"]'){return $value}
            return '"' + (($value -replace '(\\*)"','$1$1\"') -replace '(\\+)$','$1$1') + '"'
        }
        $info.Arguments=($arguments | ForEach-Object { Quote-IsccArgument $_ }) -join ' '
        $process=[Diagnostics.Process]::Start($info)
        try {
            if(!$process.WaitForExit(300000)){
                try{$process.Kill()}catch{Write-Verbose $_}
                throw "ISCC timed out for $arch"
            }
            if($process.ExitCode -ne 0){throw "ISCC failed with exit code $($process.ExitCode) for $arch"}
        } finally {$process.Dispose()}
        $built=Join-Path $output "CleanupStudio-$Version-Setup-$arch.exe"
        if(!(Test-Path -LiteralPath $built -PathType Leaf)){throw "Expected installer not produced: $built"}
        $destination=Join-Path $release "CleanupStudio-$Version-Setup-$arch.exe"
        Copy-Item -LiteralPath $built -Destination $destination -Force
        Get-Item -LiteralPath $destination | Select-Object FullName,Length
    }
} finally {Pop-Location}
