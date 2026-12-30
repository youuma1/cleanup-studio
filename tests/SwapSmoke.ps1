param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $out=if($OutputDirectory){$OutputDirectory}else{Join-Path $PWD 'artifacts\swap-smoke'}
    $targets=Join-Path $PSScriptRoot 'SwapSmoke.targets'
    dotnet publish src/App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None "-p:CustomAfterMicrosoftCommonTargets=$targets" -o $out
    if($LASTEXITCODE){throw 'Smoke publish failed'}
    & (Join-Path $out 'App.exe') --swap-smoke
    if($LASTEXITCODE){throw "Smoke failed ($LASTEXITCODE)"}
} finally {Pop-Location}
