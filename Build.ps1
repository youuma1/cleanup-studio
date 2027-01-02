param([ValidateSet('win-x64','win-arm64','all')][string]$Runtime='win-x64',
      [string]$ReleaseDirectory,[switch]$BuildInstallers,[string]$Iscc)
$ErrorActionPreference='Stop'
if(!$ReleaseDirectory){
    $ReleaseDirectory=Join-Path $PSScriptRoot "artifacts/local/$Runtime"
}
Push-Location $PSScriptRoot
try {
    if($Runtime -ne 'all'){
        $other=if($Runtime -eq 'win-x64'){'arm64'}else{'x64'}
        if(Get-ChildItem -LiteralPath $ReleaseDirectory -Filter "*-$other.zip" -ErrorAction SilentlyContinue){
            throw 'Output contains another architecture. Use -Runtime all or a separate -ReleaseDirectory.'
        }
    }
    $publishArgs=@()
    if($env:GITHUB_ACTIONS -ne 'true'){
        $version=([xml](Get-Content -Raw -LiteralPath Directory.Build.props)).Project.PropertyGroup.Version
        $publishArgs+="-p:InformationalVersion=$version-local"
    }
    if(!(Test-Path ui/node_modules)){
        npm.cmd --prefix ui ci --no-audit --no-fund
        if($LASTEXITCODE){throw 'npm ci failed'}
    }
    Write-Host "Runtime $Runtime | output $ReleaseDirectory | RestoreLockedMode=$env:RestoreLockedMode"
    npm.cmd --prefix ui run build
    if($LASTEXITCODE){throw 'UI failed'}
    foreach($check in 'progress','rpc'){
        node "tests/$check.mjs"
        if($LASTEXITCODE){throw "UI regression failed: $check"}
    }
    dotnet build Cleanup.slnx -c Release
    if($LASTEXITCODE){throw 'Release build failed'}
    dotnet run --project tests -c Release --no-build
    if($LASTEXITCODE){throw 'Tests failed'}
    $runtimes=if($Runtime -eq 'all'){@('win-x64','win-arm64')}else{@($Runtime)}
    foreach($rid in $runtimes){
        $arch=$rid.Substring(4)
        foreach($kind in 'Standalone','Lite'){
            $full=($kind -eq 'Standalone').ToString().ToLowerInvariant()
            dotnet publish src/App @publishArgs -c Release -r $rid --self-contained $full -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=$full -p:DebugType=None -o "artifacts/$kind-$arch"
            if($LASTEXITCODE){throw "Publish failed for $kind ($rid)"}
            New-Item -ItemType Directory -Force -Path "$ReleaseDirectory/$kind-$arch" | Out-Null
            Copy-Item -LiteralPath "artifacts/$kind-$arch/App.exe" -Destination "$ReleaseDirectory/$kind-$arch/Cleanup Studio.exe" -Force
            Get-Item -LiteralPath "$ReleaseDirectory/$kind-$arch/Cleanup Studio.exe" | Select-Object FullName,Length
        }
    }
    if($BuildInstallers){
        $installerArch=if($Runtime -eq 'all'){'all'}else{$Runtime.Substring(4)}
        & (Join-Path $PSScriptRoot 'scripts\Build-Installer.ps1') -Architecture $installerArch -ReleaseDirectory $ReleaseDirectory -Iscc $Iscc
    }
    & (Join-Path $PSScriptRoot 'Package.ps1') -Runtime $Runtime -ReleaseDirectory $ReleaseDirectory
    if($Runtime -eq 'all'){
        $outputPath=(Resolve-Path -LiteralPath $ReleaseDirectory).Path
        dotnet run --project tests -c Release --no-build -- --update-packages "$outputPath"
        if($LASTEXITCODE){throw 'Updater archive verification failed'}
    }
} finally {Pop-Location}
