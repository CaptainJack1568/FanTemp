// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;
using static FanTemp.src.UI.FanLabels;

namespace FanTemp.src.UI.SettingsPage;

internal sealed partial class FanPage : SettingsPageBase
{
    private const int WidthUnits = 592;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Font _headingFont = UIFonts.Bold(9);
    private readonly Font _hintFont = UIFonts.Regular(8);
    private readonly ToolTip _sampleTip = new() { AutoPopDelay = 10000 };
    private Panel? _overviewActions;
    private int _extraHeight;
    private sealed class PageRow(int start) : Panel
    {
        public int Start { get; } = start;
        public List<(Panel Line, int Height, int Extra)> Lines { get; } = [];
    }
    private readonly Func<FanSnapshot> _read;
    private readonly Func<IReadOnlyList<FanSpeed>> _readSpeeds;
    private IReadOnlyList<FanSpeed> _speeds = [];
    private readonly FanEngine _preview = new();
    private FanSnapshot _snapshot = new([], [], null);
    private readonly List<Action> _live = new();
    private readonly List<Action> _speedLabels = new();
    private readonly Stack<FanRule> _history = new();
    private FanChannel? _editing;
    private FanRule? _clipboard;
    private FanRule _offline = NewRule("");
    private int _ruleIndex;
    private int _y;
    private bool _advanced;
    private bool _testing;
    private bool _rescanning;
    private bool _offlineMode;
    private bool _built;
    private FanSettings Plan => Config.Fans;
    private FanProfile Profile => Plan.Profiles[Plan.Mode];
    private static FanRuntime? Runtime => HardwareMonitor.Instance?.Fans;
    private string? RuntimeIssue => _snapshot.Error != null ? FanLabels.Error(_snapshot) :
        _snapshot.Waiting != null ? FanLabels.Waiting(_snapshot) : null;
    private static int S(int n) => UIUtils.S(n);
    private static string T(string key) => LanguageManager.T("Fan." + key);
    private static Color Warning => Color.FromArgb(138, 82, 0);
    private static Color Accent => Color.FromArgb(0, 95, 184);

    public FanPage() : this(() => Runtime?.Snapshot ?? new([], [], null)) { }

    internal FanPage(Func<FanSnapshot> read, Func<IReadOnlyList<FanSpeed>>? readSpeeds = null)
    {
        _read = read;
        _readSpeeds = readSpeeds ?? (() => UI?.FanSpeeds ?? []);
        BackColor = UIColors.MainBg;
        AutoScroll = true;
        _timer.Tick += (_, _) =>
        {
            if (Parent == null) { _timer.Stop(); return; }
            if (!Visible || _rescanning) return;
            Runtime?.Refresh();
            var next = _read();
            bool different = !_snapshot.Devices.Select(d => (d.Id, d.Name, d.Kind, d.BoardModel))
                .SequenceEqual(next.Devices.Select(d => (d.Id, d.Name, d.Kind, d.BoardModel)))
                || !_snapshot.Temperatures.Select(t => t.Id).SequenceEqual(next.Temperatures.Select(t => t.Id));
            _snapshot = next;
            if (different && !_offlineMode) Build();
            else RefreshValues();
        };
        ParentChanged += (_, _) =>
        {
            if (Parent != null) return;
            _timer.Stop();
            EndTest();
        };
    }

    public override void OnShow()
    {
        Runtime?.Refresh();
        _snapshot = _read();
        Build();
        _timer.Start();
        UI?.RefreshVisiblePanel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _sampleTip.Dispose(); EndTest(); _headingFont.Dispose(); _hintFont.Dispose(); }
        base.Dispose(disposing);
    }

    private void EndTest()
    {
        if (_testing) Runtime?.EndTest();
        _testing = false;
    }

    private void Build()
    {
        SuspendLayout();
        try
        {
            _built = false;
            _overviewActions = null;
            _extraHeight = 0;
            _sampleTip.RemoveAll();
            ClearAndDispose(Controls);
            // Removing the focused button can scroll its replacement into view.
            // Reset only after the last old row has released focus.
            AutoScrollPosition = Point.Empty;
            _live.Clear();
            _speedLabels.Clear();
            _preview.Reset();
            _y = 18;
            if (_offlineMode) OfflineEditor();
            else if (_editing == null) Overview();
            else EditChannel(_editing);
            AutoScrollMinSize = new Size(0, S(_y + 12));
            _built = true;
            RefreshValues();
        }
        finally { ResumeLayout(true); }
    }

    private void RefreshValues()
    {
        RefreshSpeeds();
        if (_built) foreach (var refresh in _live) refresh();
    }

    internal void RefreshSpeeds()
    {
        _speeds = _readSpeeds();
        if (_built) foreach (var refresh in _speedLabels) refresh();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        var viewport = ClientSize;
        if (_built) ArrangeRows();
        base.OnLayout(e);
        // AutoScroll may have added or removed the vertical scrollbar.
        if (_built && ClientSize != viewport) ArrangeRows();
    }

    private void ArrangeRows()
    {
        // Grow compact rows toward the regular settings height without rebuilding
        // controls or moving keyboard focus when the window changes size.
        int width = Math.Clamp(ClientSize.Width - S(40), S(WidthUnits), S(960));
        int left = Math.Max(0, (ClientSize.Width - width) / 2) + AutoScrollPosition.X;
        int spare = Math.Clamp(ClientSize.Height - AutoScrollMinSize.Height, 0, S(_extraHeight));
        int used = 0;
        int Stretch() => _extraHeight == 0 ? 0 : spare * used / _extraHeight;
        foreach (PageRow row in Controls)
        {
            int start = Stretch();
            int top = S(row.Start) + start;
            int height = row.Height;
            int offset = 0;
            foreach (var (line, minimum, extra) in row.Lines)
            {
                int y = offset == 0 ? 1 : height;
                used += extra;
                offset += minimum;
                height = S(offset) + Stretch() - start;
                line.SetBounds(1, y, width - 2, height - y - 1);
            }
            if (row == _overviewActions)
                top = Math.Max(ClientSize.Height, AutoScrollMinSize.Height) - S(12) - height;
            row.SetBounds(left, top + AutoScrollPosition.Y, width, height);
        }
    }

    private void Rebuild()
    {
        // Finish the current native control event before removing its sender.
        if (!IsHandleCreated) { Build(); return; }
        BeginInvoke((Action)(() => { if (!IsDisposed && Parent != null) Build(); }));
    }

    private PageRow Row(int height, bool card = false, int gap = 6)
    {
        var row = new PageRow(_y)
        {
            Bounds = new Rectangle(S(18), S(_y), S(WidthUnits), S(height)),
            BackColor = card ? UIColors.CardBg : BackColor,
            TabIndex = Controls.Count
        };
        if (card)
        {
            row.SizeChanged += (_, _) => row.Invalidate();
            row.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, row.ClientRectangle, UIColors.Border, ButtonBorderStyle.Solid);
        }
        Controls.Add(row);
        _y += height + gap;
        return row;
    }

    private static C Place<C>(Panel panel, C item, int x, int width, int height = 28, int y = -1) where C : Control
    {
        int originalHeight = panel.Height;
        item.Bounds = new Rectangle(S(x), y < 0 ? (panel.Height - S(height)) / 2 : S(y), S(width), S(height));
        item.TabIndex = panel.Controls.Count;
        panel.Controls.Add(item);
        panel.SizeChanged += (_, _) =>
        {
            int Edge(int pos) => S(pos) + (panel.ClientSize.Width - S(WidthUnits)) * pos / WidthUnits;
            int top = y < 0 ? (panel.Height - item.Height) / 2 : S(y) + (panel.Height - originalHeight) / 2;
            item.SetBounds(Edge(x), top, Edge(x + width) - Edge(x), item.Height, BoundsSpecified.Location | BoundsSpecified.Width);
        };
        return item;
    }

    private Label Caption(Panel row, string value, int x, int width, bool heading = false, int y = -1, int height = 26)
    {
        var label = new Label
        {
            Text = value, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false,
            ForeColor = heading ? UIColors.TextMain : UIColors.TextSub
        };
        if (heading) label.Font = _headingFont;
        return Place(row, label, x, width, height, y);
    }

    private static LiteButton Button(Panel row, string text, int x, int width, Action action, bool primary = false, int height = 30)
    {
        var button = Place(row, new LiteButton(text, primary), x, width, height);
        if (primary) button.BackColor = Accent;
        button.Click += (_, _) => action();
        return button;
    }

    private LiteButton Choice(Panel row, string title, string[] items, int index, int x, int width, Action<int> change)
    {
        var result = new LiteButton(index < 0 ? title : items[index])
        {
            AccessibleName = title + "  " + (index >= 0 ? items[index] : ""),
            TextAlign = ContentAlignment.MiddleLeft,
            TextImageRelation = TextImageRelation.Overlay,
            AutoEllipsis = true, UseMnemonic = false, Enabled = items.Length > 0,
            Padding = UIUtils.S(new Padding(3, 0, 13, 0))
        };
        Place(row, result, x, width, 29);
        result.Paint += (_, e) => ControlPaint.DrawComboButton(e.Graphics, result.Width - S(17),
            (result.Height - S(14)) / 2, S(14), S(14), ButtonState.Flat);
        result.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            for (int i = 0; i < items.Length; ++i)
            {
                int selected = i;
                var option = new ToolStripMenuItem(items[i].Replace("&", "&&")) { Checked = i == index };
                option.Click += (_, _) =>
                {
                    index = selected;
                    result.Text = items[selected];
                    result.AccessibleName = title + "  " + result.Text;
                    change(selected);
                };
                menu.Items.Add(option);
            }
            menu.Closed += (_, _) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)menu.Dispose); else menu.Dispose(); };
            menu.Show(result, new Point(0, result.Height));
        };
        return result;
    }

    private static NumericUpDown Number(Panel row, string title, int value, int min, int max, int step, int x, int width, Action<int> change)
    {
        var number = new NumericUpDown
        {
            AccessibleName = title, Minimum = min, Maximum = max, Increment = step, Value = Math.Clamp(value, min, max),
            TextAlign = HorizontalAlignment.Center, BorderStyle = BorderStyle.FixedSingle
        };
        Place(row, number, x, width, 24);
        number.ValueChanged += (_, _) => change(decimal.ToInt32(number.Value));
        return number;
    }

    private static bool Ask(IWin32Window owner, string message) =>
        MessageBox.Show(owner, message, T("Title"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void FileAction(Action operation)
    {
        try { operation(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidDataException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            MessageBox.Show(this, T("Error") + "\n" + error.Message, T("Title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private string SensorName(string id)
    {
        if (Plan.SensorNames.TryGetValue(id, out var alias)) return alias;
        var source = _snapshot.Temperatures.FirstOrDefault(t => t.Id == id);
        return source == null ? id : FanLabels.Temperature(source, _snapshot);
    }

    // Use only explicit header names. Neither a channel index nor an RPM is a role.
    private static string? RoleKey(FanDevice device)
    {
        string port = Port(device.Name).ToUpperInvariant().Replace("_", "").Replace(" ", "").Replace("-", "");
        port = port.TrimEnd("0123456789#".ToCharArray());
        if (port.Contains("PUMP")) return "Pump";
        return port switch
        {
            "CPUFAN" or "CPUOPT" => "CpuFan",
            "CHAFAN" or "SYSFAN" or "CHASSISFAN" or "SYSTEMFAN" or "CASEFAN" => "CaseFan",
            "GPUFAN" => "GpuFan",
            _ when device.Kind is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GpuFan",
            _ => null
        };
    }

    private void SpeedLabel(Panel row, string id, int x, int width, Label? duty = null)
    {
        var speed = Caption(row, "", x, width);
        speed.TextAlign = duty == null ? ContentAlignment.MiddleRight : ContentAlignment.MiddleCenter;
        _speedLabels.Add(() =>
        {
            var device = _snapshot.Devices.FirstOrDefault(d => d.Id == id);
            var matches = _speeds.Where(s => s.ControlId == id && s.Name == device?.Name).Take(2).ToArray();
            var reading = matches.Length == 1 ? matches[0] : null;
            int? rpm = reading?.Rpm;
            speed.Text = device == null ? T("Missing") : $"{rpm ?? 0} RPM";
            speed.ForeColor = device == null ? Warning : rpm > 0 ? Accent : UIColors.TextSub;
            string label = device == null ? Port(id) : FanLabels.Channel(device);
            speed.AccessibleName = $"{label} · {T("Tachometer")} · {(rpm == null ? T("NoReading") : speed.Text)}";
            if (duty == null) return;
            string text = rpm is not > 0 ? "" : reading?.ControlPercent is int actual ? $"{actual}%" :
                device?.Percent is int sent ? $"{sent}%\n{T("Live")}" : "";
            duty.Text = text;
            duty.Visible = text.Length != 0;
            duty.AccessibleName = text.Length == 0 ? "" : $"{label} · {text}";
            duty.Font = text.Contains('\n') ? _hintFont : Font;
        });
    }

    // Use the settings panel's header, border and inset row dividers. Keep the
    // height in logical units so each boundary rounds only once at fractional DPI.
    private PageRow Section(string title, out Panel header, int headingWidth = WidthUnits - 30)
    {
        var section = Row(0, true, 12);
        header = SectionLine(section, 36, 40);
        header.BackColor = UIColors.GroupHeader;
        Caption(header, title, 15, headingWidth, true);
        return section;
    }

    private Panel SectionLine(PageRow section, int height, int preferred, bool divider = false)
    {
        bool header = section.Lines.Count == 0;
        var line = new Panel
        {
            Size = new Size(S(WidthUnits), S(height) - 1),
            BackColor = UIColors.CardBg,
            TabIndex = section.Controls.Count
        };
        line.SizeChanged += (_, _) => line.Invalidate();
        if (divider || header) line.Paint += (_, e) =>
        {
            int inset = header ? 0 : S(18);
            using var pen = new Pen(header ? UIColors.Border : UIColors.SidebarBg);
            e.Graphics.DrawLine(pen, inset, line.Height - 1, line.Width - inset, line.Height - 1);
        };
        section.Lines.Add((line, height, preferred - height));
        _extraHeight += preferred - height;
        _y += height;
        section.Controls.Add(line);
        return line;
    }

    private void BoardHint(PageRow section, IReadOnlyList<FanDevice> devices)
    {
        var info = SectionLine(section, 22, 32);
        var hint = Caption(info, "", 18, WidthUnits - 36, height: 20);
        hint.Font = _hintFont;
        _live.Add(() =>
        {
            var running = _speeds.Where(s => s.OnBoard && s.Rpm > 0 &&
                devices.Any(d => Model(d.Name) == Model(s.Name))).ToArray();
            var soleMatch = running.Length == 1
                ? devices.FirstOrDefault(d => d.Id == running[0].ControlId && d.Name == running[0].Name) : null;
            if (soleMatch != null && RoleKey(soleMatch) == null &&
                !Profile.Channels.Any(c => c.Id == soleMatch.Id && !string.IsNullOrWhiteSpace(c.Name)))
                hint.Text = $"{Port(soleMatch.Name)}   ·   {T("SingleTachHint")}";
            else hint.Text = T("IdentifyHint");
        });
    }

    private async void Rescan()
    {
        if (_rescanning || HardwareMonitor.Instance is not { CanRescan: true } monitor) return;
        _rescanning = true;
        RefreshValues();
        try { await Task.Run(monitor.RescanHardware); }
        finally { _rescanning = false; }
        if (IsDisposed || Parent == null) return;
        UI?.RefreshVisiblePanel();
        Runtime?.Refresh();
        _snapshot = _read();
        Rebuild();
    }

    private void Overview()
    {
        var main = Section(T("Title"), out var title, 160);
        var state = Caption(title, "", 184, 224);
        state.TextAlign = ContentAlignment.MiddleRight;
        _live.Add(() =>
        {
            (state.Text, state.ForeColor) = _snapshot.Waiting != null ? ("●  " + T("WaitingTemp"), Warning) :
                Runtime?.IsRunning == true ? ("●  " + T("Active"), Accent) : (T("Stopped"), UIColors.TextSub);
        });
        var rescan = Button(title, T("Rescan"), 424, 152, Rescan, height: 28);
        _live.Add(() => rescan.Enabled = !_rescanning && HardwareMonitor.Instance?.CanRescan == true);
        var summary = SectionLine(main, 34, 48);
        var enable = new LiteCheck(Plan.Enabled, T("Enable")) { AutoSize = false };
        Place(summary, enable, 14, 232);
        enable.CheckedChanged += (_, _) => Plan.Enabled = enable.Checked;
        var sample = Caption(summary, T("Sample"), 302, 120);
        var interval = Number(summary, T("Sample"), Plan.IntervalMs, 100, 5000, 100, 430, 96, v => Plan.IntervalMs = v);
        var units = Caption(summary, "ms", 536, 44);
        foreach (var item in new Control[] { sample, interval, units })
        {
            item.AccessibleDescription = T("SampleHint");
            _sampleTip.SetToolTip(item, item.AccessibleDescription);
        }

        var modes = SectionLine(main, 30, 40);
        for (int i = 0; i < 4; ++i)
        {
            int mode = i;
            Button(modes, T(FanActions.ModeNames[i]), 16 + i * 142, 134, () => { Plan.Mode = mode; Rebuild(); }, Plan.Mode == mode, 28);
        }

        var statusRow = SectionLine(main, 22, 32);
        var status = Caption(statusRow, "", 16, 403, height: 20);
        var refresh = Caption(statusRow, T("AutoRefresh"), 420, 156, height: 20);
        status.Font = refresh.Font = _hintFont;
        refresh.TextAlign = ContentAlignment.MiddleRight;
        _live.Add(() =>
        {
            string? issue = RuntimeIssue;
            status.Text = issue ?? T("Draft");
            status.ForeColor = issue == null ? UIColors.TextSub : Warning;
        });

        // Only the runtime's controllable outputs create rows. Readings never add devices.
        var devices = _snapshot.Devices;
        if (devices.Count == 0)
        {
            var empty = Row(100, true, 12);
            Caption(empty, T("NoDevice"), 16, 560, false, 10, 39).ForeColor = Warning;
            Caption(empty, T("ThisPC"), 16, 560, false, 51, 36);
        }
        foreach (var group in devices.GroupBy(DeviceGroup))
        {
            var section = Section(group.Key, out _);
            if (group.Any(d => d.Kind is HardwareType.SuperIO or HardwareType.Motherboard))
                BoardHint(section, group.ToList());
            foreach (var device in group) ChannelRow(section, device);
        }

        void OpenEditor(FanChannel channel)
        {
            _editing = channel;
            _ruleIndex = 0;
            _advanced = false;
            _history.Clear();
            Rebuild();
        }

        void ChannelRow(PageRow section, FanDevice device)
        {
            string id = device.Id;
            var channel = Profile.Channels.FirstOrDefault(c => c.Id == id) ?? new FanChannel { Id = id };
            string? role = channel.Name;
            if (string.IsNullOrWhiteSpace(role) || role == id || role == device.Name || role == Port(device.Name))
                role = RoleKey(device) switch
                {
                    null or "GpuFan" => null,
                    string key => T(key)
                };
            var row = SectionLine(section, role == null ? 32 : 38, 44, divider: true);
            Caption(row, Port(device.Name), 18, 106).ForeColor = UIColors.TextMain;
            string description = channel.Mode switch
            {
                FanMode.Fixed => $"{T("Fixed")}  {channel.FixedPercent}%",
                FanMode.Curve => T("Curve"),
                _ => T("Hardware")
            };
            if (role == null)
                Caption(row, description, 128, 164);
            else
            {
                Caption(row, role, 128, 164, false, 0, 18).ForeColor = UIColors.TextMain;
                Caption(row, description, 128, 164, false, 18, 18);
            }
            var duty = Caption(row, "", 410, 88, height: 30);
            duty.TextAlign = ContentAlignment.MiddleCenter;
            duty.ForeColor = Accent;
            SpeedLabel(row, id, 296, 110, duty);
            Button(row, T("Edit") + "  ›", 498, 78, () => OpenEditor(channel), height: 26).AccessibleName =
                string.Join(" · ", new[] { T("Edit"), role, FanLabels.Channel(device) }.Where(text => !string.IsNullOrEmpty(text)));
        }

        // Saved rules for unavailable hardware can still be rebound or reset.
        var missing = Profile.Channels.Where(c => !devices.Any(d => d.Id == c.Id)).ToArray();
        if (missing.Length > 0)
        {
            Choice(Row(36, gap: 0), $"{T("UnmatchedRules")} ({missing.Length})  ·  {T("Bind")}",
                missing.Select(c => string.IsNullOrWhiteSpace(c.Name) ? Port(c.Id) : c.Name).ToArray(),
                -1, 0, WidthUnits, i => OpenEditor(missing[i]));
        }

        var actions = _overviewActions = Row(32, gap: 0);
        Button(actions, T("Curve") + " · " + T("Preview"), 0, 202, () => { _offlineMode = true; _history.Clear(); Rebuild(); }, height: 32);
        var copy = Place(actions, new LiteButton(T("CopyProfile")), 212, 165, 32);
        copy.Enabled = Profile.Channels.Count > 0;
        copy.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            for (int i = 0; i < 4; ++i)
            {
                int mode = i;
                if (mode == Plan.Mode) continue;
                menu.Items.Add(T("CopyTo") + " " + T(FanActions.ModeNames[i]), null, (_, _) =>
                {
                    if (Plan.Profiles[mode].Channels.Count == 0 || Ask(this, T("Overwrite")))
                        Plan.Profiles[mode] = Profile.DeepClone();
                });
            }
            menu.Closed += (_, _) => BeginInvoke((Action)menu.Dispose);
            menu.Show(copy, new Point(0, copy.Height));
        };
        Button(actions, T("Backup"), 387, 99, Backup, height: 32);
        Button(actions, T("Load"), 496, 96, LoadBackup, height: 32);
    }

    private void Backup() => FileAction(() =>
    {
        using var picker = new SaveFileDialog { Title = T("Backup"), Filter = "FanTemp|*.tfc", DefaultExt = "tfc",
            RestoreDirectory = true, OverwritePrompt = true, InitialDirectory = AppContext.BaseDirectory };
        if (picker.ShowDialog(this) == DialogResult.OK) FanBackup.Write(picker.FileName, Plan);
    });

    private void LoadBackup()
    {
        using var picker = new OpenFileDialog { Title = T("Load"), Filter = "FanTemp|*.tfc", RestoreDirectory = true };
        if (picker.ShowDialog(this) != DialogResult.OK || !Ask(this, T("LoadWarning"))) return;
        FileAction(() =>
        {
            Config.Fans = FanBackup.Read(picker.FileName);
            Config.FanBinding = "";
            MessageBox.Show(this, T("LoadDone"), T("Title"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            Rebuild();
        });
    }
}
