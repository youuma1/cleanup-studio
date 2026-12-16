param([ValidateSet('win-x64','win-arm64','all')][string]$Runtime='win-x64')
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    if(!(Test-Path ui/node_modules)){
        npm.cmd --prefix ui ci --no-audit --no-fund
        if($LASTEXITCODE){throw 'npm ci failed'}
    }
    npm.cmd --prefix ui run build
    if($LASTEXITCODE){throw 'UI failed'}
    dotnet build Cleanup.slnx -c Release
    if($LASTEXITCODE){throw 'Release build failed'}
    dotnet run --project tests -c Release --no-build
    if($LASTEXITCODE){throw 'Tests failed'}
    $runtimes=if($Runtime -eq 'all'){@('win-x64','win-arm64')}else{@($Runtime)}
    foreach($rid in $runtimes){
        $arch=$rid.Substring(4)
        foreach($kind in 'Standalone','Lite'){
            $full=($kind -eq 'Standalone').ToString().ToLowerInvariant()
            dotnet publish src/App -c Release -r $rid --self-contained $full -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=$full -p:DebugType=None -o "artifacts/$kind-$arch"
            if($LASTEXITCODE){throw "Publish failed for $kind ($rid)"}
            New-Item -ItemType Directory -Force -Path "release/$kind-$arch" | Out-Null
            Copy-Item -LiteralPath "artifacts/$kind-$arch/App.exe" -Destination "release/$kind-$arch/Cleanup Studio.exe" -Force
            Get-Item -LiteralPath "release/$kind-$arch/Cleanup Studio.exe" | Select-Object FullName,Length
        }
    }
    & (Join-Path $PSScriptRoot 'Package.ps1') -Runtime $Runtime
} finally {Pop-Location}
