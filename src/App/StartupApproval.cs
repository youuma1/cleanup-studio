using System.Diagnostics;
using System.Security.Cryptography;

namespace CleanupStudio;
internal static class StartupApproval {
    internal static string Fingerprint(StartupItem item) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new {item.Source,item.ApprovedValueName,item.Command,item.Enabled})));

    internal static async Task<bool> Start(StartupItem item,bool ru) {
        if(item.IsCritical || !item.RequiresAdmin)throw new InvalidOperationException();
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath,
            "--startup-approved "+Fingerprint(item)+(ru?" ru":" en")){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory});
        await child.WaitForExitAsync();
        if(child.ExitCode!=0)throw new InvalidOperationException();
        return true;
    }

    internal static int Run(string[] args) {
        if(args.Length!=3 || args[1].Length!=64 || !args[1].All(Uri.IsHexDigit) ||
            args[2] is not ("ru" or "en") || !StartupManager.IsCurrentProcessElevated())return 5;
        try {
            var configs=StartupManager.BuildDefaultConfigs().Where(c=>c.RequiresAdmin &&
                c.Hive==Microsoft.Win32.RegistryHive.LocalMachine).ToArray();
            var manager=new StartupManager(configs,StartupManager.IsCurrentProcessElevated);
            StartupItem Find()=>manager.LoadAll().Single(x=>!x.IsCritical && Fingerprint(x)==args[1]);
            var item=Find();
            var question=args[2]=="ru" ? (item.Enabled?"Отключить автозапуск для всех пользователей?":"Включить автозапуск для всех пользователей?")
                : (item.Enabled?"Disable startup for all users?":"Enable startup for all users?");
            if(MessageBox.Show(question+"\n"+item.Name+"\n"+item.Command,Program.Brand,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return 2;
            manager.SetEnabled(Find(),!item.Enabled);
            return 0;
        }catch{return 1;}
    }
}
