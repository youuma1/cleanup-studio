# Opt-in only. Uses the application's cache-only trust verifier (offline, PS 5.1 compatible).
param([Parameter(Mandatory=$true)][string]$Executable,[string]$MultiSignedFile)
$ErrorActionPreference='Stop'
$app=(Get-Item -LiteralPath $Executable).FullName

function Get-PeEmbeddedSignatureCount([string]$Path){
    # Read-only PE security directory inspection (offline): counts primary Authenticode blob + szOID_NESTED_SIGNATURE occurrences.
    $fs=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    try{
        $br=[IO.BinaryReader]::new($fs)
        if($fs.Length -lt 64 -or $br.ReadUInt16() -ne 0x5A4D){return 0}
        $fs.Position=0x3C
        $peOffset=$br.ReadInt32()
        if($peOffset -lt 0 -or $peOffset+24 -gt $fs.Length){return 0}
        $fs.Position=$peOffset
        if($br.ReadUInt32() -ne 0x00004550){return 0}
        $fs.Position=$peOffset+24
        $magic=$br.ReadUInt16()
        $secDirOffset=if($magic -eq 0x20B){$peOffset+24+144}elseif($magic -eq 0x10B){$peOffset+24+128}else{return 0}
        if($secDirOffset+8 -gt $fs.Length){return 0}
        $fs.Position=$secDirOffset
        $certOffset=$br.ReadInt32()
        $certSize=$br.ReadInt32()
        if($certOffset -le 0 -or $certSize -le 8 -or ($certOffset+$certSize) -gt $fs.Length){return 0}
        $fs.Position=$certOffset
        $blob=$br.ReadBytes($certSize)
        # OID 1.3.6.1.4.1.311.2.4.1 (szOID_NESTED_SIGNATURE) DER bytes
        [byte[]]$oid=@(0x06,0x0A,0x2B,0x06,0x01,0x04,0x01,0x82,0x37,0x02,0x04,0x01)
        $nested=0
        for($i=0;$i -le $blob.Length-$oid.Length;$i++){
            if($blob[$i] -eq 0x06 -and $blob[$i+1] -eq 0x0A){
                $match=$true
                for($j=2;$j -lt $oid.Length;$j++){if($blob[$i+$j] -ne $oid[$j]){$match=$false;break}}
                if($match){$nested++;$i+=$oid.Length-1}
            }
        }
        return 1+$nested
    }finally{$fs.Dispose()}
}

$catalogTarget=@('notepad.exe','cmd.exe','where.exe','ntdll.dll') | ForEach-Object {
    Join-Path ([Environment]::SystemDirectory) $_
} | Where-Object {
    (Test-Path -LiteralPath $_ -PathType Leaf) -and (Get-PeEmbeddedSignatureCount $_) -eq 0
} | Select-Object -First 1
if(!$catalogTarget){throw 'No system DLL or EXE without an embedded signature was found'}
$targets=@(@{Role='catalog-system';Path=$catalogTarget})
if($MultiSignedFile){$targets+=@{Role='multi-signed';Path=(Get-Item -LiteralPath $MultiSignedFile).FullName}}
foreach($entry in $targets){
    $target=$entry.Path
    if($target -match '["\r\n]'){throw 'Invalid target path'}
    $start=[Diagnostics.ProcessStartInfo]::new($app,('--sig-check "{0}" --json' -f $target))
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true
    $process=[Diagnostics.Process]::Start($start)
    try{
        $output=$process.StandardOutput.ReadToEndAsync()
        if(!$process.WaitForExit(10000)){$process.Kill();throw 'Offline trust check timed out'}
        $report=$output.Result | ConvertFrom-Json
        if($process.ExitCode -ne 0 -or $report.status -ne 'Signed'){
            throw "Offline trust could not be established ($($report.status))"
        }
        $sigCount=Get-PeEmbeddedSignatureCount $target
        $summary=[ordered]@{
            role=$entry.Role
            file=[IO.Path]::GetFileName($target)
            exitCode=$process.ExitCode
            status=$report.status
            publisher=$report.publisher
            embeddedSignatures=$sigCount
            multiSigned=($sigCount -gt 1)
        }
        $summary | ConvertTo-Json -Compress
    } finally {$process.Dispose()}
}
