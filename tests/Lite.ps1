param(
    [string]$Archive='release/Lite-x64.zip',
    [string]$Executable='release/Lite-x64/Cleanup Studio.exe'
)
$ErrorActionPreference='Stop'
# 1.25 MB budget for v2.3.0: 72 cleanup categories, 1004 locale keys and expanded module features.
$limit=1250000
$size=(Get-Item -LiteralPath $Archive).Length
if($size -le 0){throw "Empty archive: $Archive"}
if($size -gt $limit){throw "Lite-x64.zip exceeds budget: $size bytes > $limit bytes (+$($size-$limit))"}
$exe=(Resolve-Path -LiteralPath $Executable).Path
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
try {
    foreach($name in 'Cleanup Studio.exe','LICENSE','THIRD-PARTY-NOTICES.md'){
        if(@($zip.Entries | Where-Object FullName -CEQ $name).Count -ne 1){throw "Missing or duplicate $name"}
    }
    $stream=$zip.GetEntry('Cleanup Studio.exe').Open()
    try {
        if((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash){
            throw 'Packaged executable differs from smoke target'
        }
    } finally {$stream.Dispose()}
} finally {$zip.Dispose()}

# Read RT_MANIFEST #1 as data without running the application.
if(!('LiteResources' -as [type])){
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class LiteResources {
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern IntPtr FindResource(IntPtr module,IntPtr name,IntPtr type);
    [DllImport("kernel32")] static extern IntPtr LoadResource(IntPtr module,IntPtr info);
    [DllImport("kernel32")] static extern IntPtr LockResource(IntPtr data);
    [DllImport("kernel32")] static extern int SizeofResource(IntPtr module,IntPtr info);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr module);
    public static byte[] Read(string path) {
        var module=LoadLibraryEx(path,IntPtr.Zero,2);
        if(module==IntPtr.Zero) throw new Exception("Cannot map EXE");
        try {
            var info=FindResource(module,(IntPtr)1,(IntPtr)24);
            if(info==IntPtr.Zero) throw new Exception("Missing embedded manifest");
            var bytes=new byte[SizeofResource(module,info)];
            var ptr=LockResource(LoadResource(module,info));
            if(ptr==IntPtr.Zero) throw new Exception("Cannot read manifest");
            Marshal.Copy(ptr,bytes,0,bytes.Length);
            return bytes;
        } finally { FreeLibrary(module); }
    }
}
"@
}
$xml=New-Object Xml.XmlDocument
$xml.XmlResolver=$null
$xml.Load([IO.MemoryStream]::new([LiteResources]::Read($exe)))
$ns=[Xml.XmlNamespaceManager]::new($xml.NameTable)
$ns.AddNamespace('v','urn:schemas-microsoft-com:asm.v3')
$levels=$xml.SelectNodes('/*/v:trustInfo/v:security/v:requestedPrivileges/v:requestedExecutionLevel',$ns)
if($levels.Count -ne 1 -or $levels[0].level -cne 'asInvoker' -or $levels[0].uiAccess -cne 'false'){
    throw 'Expected embedded asInvoker with uiAccess=false'
}
$version=([xml](Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../Directory.Build.props'))).Project.PropertyGroup.Version
foreach($flag in '--version','--help'){
    $info=[Diagnostics.ProcessStartInfo]::new($exe,$flag)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true
    $process=[Diagnostics.Process]::Start($info)
    try {
        $output=$process.StandardOutput.ReadToEndAsync()
        if(!$process.WaitForExit(15000)){$process.Kill();throw "$flag timeout"}
        $pattern=if($flag -eq '--version'){'^'+[regex]::Escape($version)+'(-local)?\s*$'}else{'^cleanup-studio .*--help'}
        if($process.ExitCode -ne 0 -or $output.Result -notmatch $pattern){throw "$flag failed: exit $($process.ExitCode), $($output.Result)"}
    } finally {$process.Dispose()}
}
Write-Output "PASS Lite-x64 $size / $limit bytes, SHA256, asInvoker, --version, --help"
