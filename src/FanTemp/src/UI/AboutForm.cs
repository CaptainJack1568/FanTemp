using System.Diagnostics;
using System.Reflection;
using FanTemp.src.Core;
using FanTemp.src.UI.Controls;

namespace FanTemp;

public sealed class AboutForm : Form
{
    public AboutForm()
    {
        Text = LanguageManager.T("Fan.About");
        Icon = Properties.Resources.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(420, 294);
        BackColor = UIColors.CardBg;
        Font = UIFonts.Regular(10);
        var items = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 18, 20, 15), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        Controls.Add(items);
        var version = typeof(AboutForm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        items.Controls.Add(new Label { Text = $"FanTemp {version}", Font = UIFonts.Bold(17), AutoSize = true });
        items.Controls.Add(new Label { Text = LanguageManager.T("Fan.Description"), AutoSize = true });
        items.Controls.Add(new Label { Text = LanguageManager.T("Fan.Project"), Margin = new Padding(3, 22, 0, 4), ForeColor = UIColors.TextSub, AutoSize = true });
        foreach (string repo in new[] { "Diorser/LiteMonitor", "lich426/FanCtrl", "LibreHardwareMonitor/LibreHardwareMonitor" })
        {
            var link = new LinkLabel { Text = repo, AutoSize = true, Margin = new Padding(3, 3, 0, 2) };
            link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("https://github.com/" + repo) { UseShellExecute = true });
            items.Controls.Add(link);
        }
        items.Controls.Add(new Label { Text = "GPL-3.0   ·   THIRD-PARTY-NOTICES.md", AutoSize = true, ForeColor = UIColors.TextSub, Margin = new Padding(3, 14, 0, 0) });
        var ok = new LiteButton(LanguageManager.T("Menu.OK"), true) { DialogResult = DialogResult.OK, Location = new Point(316, 242) };
        Controls.Add(ok);
        ok.BringToFront();
        AcceptButton = CancelButton = ok;
    }
}
