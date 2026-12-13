# Run in Windows PowerShell to use the original .NET Framework serializers.
$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot\.."
try {
    $assembly=[Reflection.Assembly]::LoadFile((Resolve-Path '..\Cleanup Studio 14.0.exe').Path)
    $local=(New-Item -ItemType Directory -Path ".local\legacy-$([guid]::NewGuid())" -Force).FullName
    $type=$assembly.GetType('CleanupStudio.AppSettings')
    $data=[Activator]::CreateInstance($type.GetNestedType('SettingsData'))
    $data.ThemeMode='Light'
    $data.Maximized=$true
    $data.QuarantineTtlDays=78
    $type.GetMethod('Save',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($local,$data))
    $path=[IO.Path]::Combine($local,"Quarantine")
    $assembly.GetType('CleanupStudio.FileGuard').GetMethod('CreateSettingsDirectory',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,@($path))
    $type=$assembly.GetType('CleanupStudio.QuarantineStore')
    $store=$type.GetConstructors('Instance,NonPublic')[0].Invoke(@($path))
    $method=$type.GetMethod('SaveManifestLocked',[Reflection.BindingFlags]'Instance,NonPublic')
    $list=[Activator]::CreateInstance($method.GetParameters()[0].ParameterType)
    $item=[Activator]::CreateInstance($assembly.GetType('CleanupStudio.QuarantineEntry'))
    $item.Id='abc'
    $item.Kind='Duplicate'
    $item.SizeBytes=4294967297
    $item.OriginalPath='C:\Тест\a'
    $item.QuarantinedAtUtc='2026-01-01T00:00:00Z'
    $list.Add($item)
    $method.Invoke($store,@($list,$null))
    $sandbox=Join-Path $env:TEMP "CleanupWalk-$([guid]::NewGuid())"
    $tree=Join-Path $sandbox 'tree'
    New-Item -ItemType Directory -Path "$tree\child","$sandbox\outside" -Force | Out-Null
    [IO.File]::WriteAllBytes("$tree\a.bin",[byte[]]::new(7))
    [IO.File]::WriteAllBytes("$tree\child\b.bin",[byte[]]::new(11))
    [IO.File]::WriteAllBytes("$sandbox\outside\ignored.bin",[byte[]]::new(100))
    New-Item -ItemType Junction -Path "$tree\link" -Target "$sandbox\outside" | Out-Null
    Set-Content -LiteralPath "$tree\a.bin" -Stream meta -Value stream -Encoding Ascii -NoNewline
    [IO.File]::WriteAllBytes("$tree\пустой.bin",[byte[]]::new(0))
    [IO.File]::WriteAllBytes("$tree\child\тест.bin",[byte[]]::new(23))
    try { New-Item -ItemType SymbolicLink -Path "$tree\sym" -Target "$sandbox\outside" | Out-Null; Write-Output 'Symlink created' }
    catch {
        Add-Type -MemberDefinition '[System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)] public static extern bool CreateSymbolicLink(string link,string target,int flags);' -Name Links -Namespace Diff
        if([Diff.Links]::CreateSymbolicLink("$tree\sym","$sandbox\outside",3)){Write-Output 'Symlink created'}
        else{Write-Warning "Symlink skipped, Win32 $([Runtime.InteropServices.Marshal]::GetLastWin32Error())"}
    }
    $catalog=(Get-Content -Raw -Encoding UTF8 '..\Source\CleanupCatalog.cs').Replace("`r","")
    if($catalog -cne (Get-Content -Raw -Encoding UTF8 'src\Core\CleanupCatalog.cs').Replace("`r","")){throw 'Catalog differs'}
    Write-Output 'CleanupCatalog identical'
    $stats=[Activator]::CreateInstance($assembly.GetType('CleanupStudio.ScanTotals'))
    $rows=$assembly.GetType('CleanupStudio.FastScanner').GetMethod('Walk').Invoke($null,@([string]$tree,$stats,[Threading.CancellationToken]::None,$false,$false,[DateTime]::MaxValue,$false))
    $names=@($rows | ForEach-Object {$_.Name+"|"+$_.Length})
    $disk=($assembly.GetType('CleanupStudio.DiskAnalyzer').GetMethods() | Where-Object {$_.Name -eq 'Analyze' -and $_.GetParameters().Length -eq 9}).Invoke($null,@([string]$tree,[Threading.CancellationToken]::None,$null,$null,[string]"$sandbox\snap",[long]0,100,200,24))
    New-Item -ItemType Directory -Path "$sandbox\outside\bin" | Out-Null
    [IO.File]::WriteAllText("$sandbox\outside\demo.csproj","<Project/>")
    [IO.File]::WriteAllText("$sandbox\outside\bin\a.dll","x")
    @{diskBytes=$disk.Root.TotalBytes;diskFiles=$disk.Root.FileCount;category=$disk.CategoryBreakdown[0].Id;snap="$sandbox\snap";tree=$tree;files=$stats.Files;bytes=$stats.Bytes;errors=$stats.Errors;skipped=$stats.Skipped;names=$names} |
        ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath "$local\walk.json"
    dotnet run --project tests -c Release --no-restore -- "$local"
    if($LASTEXITCODE){throw 'Compatibility tests failed'}
} finally {Pop-Location}
