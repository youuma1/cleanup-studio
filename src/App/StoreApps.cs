using System.Diagnostics;
using System.Text;
using System.Threading;
namespace CleanupStudio;
internal record StoreApp(string Name,string Full,string Family,bool Locked){
    internal bool Valid=>System.Text.RegularExpressions.Regex.IsMatch(Name??"", @"\A[A-Za-z0-9.-]{3,50}\z")
        &&Full!=null&&Full.StartsWith(Name+"_",StringComparison.Ordinal)
        &&System.Text.RegularExpressions.Regex.IsMatch(Full[(Name??"").Length..],@"\A_(?:[0-9]{1,5}\.){3}[0-9]{1,5}_(?:x86|x64|arm|arm64|neutral|x86onarm64)_[A-Za-z0-9.-]{0,30}_[a-z0-9]{13}\z")
        &&Family==Name+"_"+Full[^13..];
    static readonly string[] CriticalPrefixes=["Store","WebView","DesktopAppInstaller","Shell","Defender","Edge","SecHealth","WindowsAppRuntime","Microsoft.UI.Xaml","VCLibs"];
    internal string Risk {
        get {
            if(!Valid||Locked||Guid.TryParse(Name,out _)||CriticalPrefixes.Any(s=>Name.Contains(s,StringComparison.OrdinalIgnoreCase)))return "protected";
            return Family==Name+"_8wekyb3d8bbwe"&&Name is "Microsoft.BingWeather" or "Microsoft.MicrosoftSolitaireCollection"
                or "Microsoft.BingNews" or "Microsoft.ZuneMusic" or "Microsoft.ZuneVideo" or "Microsoft.Getstarted"?"safe":"caution";
        }
    }
    internal static async Task<StoreApp[]> Query(CancellationToken token,StoreApp remove=null){
        if(remove!=null&&remove.Risk!="safe")throw new InvalidOperationException();
        const string script="""
            $ErrorActionPreference='Stop'
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            Import-Module "$PSHOME\Modules\Appx\Appx.psd1"
            $items=@(Appx\Get-AppxPackage | ForEach-Object {
                [pscustomobject]@{Name=$_.Name;Full=$_.PackageFullName;Family=$_.PackageFamilyName;Locked=[bool]($_.NonRemovable -or $_.IsFramework -or $_.IsResourcePackage -or $_.SignatureKind -ne 'Store')}
            })
            if($env:CS_REMOVE){
                $match=@($items | Where-Object {$_.Full -ceq $env:CS_REMOVE -and $_.Family -ceq $env:CS_FAMILY -and !$_.Locked})
                if($match.Count -ne 1){exit 2}
                Appx\Remove-AppxPackage -Package $match[0].Full
            }
            ConvertTo-Json -InputObject $items -Compress
            """;
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
            RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        info.Environment["CS_REMOVE"]=remove?.Full??"";
        info.Environment["CS_FAMILY"]=remove?.Family??"";
        using var child=Process.Start(info)??throw new IOException("PowerShell unavailable");
        try{
            var json=await child.StandardOutput.ReadToEndAsync(token);
            await child.WaitForExitAsync(token);
            if(child.ExitCode!=0)throw new IOException();
            return JsonSerializer.Deserialize<StoreApp[]>(json);
        }catch{
            try{if(!child.HasExited)child.Kill(entireProcessTree:true);}catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
            throw;
        }
    }
}
