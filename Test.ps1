param([switch]$Live,[string]$TestRoot=$env:USERPROFILE)
$oldRoot=$env:CLEANUP_TEST_ROOT
$oldLive=$env:CLEANUP_LIVE
$env:CLEANUP_TEST_ROOT=$TestRoot
$env:CLEANUP_LIVE=[string]$Live.IsPresent
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    dotnet run --project tests -c Release 
    if($LASTEXITCODE){throw 'CoreAndBridge.Tests failed'}
} finally {Pop-Location; $env:CLEANUP_TEST_ROOT=$oldRoot; $env:CLEANUP_LIVE=$oldLive}
