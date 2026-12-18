using System.Diagnostics;
using System.Security.Cryptography;

namespace CleanupStudio;
internal static class StartupApproval {
    internal static string Fingerprint(StartupItem item) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new {item.Source,item.ApprovedValueName,item.Command,item.Enabled})));

    internal static async Task<bool> Start(StartupItem item,bool ru,bool privacy=false) {
        if(item.IsCritical || !item.RequiresAdmin)throw new InvalidOperationException();
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath,
            "--startup-approved "+Fingerprint(item)+" "+L.Code+(privacy?" private":"")){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory});
        using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(2));
        await child.WaitForExitAsync(timeout.Token);
        if(child.ExitCode!=0)throw new InvalidOperationException();
        return true;
    }

    internal static int Run(string[] args) {
        if(args.Length is not (3 or 4) || args[1].Length!=64 || !args[1].All(Uri.IsHexDigit) ||
            args.Length==4 && args[3]!="private" ||
            !L.Languages.ContainsKey(args[2]) || !StartupManager.IsCurrentProcessElevated())return 5;
        try {
            var configs=StartupManager.BuildDefaultConfigs().Where(c=>c.RequiresAdmin &&
                c.Hive==Microsoft.Win32.RegistryHive.LocalMachine).ToArray();
            var manager=new StartupManager(configs,StartupManager.IsCurrentProcessElevated);
            StartupItem Find()=>manager.LoadAll().Single(x=>!x.IsCritical && Fingerprint(x)==args[1]);
            var item=Find();
            L.Use(args[2]);
            var question=item.Enabled?L.T("Disable startup for all users?"):L.T("Enable startup for all users?");
            bool privacy=args.Length==4;
            string details=privacy?"":"\n"+item.Name+"\n"+item.Command;
            if(MessageBox.Show(question+details,Program.Brand,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 2;
            manager.SetEnabled(Find(),!item.Enabled);
            return 0;
        }catch{return 1;}
    }
}
