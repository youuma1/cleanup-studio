param([ValidateSet('win-x64','win-arm64','all')][string]$Runtime='win-x64',[switch]$SourceOnly,[switch]$LiteOnly,
      [string]$ReleaseDirectory)
$ErrorActionPreference='Stop'
$inputDirectory=$ReleaseDirectory
if(!$ReleaseDirectory){
    $inputDirectory=Join-Path $PSScriptRoot "artifacts/local/$Runtime"
    $outputName=if($SourceOnly){'source'}elseif($LiteOnly){"lite-$Runtime"}else{$Runtime}
    $ReleaseDirectory=Join-Path $PSScriptRoot "artifacts/local/$outputName"
}
if($SourceOnly -and $LiteOnly){throw 'Choose either SourceOnly or LiteOnly'}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path $ReleaseDirectory | Out-Null
    $ReleaseDirectory=(Resolve-Path -LiteralPath $ReleaseDirectory).Path
    $epoch=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
    $inventory='.source-files.txt'
    function Get-SourcePaths {
        if(!(Test-Path -LiteralPath '.git')){
            # Only trust the explicit file list shipped in an extracted Source.zip.
            if(!(Test-Path -LiteralPath $inventory -PathType Leaf)){throw 'Package from a Git checkout or an extracted Source.zip'}
            return Get-Content -LiteralPath $inventory -Encoding UTF8
        }
        # Windows PowerShell otherwise decodes native output using the console code page.
        $info=[Diagnostics.ProcessStartInfo]::new('git.exe','ls-files -z --cached')
        $info.WorkingDirectory=$PSScriptRoot
        $info.UseShellExecute=$false
        $info.RedirectStandardOutput=$true
        $info.StandardOutputEncoding=[Text.Encoding]::UTF8
        $process=[Diagnostics.Process]::Start($info)
        try {
            $paths=$process.StandardOutput.ReadToEnd()
            $process.WaitForExit()
            if($process.ExitCode){throw 'git ls-files failed'}
            return $paths.Split([char[]]@([char]0),[StringSplitOptions]::RemoveEmptyEntries)
        } finally { $process.Dispose() }
    }
    function Publish-CompletedFile([string]$Staging,[string]$Destination) {
        # Both files are in the same directory. A failed writer leaves the previous output intact.
        if([IO.File]::Exists($Destination)){
            if([IO.File]::GetAttributes($Destination) -band [IO.FileAttributes]::ReparsePoint){throw "Linked output: $Destination"}
            [IO.File]::Replace($Staging,$Destination,[System.Management.Automation.Language.NullString]::Value)
        } else {
            [IO.File]::Move($Staging,$Destination)
        }
    }
    function Write-ReleaseZip($name,$files,[switch]$IncludeInventory) {
        $path=Join-Path $ReleaseDirectory "$name.zip"
        [string[]]$keys=$files.Keys
        [Array]::Sort($keys,[StringComparer]::Ordinal)
        $staging=$path+"."+[Guid]::NewGuid().ToString("N")+".partial"
        $stream=[IO.File]::Open($staging,[IO.FileMode]::CreateNew)
        try {
            $zip=New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach($file in $keys){
                    $entry=$zip.CreateEntry($file)
                    $entry.LastWriteTime=$epoch
                    $sourceStream=[IO.File]::OpenRead($files[$file])
                    try {
                        $target=$entry.Open()
                        try { $sourceStream.CopyTo($target) } finally { $target.Dispose() }
                    } finally { $sourceStream.Dispose() }
                }
                if($IncludeInventory){
                    $entry=$zip.CreateEntry($inventory)
                    $entry.LastWriteTime=$epoch
                    $writer=[IO.StreamWriter]::new($entry.Open(),[Text.UTF8Encoding]::new($false))
                    try { $writer.Write(($keys -join "`n")+"`n") } finally { $writer.Dispose() }
                }
            } finally { $zip.Dispose() }
        } finally { $stream.Dispose() }
        Publish-CompletedFile $staging $path
        "$name.zip"
    }
    $source=@{}
    foreach($key in Get-SourcePaths){
        if($key -eq $inventory -or $key -match '[\\:\r\n]|(^|/)(\.{1,2}|\.git|\.local|release|artifacts|_testroot|node_modules|bin|obj|bundle|dist)(/|$)'){
            throw "Invalid source path: $key"
        }
        $path=$PSScriptRoot
        foreach($part in $key.Split('/')){
            if(!$part -or $part -match '[. ]$'){throw "Invalid path component: $key"}
            $path=Join-Path $path $part
            if([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint){throw "Linked path: $key"}
        }
        $source.Add($key,$path)
    }
    foreach($required in '.gitattributes','LICENSE','THIRD-PARTY-NOTICES.md','src/App/app.manifest'){
        if(!$source.ContainsKey($required)){throw "Missing source file: $required"}
    }
    $archiveNames=@(
        if(!$SourceOnly){
            $arches=if($Runtime -eq 'all'){'x64','arm64'}else{$Runtime.Substring(4)}
            foreach($arch in $arches){
                foreach($kind in 'Standalone','Lite'){
                    if($LiteOnly -and $kind -ne 'Lite'){continue}
                    $files=@{'Cleanup Studio.exe'=(Resolve-Path -LiteralPath "$inputDirectory/$kind-$arch/Cleanup Studio.exe").Path}
                    foreach($key in $source.Keys){
                        if($key -in 'LICENSE','THIRD-PARTY-NOTICES.md' -or $key -like 'packaging/licenses/*'){$files[$key]=$source[$key]}
                    }
                    Write-ReleaseZip "$kind-$arch" $files
                }
            }
        }
        if(!$LiteOnly){Write-ReleaseZip Source $source -IncludeInventory}
    )
    if(!$SourceOnly -and !$LiteOnly){
        $sbom=Join-Path $ReleaseDirectory 'inputs.cdx.json'
        $pending=$sbom+"."+[Guid]::NewGuid().ToString("N")+".partial"
        node .github/sbom.mjs $pending
        if($LASTEXITCODE){throw 'Dependency inventory failed'}
        Publish-CompletedFile $pending $sbom
        $archiveNames+='inputs.cdx.json'
    }
    $lines=foreach($name in $archiveNames){
        $full=Join-Path $ReleaseDirectory "$name"
        (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+$name
    }
    $sums=Join-Path $ReleaseDirectory 'SHA256SUMS.txt'
    $pending=$sums+"."+[Guid]::NewGuid().ToString("N")+".partial"
    [IO.File]::WriteAllLines($pending,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    Publish-CompletedFile $pending $sums
} finally {Pop-Location}
