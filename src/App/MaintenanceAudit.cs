namespace CleanupStudio;

internal static class MaintenanceAudit {
    // These arguments are fixed. The executable and output directory are supplied at invocation.
    internal const string Script="""
        # Cleanup Studio audit. Windows PowerShell 5.1.
        # For a scheduled run, pass absolute paths to the installed EXE and output folder.
        param(
            [Parameter(Mandatory=$true)][string]$Executable,
            [Parameter(Mandatory=$true)][string]$OutputDirectory
        )
        $ErrorActionPreference='Stop'
        $app=Get-Item -LiteralPath $Executable
        if($app.PSIsContainer -or $app.Extension -ne '.exe'){throw 'Choose the Cleanup Studio executable.'}
        $output=Get-Item -LiteralPath $OutputDirectory
        if(!$output.PSIsContainer){throw 'Choose an existing output directory.'}
        $name='CleanupAudit-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')+'-'+[guid]::NewGuid().ToString('N')
        $folder=Join-Path $output.FullName $name
        New-Item -ItemType Directory -Path $folder | Out-Null
        $reports=@(
            @{Name='self-check'; Flags=@('--self-check','--json','--privacy')},
            @{Name='updates'; Flags=@('--updates-json','--privacy')},
            @{Name='path-audit'; Flags=@('--path-audit-json','--privacy')}
        )
        $failed=$false
        foreach($report in $reports){
            $flags=$report.Flags
            $result=& $app.FullName @flags
            $code=$LASTEXITCODE
            if($result){Set-Content -LiteralPath (Join-Path $folder ($report.Name+'.json')) -Value $result -Encoding UTF8}
            if($code -ne 0){
                Write-Warning ($report.Name+' exited with '+$code)
                $failed=$true
            }
        }
        if($failed){exit 1}
        """;
}
