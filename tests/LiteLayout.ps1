# PowerShell 7. Inspect .NET 10 single-file bundle v6 without loading its assemblies.
param([Parameter(Mandatory)][string]$Executable,[switch]$VerifyX64)
$ErrorActionPreference='Stop'
$bytes=[IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Executable).Path)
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
    if($reader.ReadInt64()){throw 'Expected uncompressed Lite bundle'}
    $null=$reader.ReadByte()
    $name=$reader.ReadString()
    [pscustomobject]@{Name=$name;Offset=$start;Size=$size}
    if($name -notin 'App.dll','Core.dll'){continue}
    $pe=[Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes,$start,$size))
    try {
        $meta=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $offset=0
        if(!$pe.PEHeaders.TryGetDirectoryOffset($pe.PEHeaders.CorHeader.ResourcesDirectory,[ref]$offset)){throw 'Missing resources'}
        foreach($handle in $meta.ManifestResources){
            $resource=$meta.GetManifestResource($handle)
            $at=$start+$offset+$resource.Offset
            [pscustomobject]@{Name=$meta.GetString($resource.Name);Offset=$at+4;Size=[BitConverter]::ToInt32($bytes,$at)}
        }
    } finally {$pe.Dispose()}
}
$reader.Dispose()
if($VerifyX64){
    $loaders=@($files | Where-Object Name -Like '*WebView2Loader.dll')
    if($loaders.Count -ne 1 -or $loaders[0].Name -cne 'WebView2Loader.dll'){throw 'Expected one root loader'}
    $start=$loaders[0].Offset
    $peOffset=[BitConverter]::ToInt32($bytes,$start+60)
    if([BitConverter]::ToUInt32($bytes,$start+$peOffset) -ne 0x4550 -or
       [BitConverter]::ToUInt16($bytes,$start+$peOffset+4) -ne 0x8664){throw 'Expected AMD64 WebView2 loader'}
    foreach($name in 'App.dll','Core.dll','Microsoft.Web.WebView2.Core.dll','ui/index.html','ui/index.css','ui/main.js'){
        if($files.Name -cnotcontains $name){throw "Missing $name"}
    }
    if(@($files | Where-Object Name -Like 'locale.*.br').Count -ne 10){throw 'Expected nine dictionaries and metadata'}
}
$files
