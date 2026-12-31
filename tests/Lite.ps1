param(
    [string]$Archive='release/Lite-x64.zip',
    [string]$Executable='release/Lite-x64/Cleanup Studio.exe'
)
$ErrorActionPreference='Stop'
# 1.50 MB budget for v2.5.0 work: expanded AI Radar, Leftovers, Migration queue, Startup, Dev Cockpit, System Health 2.0, PATH/venv, Health Diff, Settings Backup and 9-locale UX modules.
$limit=1500000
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

# Read RT_MANIFEST #1 and RT_GROUP_ICON #32512 as data without running the application.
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
        return ReadResource(path, 1, 24, "Missing embedded manifest");
    }
    public static byte[] ReadIconGroup(string path) {
        return ReadResource(path, 32512, 14, "Missing embedded application icon group (RT_GROUP_ICON #32512)");
    }
    static byte[] ReadResource(string path, int id, int type, string error) {
        var module=LoadLibraryEx(path,IntPtr.Zero,2);
        if(module==IntPtr.Zero) throw new Exception("Cannot map EXE");
        try {
            var info=FindResource(module,(IntPtr)id,(IntPtr)type);
            if(info==IntPtr.Zero) throw new Exception(error);
            var bytes=new byte[SizeofResource(module,info)];
            var ptr=LockResource(LoadResource(module,info));
            if(ptr==IntPtr.Zero) throw new Exception("Cannot lock resource");
            Marshal.Copy(ptr,bytes,0,bytes.Length);
            return bytes;
        } finally { FreeLibrary(module); }
    }
}
"@
}
$iconGroup=[LiteResources]::ReadIconGroup($exe)
if($iconGroup.Length -lt 6 -or [BitConverter]::ToUInt16($iconGroup, 4) -lt 7){
    throw "Expected at least 7 embedded icon layers in Cleanup Studio.exe, got $(if($iconGroup.Length -ge 6){[BitConverter]::ToUInt16($iconGroup, 4)}else{0})"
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
Write-Output "PASS Lite-x64 $size / $limit bytes, SHA256, icon(7+ layers), asInvoker, --version, --help"
