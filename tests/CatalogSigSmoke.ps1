# Opt-in only. Uses the application's cache-only trust verifier.
param([Parameter(Mandatory=$true)][string]$Executable,[string]$MultiSignedFile)
$ErrorActionPreference='Stop'
$app=(Get-Item -LiteralPath $Executable).FullName
$targets=@((Join-Path ([Environment]::SystemDirectory) 'ntdll.dll'))
if($MultiSignedFile){$targets+= (Get-Item -LiteralPath $MultiSignedFile).FullName}
foreach($target in $targets){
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
        $report | ConvertTo-Json -Compress
    } finally {$process.Dispose()}
}
