# PowerShell 7. Inspect .NET 10 single-file bundle v6 without loading its assemblies.
param([Parameter(Mandatory)][string]$Executable,[ValidateSet('x64','arm64')][string]$Architecture,
      [string]$Archive)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Executable).Path)
if($Archive){
    $zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
    try {
        $entries=@($zip.Entries | Where-Object Name -Like '*.exe')
        if($entries.Count -ne 1 -or $entries[0].FullName -cne 'Cleanup Studio.exe' -or
           @($zip.Entries | Where-Object Name -Like '*WebView2Loader.dll').Count){throw "Unexpected archive layout: $Archive"}
        $stream=$entries[0].Open()
        try {
            if((Get-FileHash -InputStream $stream).Hash -ne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))){
                throw "Packaged EXE differs from $Executable"
            }
        } finally {$stream.Dispose()}
    } finally {$zip.Dispose()}
}
function Test-PeMachine([byte[]]$Data,[string]$Name){
    $machine=if($Architecture -eq 'arm64'){0xaa64}else{0x8664}
    $offset=[BitConverter]::ToInt32($Data,60)
    if([BitConverter]::ToUInt16($Data,0) -ne 0x5a4d -or [BitConverter]::ToUInt32($Data,$offset) -ne 0x4550 -or
        [BitConverter]::ToUInt16($Data,$offset+4) -ne $machine){throw "Expected $Architecture PE for $Name"}
}
if($Architecture){Test-PeMachine $bytes $Executable}
$marker=[Convert]::FromHexString('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
$latin=[Text.Encoding]::Latin1
$pos=$latin.GetString($bytes).IndexOf($latin.GetString($marker),[StringComparison]::Ordinal)
if($pos -lt 8){throw 'Missing bundle marker'}
$reader=[IO.BinaryReader]::new([IO.MemoryStream]::new($bytes))
$reader.BaseStream.Position=[BitConverter]::ToInt64($bytes,$pos-8)
if($reader.ReadUInt32() -ne 6 -or $reader.ReadUInt32() -ne 0){throw 'Expected bundle v6.0'}
$count=$reader.ReadUInt32()
$null=$reader.ReadString()
$reader.BaseStream.Position+=40
$files=for($i=0;$i -lt $count;$i++){
    $start=$reader.ReadInt64()
    $size=$reader.ReadInt64()
    $compressed=$reader.ReadInt64()
    $null=$reader.ReadByte()
    $name=$reader.ReadString()
    [pscustomobject]@{Name=$name;Offset=$start;Size=$size}
    if($name -notin 'App.dll','Core.dll','WebView2Loader.dll'){continue}
    # Standalone may deflate individual bundle members. Read only the three under test.
    $stored=if($compressed){$compressed}else{$size}
    if($size -gt 16MB -or $stored -gt 16MB){throw "Unexpected size for $name"}
    $inputStream=[IO.MemoryStream]::new($bytes,$start,$stored)
    if($compressed){$inputStream=[IO.Compression.DeflateStream]::new($inputStream,[IO.Compression.CompressionMode]::Decompress)}
    $data=[byte[]]::new($size)
    try {$inputStream.ReadExactly($data,0,$data.Length)} finally {$inputStream.Dispose()}
    if($name -eq 'WebView2Loader.dll'){
        if($Architecture){Test-PeMachine $data $name}
        continue
    }
    $pe=[Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($data))
    try {
        $meta=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $offset=0
        if(!$pe.PEHeaders.TryGetDirectoryOffset($pe.PEHeaders.CorHeader.ResourcesDirectory,[ref]$offset)){throw 'Missing resources'}
        foreach($handle in $meta.ManifestResources){
            $resource=$meta.GetManifestResource($handle)
            $at=$offset+$resource.Offset
            $absolute=if(!$compressed){$start+$at+4}
            [pscustomobject]@{Name=$meta.GetString($resource.Name);Offset=$absolute;Size=[BitConverter]::ToInt32($data,$at)}
        }
    } finally {$pe.Dispose()}
}
$reader.Dispose()
if($Architecture){
    $loaders=@($files | Where-Object Name -Like '*WebView2Loader.dll')
    if($loaders.Count -ne 1 -or $loaders[0].Name -cne 'WebView2Loader.dll'){throw 'Expected one root loader'}
    foreach($name in 'App.dll','Core.dll','Microsoft.Web.WebView2.Core.dll','ui/index.html','ui/index.css.pack','ui/main.js.pack'){
        if(@($files | Where-Object Name -CEQ $name).Count -ne 1){throw "Missing or duplicate $name"}
    }
    $expected='cs','de','en','es','fr','ja','metadata','pt-BR','ru','zh-CN' | ForEach-Object {"locale.$_.br"}
    $actual=@($files | Where-Object Name -Like 'locale.*.br' | ForEach-Object {$_.Name})
    if(!$actual.Count -or (Compare-Object $expected $actual -CaseSensitive)){throw "Unexpected locale resources: $actual"}
}
$files
