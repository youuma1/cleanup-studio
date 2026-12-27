using System.Drawing;

namespace CleanupStudio;

// Host-only decisions and startup failures must also work without a usable renderer.
internal static class Prompt {
    internal static bool Show(string text,IWin32Window owner=null,bool question=false,bool dark=false){
        bool contrast=SystemInformation.HighContrast;
        var background=contrast?SystemColors.Window:dark?Color.FromArgb(25,30,40):Color.FromArgb(249,250,252);
        var foreground=contrast?SystemColors.WindowText:dark?Color.WhiteSmoke:Color.FromArgb(22,32,44);
        using var font=new Font("Segoe UI",10);
        using var window=new Form {
            Text=Program.Brand,StartPosition=owner==null?FormStartPosition.CenterScreen:FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,
            ShowInTaskbar=owner==null,Font=font,BackColor=background,ForeColor=foreground,
            AutoScaleMode=AutoScaleMode.Dpi,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(20)
        };
        var layout=new TableLayoutPanel {AutoSize=true,ColumnCount=1,RowCount=2,Dock=DockStyle.Fill};
        window.Controls.Add(layout);
        var message=new Label {Text=text,UseMnemonic=false,AutoSize=true,MaximumSize=new Size(460,0),Margin=new Padding(0,0,0,18)};
        layout.Controls.Add(message);
        var actions=new FlowLayoutPanel {AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Right};
        layout.Controls.Add(actions);
        Button Add(string label,DialogResult result){
            var button=new Button {Text=label,AutoSize=true,MinimumSize=new Size(100,36),
                FlatStyle=FlatStyle.Flat,DialogResult=result,Padding=new Padding(8,3,8,3)};
            button.FlatAppearance.BorderColor=contrast?foreground:Color.Gray;
            actions.Controls.Add(button);
            return button;
        }
        if(question)window.CancelButton=Add(L.T("Cancel"),DialogResult.Cancel);
        var primary=Add(question?L.T("Confirm"):"OK",DialogResult.OK);
        if(!contrast){primary.BackColor=Color.FromArgb(0,104,89);primary.ForeColor=Color.White;}
        window.AcceptButton=primary;
        return window.ShowDialog(owner)==DialogResult.OK;
    }
}
