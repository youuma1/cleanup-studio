param([switch]$Live,[switch]$FixturesOnly,[string]$TestRoot=$env:USERPROFILE,[switch]$RendererSoak)
$oldRoot=$env:CLEANUP_TEST_ROOT
$oldLive=$env:CLEANUP_LIVE
$env:CLEANUP_LIVE='False'
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    if([string]::IsNullOrWhiteSpace($TestRoot)){throw 'Specify a test root outside AppData'}
    $env:CLEANUP_TEST_ROOT=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TestRoot)
    $testArgs=@()
    if($FixturesOnly){$testArgs=@('--','--fixtures-only')}
    dotnet run --project tests -c Release @testArgs
    if($LASTEXITCODE){throw 'CoreAndBridge.Tests failed'}
    if($Live){
        dotnet run --project tests -c Release --no-build -- --renderer-live
        if($LASTEXITCODE){throw 'Isolated WebView2 checks failed'}
    }
    if($RendererSoak){
        dotnet run --project tests -c Release --no-build -- --renderer-soak
        if($LASTEXITCODE){throw 'WebView2 renderer soak failed'}
    }
} finally {Pop-Location; $env:CLEANUP_TEST_ROOT=$oldRoot; $env:CLEANUP_LIVE=$oldLive}
