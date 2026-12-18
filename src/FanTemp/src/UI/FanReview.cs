// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;

namespace FanTemp.src.UI;

// The settings page and the tray use the same summary. No hardware access here.
internal sealed class FanReview : UserControl
{
    private readonly Font _title = UIFonts.Bold(12);
    private readonly Font _bold = UIFonts.Bold(9);
    private readonly Font _body = UIFonts.Regular(9);
    private readonly Font _small = UIFonts.Regular(8);
    internal LiteButton BackButton { get; }
    internal LiteButton ApplyButton { get; }
    private static int S(int value) => UIUtils.S(value);
    private static string T(string key) => LanguageManager.T("Fan." + key);

    internal FanReview(FanSettings live, FanSettings draft, FanSnapshot snapshot, bool tray = false)
    {
        Dock = DockStyle.Fill;
        Font = _body;
        BackColor = UIColors.MainBg;
        var card = new Panel { BackColor = UIColors.CardBg };
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var list = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = UIColors.Border
        };
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        scroll.Controls.Add(list);

        Label TextLine(string text, Font font, Color color) => new()
        {
            Text = text, Font = font, ForeColor = color, UseMnemonic = false, AutoSize = true,
            Dock = DockStyle.Top, Margin = Padding.Empty, Padding = UIUtils.S(new Padding(0, 1, 0, 1))
        };
        void Cell(int col, Color background, bool span, params Label[] labels)
        {
            if (col == 0)
            {
                list.RowCount++;
                list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            var panel = new Panel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = UIUtils.S(new Padding(14, 9, 12, 9)), BackColor = background,
                Margin = new Padding(col == 0 ? 1 : 0, list.RowCount == 1 ? 1 : 0, 1, 1)
            };
            foreach (var label in labels.Reverse()) panel.Controls.Add(label);
            panel.ClientSizeChanged += (_, _) =>
            {
                int width = panel.ClientSize.Width - panel.Padding.Horizontal;
                if (width > 0)
                    foreach (var label in labels) label.MaximumSize = new Size(width, 0);
            };
            list.Controls.Add(panel, col, list.RowCount - 1);
            if (span) list.SetColumnSpan(panel, 2);
        }

        var active = draft.Profiles[draft.Mode].Channels.Where(c => c.Mode != FanMode.Hardware).ToArray();
        var previous = live.Enabled ? live.Profiles[live.Mode].Channels.Where(c => c.Mode != FanMode.Hardware).ToArray() : [];
        bool changedInterval = live.Enabled && live.IntervalMs != draft.IntervalMs;
        string profile = T(FanActions.ModeNames[draft.Mode]);
        string interval = $"{T("Sample")}  {draft.IntervalMs} ms";
        if (changedInterval) interval += $"  ({T("ReviewChanged")})";
        Cell(0, UIColors.CardBg, true, TextLine(T("ReviewTitle"), _title, UIColors.TextMain),
            TextLine($"{profile}     ·     {interval}", _body, UIColors.TextSub));
        Cell(0, UIColors.GroupHeader, false, TextLine(T("ReviewPort"), _bold, UIColors.TextMain));
        Cell(1, UIColors.GroupHeader, false, TextLine(T("ReviewRule"), _bold, UIColors.TextMain));

        void Port(FanChannel channel, FanDevice? device)
        {
            string name = device == null ? T("Missing") : FanLabels.Port(device.Name);
            if (!string.IsNullOrWhiteSpace(channel.Name) && channel.Name != name && channel.Name != device?.Name)
                name += $"  ·  {channel.Name}";
            var labels = new List<Label> { TextLine(name, _bold, UIColors.TextMain) };
            if (device != null) labels.Add(TextLine(FanLabels.DeviceGroup(device), _small, UIColors.TextSub));
            Cell(0, UIColors.CardBg, false, labels.ToArray());
        }

        bool changed = !live.Enabled || changedInterval || previous.Length != active.Length;
        foreach (var channel in active)
        {
            var device = snapshot.Devices.First(d => d.Id == channel.Id);
            Port(channel, device);
            var before = previous.FirstOrDefault(c => c.Id == channel.Id);
            bool edited = !SameOutput(before, channel);
            changed |= edited;
            var details = new List<Label>();
            if (channel.Mode == FanMode.Fixed)
                details.Add(TextLine($"{T("Fixed")}  {channel.FixedPercent}%", _body, UIColors.TextMain));
            else
            {
                foreach (var rule in channel.Rules)
                {
                    var source = snapshot.Temperatures.First(t => t.Id == rule.SensorId);
                    string sensor = FanLabels.Port(source.Name);
                    string model = FanLabels.TemperatureGroup(FanLabels.Model(source.Name), snapshot);
                    details.Add(TextLine(T("FollowTemp").Replace("{0}", sensor), _body, UIColors.TextMain));
                    if (model.Length != 0 && model != FanLabels.DeviceGroup(device))
                        details.Add(TextLine(model, _small, UIColors.TextSub));
                }
                if (channel.Rules.Count > 1) details.Add(TextLine(T("Highest"), _small, UIColors.TextSub));
            }
            if (live.Enabled && edited)
                details.Add(TextLine(T("ReviewChanged"), _small, UIColors.Primary));
            Cell(1, UIColors.CardBg, false, details.ToArray());
        }
        foreach (var old in previous.Where(c => active.All(a => a.Id != c.Id)))
        {
            Port(old, snapshot.Devices.FirstOrDefault(d => d.Id == old.Id));
            Cell(1, UIColors.CardBg, false, TextLine(T("Restore"), _body, UIColors.TextMain));
        }
        if (!changed)
            Cell(0, UIColors.GroupHeader, true, TextLine(T("ReviewSame"), _body, UIColors.TextSub));

        // Keep the safety reminder and both actions visible when the list scrolls.
        var footer = new Panel { Dock = DockStyle.Bottom, BackColor = UIColors.CardBg };
        var note = TextLine(T("ApplyWarn"), _body, Color.FromArgb(125, 75, 0));
        note.AutoSize = false;
        note.Dock = DockStyle.Fill;
        note.Padding = UIUtils.S(new Padding(20, 12, 20, 0));
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = S(60), FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = UIUtils.S(new Padding(0, 14, 17, 0))
        };
        BackButton = new LiteButton(tray ? LanguageManager.T("Menu.Cancel") : T("BackToEdit")) { TabIndex = 0 };
        ApplyButton = new LiteButton(T(live.Enabled ? "ApplyChanges" : "StartControl"), true) { TabIndex = 1 };
        foreach (var button in new[] { ApplyButton, BackButton })
        {
            button.Width = Math.Max(S(100), TextRenderer.MeasureText(button.Text, button.Font).Width + S(32));
            buttons.Controls.Add(button);
        }
        footer.Controls.Add(note);
        footer.Controls.Add(buttons);
        card.Controls.Add(scroll);
        card.Controls.Add(footer);
        Controls.Add(card);

        // Keep the buttons next to the summary even in a maximized settings
        // window. Only the table scrolls when there are many channels.
        void FitCard()
        {
            int width = Math.Min(S(760), Math.Max(S(300), ClientSize.Width - S(40)));
            card.Width = width;
            int textHeight = TextRenderer.MeasureText(note.Text, note.Font,
                new Size(width - note.Padding.Horizontal, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            footer.Height = textHeight + note.Padding.Vertical + buttons.Height + S(2);
            int height = Math.Min(Math.Max(1, ClientSize.Height - S(40)), list.Height + footer.Height);
            card.SetBounds((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
        }
        ClientSizeChanged += (_, _) => FitCard();
        Load += (_, _) => FitCard();
        FitCard();
    }

    // Display comparison only. The complete draft still goes through the same binding checks.
    private static bool SameOutput(FanChannel? old, FanChannel next) =>
        old != null && old.Mode == next.Mode && (next.Mode == FanMode.Fixed
            ? old.FixedPercent == next.FixedPercent
            : JsonSerializer.Serialize(old.Rules) == JsonSerializer.Serialize(next.Rules));

    internal static bool ShowTray(Form owner, FanSettings live, FanSettings draft, FanSnapshot snapshot)
    {
        using var window = new Form
        {
            Text = T("Title"), Icon = Properties.Resources.AppIcon, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen, MinimizeBox = false, MaximizeBox = false,
            ClientSize = UIUtils.S(new Size(620, 420)), MinimumSize = UIUtils.S(new Size(480, 340))
        };
        var review = new FanReview(live, draft, snapshot, tray: true);
        window.Controls.Add(review);
        review.BackButton.DialogResult = DialogResult.Cancel;
        review.ApplyButton.DialogResult = DialogResult.OK;
        window.CancelButton = review.BackButton;
        window.Shown += (_, _) => review.BackButton.Select();
        return window.ShowDialog(owner) == DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _title.Dispose(); _bold.Dispose(); _small.Dispose(); _body.Dispose(); }
    }
}
