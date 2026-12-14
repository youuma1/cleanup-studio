param([ValidateSet('win-x64','win-arm64')][string]$Runtime='win-x64',[switch]$SourceOnly)
$arch=$Runtime.Substring(4)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'release') | Out-Null
    function Write-ReleaseZip($name,$files) {
        $path = Join-Path $PSScriptRoot "release\$name.zip"
        $stream=[IO.File]::Open($path,[IO.FileMode]::Create)
        try {
            $zip=New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach($file in $files.Keys | Sort-Object) {
                    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$file],$file) | Out-Null
                }
            } finally { $zip.Dispose() }
        } finally { $stream.Dispose() }
    }
    $source=@{}
    foreach($item in Get-ChildItem -Force -File){
        if($item.Name -match '^(\.gitignore|LICENSE|.*\.(md|ps1|slnx|props|targets))$'){$source[$item.Name]=$item.FullName}
    }
    foreach($item in Get-ChildItem -LiteralPath src,ui,tests,locales,.github,packaging,docs -File -Force -Recurse){
        $key=$item.FullName.Substring($PSScriptRoot.Length+1).Replace('\','/')
        if($key -match '(^|/)(obj|bin|node_modules|bundle|dist|\.git|\.local|release|artifacts|_testroot)(/|$)'){continue}
        if($key -match '\.(cs|csproj|json|svelte|ts|mjs|css|html|ps1|yml|yaml|md|txt|png|gif|mp4)$'){$source[$key]=$item.FullName}
    }
    if(!$SourceOnly){
    foreach($kind in 'Standalone','Lite'){
        $files=@{'Cleanup Studio.exe'=(Resolve-Path "release/$kind-$arch/Cleanup Studio.exe").Path}
        foreach($key in $source.Keys){
            if($key -in 'LICENSE','THIRD-PARTY-NOTICES.md' -or $key -like 'packaging/licenses/*'){$files[$key]=$source[$key]}
        }
        Write-ReleaseZip "$kind-$arch" $files
    }
    }
    Write-ReleaseZip Source $source
    $archiveNames=@('Standalone-x64.zip','Lite-x64.zip','Standalone-arm64.zip','Lite-arm64.zip','Source.zip')
    $lines=foreach($name in $archiveNames){
        $full=Join-Path $PSScriptRoot "release\$name"
        if(Test-Path -LiteralPath $full){
            (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name
        }
    }
    [IO.File]::WriteAllLines("$PSScriptRoot\release\SHA256SUMS.txt",[string[]]$lines,[Text.UTF8Encoding]::new($false))
} finally {Pop-Location}
