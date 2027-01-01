using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Security.Cryptography;

using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal static class StartupApproval {
    internal const int ApprovalTimeoutSeconds=120;

    internal static string Fingerprint(StartupItem item) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new JObj{["Source"]=item.Source,["ApprovedValueName"]=item.ApprovedValueName,["Command"]=item.Command,["Enabled"]=item.Enabled})));

    internal static bool IsDeadlineValid(long deadlineUnixSeconds,DateTimeOffset nowUtc) {
        long remaining=deadlineUnixSeconds-nowUtc.ToUnixTimeSeconds();
        return remaining>0 && remaining<=ApprovalTimeoutSeconds+60;
    }

    internal static async Task<bool> Start(StartupItem item,bool ru,bool privacy=false,System.Threading.CancellationToken token=default) {
        if(item.IsCritical || !item.RequiresAdmin)throw new InvalidOperationException();
        long deadline=DateTimeOffset.UtcNow.AddSeconds(ApprovalTimeoutSeconds).ToUnixTimeSeconds();
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath,
            "--startup-approved "+Fingerprint(item)+" "+L.Code+" "+deadline+(privacy?" private":"")){
            UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory})??throw new InvalidOperationException();
        using var timeout=System.Threading.CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(ApprovalTimeoutSeconds));
        await child.WaitForExitAsync(timeout.Token);
        if(child.ExitCode!=0)throw new InvalidOperationException();
        return true;
    }

    static DialogResult ShowTimedConfirmation(string text,long deadlineUnixSeconds) {
        int remainingMs=(int)Math.Clamp((deadlineUnixSeconds-DateTimeOffset.UtcNow.ToUnixTimeSeconds())*1000L,1000L,ApprovalTimeoutSeconds*1000L);
        using var form=new Form {
            Text=Program.Brand,
            FormBorderStyle=FormBorderStyle.FixedDialog,
            StartPosition=FormStartPosition.CenterScreen,
            MaximizeBox=false,
            MinimizeBox=false,
            ShowInTaskbar=true,
            TopMost=true,
            AutoSize=true,
            AutoSizeMode=AutoSizeMode.GrowAndShrink,
            MinimumSize=new Size(380,140),
            Padding=new Padding(16)
        };
        var layout=new FlowLayoutPanel {
            FlowDirection=FlowDirection.TopDown,
            AutoSize=true,
            WrapContents=false,
            Dock=DockStyle.Fill
        };
        var label=new Label {
            Text=text,
            AutoSize=true,
            MaximumSize=new Size(460,0),
            Margin=new Padding(0,0,0,14)
        };
        var buttons=new FlowLayoutPanel {
            FlowDirection=FlowDirection.RightToLeft,
            AutoSize=true,
            WrapContents=false,
            Dock=DockStyle.Right
        };
        var noButton=new Button {Text=L.T("Cancel"),DialogResult=DialogResult.No,AutoSize=true,Padding=new Padding(8,4,8,4)};
        var yesButton=new Button {Text=L.T("Apply"),DialogResult=DialogResult.Yes,AutoSize=true,Padding=new Padding(8,4,8,4)};
        buttons.Controls.Add(noButton);
        buttons.Controls.Add(yesButton);
        layout.Controls.Add(label);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton=noButton;
        form.CancelButton=noButton;
        using var timer=new System.Windows.Forms.Timer {Interval=remainingMs};
        timer.Tick+=(_,_)=>{
            timer.Stop();
            form.DialogResult=DialogResult.Cancel;
            form.Close();
        };
        form.Shown+=(_,_)=>{
            noButton.Focus();
            timer.Start();
        };
        return form.ShowDialog();
    }

    internal static int Run(string[] args) {
        if(args.Length is not (4 or 5) || args[1].Length!=64 || !args[1].All(Uri.IsHexDigit) ||
            args.Length==5 && args[4]!="private" ||
            !L.Languages.ContainsKey(args[2]) ||
            !long.TryParse(args[3],NumberStyles.None,CultureInfo.InvariantCulture,out long deadline) ||
            !StartupManager.IsCurrentProcessElevated())return 5;
        if(!IsDeadlineValid(deadline,DateTimeOffset.UtcNow))return 3;
        try {
            var configs=StartupManager.BuildDefaultConfigs().Where(c=>c.RequiresAdmin &&
                !string.IsNullOrEmpty(c.ApprovedSubKey) &&
                c.Hive==Microsoft.Win32.RegistryHive.LocalMachine).ToArray();
            var manager=new StartupManager(configs,StartupManager.IsCurrentProcessElevated);
            StartupItem Find()=>manager.LoadAll().Single(x=>!x.IsCritical && Fingerprint(x)==args[1]);
            var item=Find();
            L.Use(args[2]);
            var question=item.Enabled?L.T("Disable startup for all users?"):L.T("Enable startup for all users?");
            bool privacy=args.Length==5;
            string details=privacy?"":"\n"+item.Name+"\n"+item.Command;
            if(ShowTimedConfirmation(question+details,deadline)!=DialogResult.Yes)return 2;
            if(DateTimeOffset.UtcNow.ToUnixTimeSeconds()>=deadline)return 3;
            manager.SetEnabled(Find(),!item.Enabled);
            return 0;
        }catch{return 1;}
    }
}
