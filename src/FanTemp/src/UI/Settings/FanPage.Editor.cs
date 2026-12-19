// SPDX-License-Identifier: GPL-3.0-only
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;
using static FanTemp.src.UI.FanLabels;

namespace FanTemp.src.UI.SettingsPage;

internal sealed partial class FanPage
{
    private static FanRule NewRule(string id, int minimum = 0, int maximum = 100) => new()
    {
        SensorId = id,
        Values = Enumerable.Range(0, 21).Select(i => Math.Clamp(Math.Clamp((i - 6) * 5 + 35, 35, 100), minimum, maximum)).ToList()
    };

    private void Back()
    {
        EndTest();
        if (_editing is { Mode: FanMode.Curve, Rules.Count: 0 })
            _editing.Mode = FanMode.Hardware;
        _editing = null;
        _offlineMode = false;
        _history.Clear();
        Rebuild();
    }

    private void EditChannel(FanChannel channel)
    {
        var device = _snapshot.Devices.FirstOrDefault(d => d.Id == channel.Id);
        string port = Port(device?.Name ?? channel.Id);
        var top = Row(32);
        Button(top, "‹  " + T("Back"), 0, 85, Back);
        Caption(top, T(FanActions.ModeNames[Plan.Mode]) + "   /   " + port, 101, 386, true);
        Button(top, T("Reset"), 500, 92, () =>
        {
            if (!Ask(this, T("ResetRule"))) return;
            Profile.Channels.RemoveAll(c => c.Id == channel.Id);
            Back();
        });
        void Commit()
        {
            int idx = Profile.Channels.FindIndex(c => c.Id == channel.Id);
            if (idx < 0) Profile.Channels.Add(channel);
            else Profile.Channels[idx] = channel;
        }

        if (device != null) Caption(Row(28), DeviceGroup(device), 0, WidthUnits, true).ForeColor = Accent;
        var nameRow = Row(35);
        Caption(nameRow, T("Name"), 0, 64);
        var name = Place(nameRow, new TextBox { Text = channel.Name, PlaceholderText = port,
            AccessibleName = T("Name"), MaxLength = 100 }, 66, 300, 24);
        name.TextChanged += (_, _) => { channel.Name = name.Text.Trim(); Commit(); };
        if (device != null)
        {
            Caption(nameRow, $"{T("Range")}   {device.Minimum} – {device.Maximum} %", 388, 200);
            var identification = Row(40);
            if (RoleKey(device) is string role)
                Caption(identification, T(role), 0, 220, true);
            else
            {
                Caption(identification, T("NameAfterCheck"), 0, 161);
                Button(identification, T("CpuFan"), 166, 90, () => name.Text = T("CpuFan"));
                Button(identification, T("CaseFan"), 262, 90, () => name.Text = T("CaseFan"));
                Button(identification, T("Pump"), 358, 70, () => name.Text = T("Pump"));
            }
            SpeedLabel(identification, channel.Id, 435, 150);
        }
        else
        {
            Caption(nameRow, T("Missing"), 384, 195).ForeColor = Warning;
            var bind = Row(38);
            var available = _snapshot.Devices.Where(d => !Profile.Channels.Any(c => c.Id == d.Id)).ToList();
            int selection = -1;
            Choice(bind, T("Channel"), available.Select(FanLabels.Channel).ToArray(), -1, 0, 432, i => selection = i);
            Button(bind, T("Bind"), 442, 150, () =>
            {
                if (selection < 0 || Profile.Channels.Any(c => c.Id == available[selection].Id)) return;
                Profile.Channels.RemoveAll(c => c.Id == channel.Id);
                channel.Id = available[selection].Id;
                Commit();
                Rebuild();
            }).Enabled = available.Count != 0;
        }

        var modes = Row(33);
        foreach (var mode in Enum.GetValues<FanMode>())
        {
            Button(modes, T(mode.ToString()), (int)mode * 200, 192, () =>
            {
                if (mode == channel.Mode) return;
                EndTest();
                channel.Mode = mode;
                if (mode != FanMode.Curve || channel.Rules.Count != 0) Commit();
                Rebuild();
            }, mode == channel.Mode);
        }

        if (channel.Mode == FanMode.Hardware)
        {
            Caption(Row(53, true), T("Hardware") + "   ·   " + T("Draft"), 12, 565, false, 5, 43);
            return;
        }
        if (channel.Mode == FanMode.Fixed)
        {
            var fixedRow = Row(57, true);
            Caption(fixedRow, T("Output"), 12, 140, true);
            Number(fixedRow, T("Fixed"), channel.FixedPercent, 0, 100, 1, 174, 80, value =>
            {
                channel.FixedPercent = value;
                RefreshValues();
            });
            Caption(fixedRow, "%", 266, 40);
            var test = Button(fixedRow, T("Test") + " · 5 s", 393, 184, () =>
            {
                if (Runtime == null || device == null) return;
                if (Runtime.IsTesting) { EndTest(); return; }
                int value = channel.FixedPercent;
                if (!Ask(this, $"{FanLabels.Channel(device)}   ·   {value}%\n\n{T("TestWarn")}")) return;
                Runtime.Test(device.Id, value);
                _testing = true;
            });
            _live.Add(() =>
            {
                test.Text = Runtime?.IsTesting == true ? T("CancelTest") : T("Test") + " · 5 s";
                test.Enabled = _snapshot.Waiting == null && device != null &&
                    channel.FixedPercent >= device.Minimum && channel.FixedPercent <= device.Maximum;
            });
            OutputSummary(channel);
            Caption(Row(40), T("Draft"), 0, WidthUnits);
            return;
        }

        var sources = Row(35);
        var availableSources = _snapshot.Temperatures.Where(t => channel.Rules.All(r => r.SensorId != t.Id)).ToList();
        string LabelFor(FanRule rule) => (_snapshot.Temperatures.Any(t => t.Id == rule.SensorId) ? "" : T("Missing") + " · ") + SensorName(rule.SensorId);
        void Pick(bool rebind)
        {
            var menu = TemperatureMenu(availableSources, source =>
            {
                if (rebind) channel.Rules[_ruleIndex].SensorId = source.Id;
                else
                {
                    channel.Rules.Add(NewRule(source.Id, device?.Minimum ?? 0, device?.Maximum ?? 100));
                    _ruleIndex = channel.Rules.Count - 1;
                }
                _history.Clear();
                Commit();
                Rebuild();
            });
            menu.Closed += (_, _) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)menu.Dispose); else menu.Dispose(); };
            menu.Show(sources, new Point(S(296), sources.Height));
        }

        Caption(sources, T("Sensor"), 0, 92);
        if (channel.Rules.Count == 0)
        {
            Button(sources, "+  " + T("AddSource"), 96, 180, () => Pick(false), true).Enabled = availableSources.Count != 0;
            Caption(Row(52, true), availableSources.Count == 0 ? T("SourceMissing") : T("Highest"), 12, 565);
            return;
        }
        _ruleIndex = Math.Clamp(_ruleIndex, 0, channel.Rules.Count - 1);
        var current = channel.Rules[_ruleIndex];
        Choice(sources, T("Sensor"), channel.Rules.Select(LabelFor).ToArray(), _ruleIndex, 93, 235,
            i => { _ruleIndex = i; _history.Clear(); Rebuild(); });
        Button(sources, "+ " + T("Add"), 335, 78, () => Pick(false)).Enabled = availableSources.Count != 0;
        Button(sources, T("Bind"), 420, 83, () => Pick(true)).Enabled = availableSources.Count != 0;
        Button(sources, T("Remove"), 510, 82, () =>
        {
            channel.Rules.Remove(current);
            if (channel.Rules.Count == 0) channel.Mode = FanMode.Hardware;
            _history.Clear();
            Rebuild();
        });
        Curve(current, channel);
    }

    internal ContextMenuStrip TemperatureMenu(IEnumerable<FanTemperature> sources, Action<FanTemperature> select)
    {
        var menu = new ContextMenuStrip();
        foreach (var group in sources.GroupBy(t => Model(t.Name)))
        {
            var items = menu.Items;
            if (group.Key.Length > 0)
            {
                string title = TemperatureGroup(group.Key, _snapshot);
                var hardware = new ToolStripMenuItem(title.Replace("&", "&&"));
                items.Add(hardware);
                items = hardware.DropDownItems;
            }
            foreach (var source in group)
            {
                string name = Plan.SensorNames.GetValueOrDefault(source.Id) ?? Port(source.Name);
                string value = source.Value is double v ? $"    {v:0.#} °C" : "";
                items.Add(name.Replace("&", "&&") + value, null, (_, _) => select(source)).ToolTipText = source.Id;
            }
        }
        return menu;
    }

    private void OutputSummary(FanChannel channel)
    {
        var row = Row(37, true);
        var output = Caption(row, "", 12, 566);
        _live.Add(() =>
        {
            var sourceValues = _snapshot.Temperatures.Where(t => t.Value is > 0)
                .ToDictionary(t => t.Id, t => t.Value!.Value);
            var result = _preview.Evaluate(channel, sourceValues);
            var device = _snapshot.Devices.FirstOrDefault(d => d.Id == channel.Id);
            bool outside = device != null && result.Percent is int percent && (percent < device.Minimum || percent > device.Maximum);
            string? issue = RuntimeIssue ?? (device == null ? T("Missing") :
                result.MissingInput ? T("SourceMissing") : outside ? T("Invalid") : null);
            output.ForeColor = issue == null ? Accent : Warning;
            string target = result.Percent is int value ? value + "%" : T("Hardware");
            string sent = device?.Percent is int actual ? $"     ·     {T("Live")}  {actual}%" : "";
            string source = result.SensorId is string id ? "     ·     " + SensorName(id) : "";
            output.Text = issue ?? $"{T("Preview")}  {target}{sent}{source}";
        });
    }

    private void OfflineEditor()
    {
        var top = Row(40);
        Button(top, "‹  " + T("Back"), 0, 90, Back);
        Caption(top, T("Curve") + "    /    " + T("Preview"), 110, 468, true);
        Caption(Row(37), T("UsePreset"), 0, WidthUnits);
        Curve(_offline, null);
    }

    private void Curve(FanRule rule, FanChannel? channel)
    {
        void Remember()
        {
            _history.Push(rule.DeepClone());
            if (_history.Count > 128)
            {
                var recent = _history.Take(100).Reverse().ToArray();
                _history.Clear();
                foreach (var item in recent) _history.Push(item);
            }
        }
        void Replace(FanRule next)
        {
            next.SensorId = rule.SensorId;
            if (channel == null) _offline = next;
            else channel.Rules[_ruleIndex] = next;
            Rebuild();
        }
        var graph = Place(Row(196, true), new FanCurveEditor(rule), 6, 580, 186);
        _live.Add(() => graph.Temperature = _snapshot.Temperatures.FirstOrDefault(t => t.Id == rule.SensorId)?.Value);
        var points = Row(33);
        Caption(points, T("Point"), 0, 53);
        bool updating = false;
        var temp = Number(points, "°C", graph.SelectedIndex * rule.Unit, 0, 100, rule.Unit, 54, 65, t =>
        {
            if (!updating) graph.SelectedIndex = (int)Math.Round((double)t / rule.Unit);
        });
        Caption(points, "°C", 122, 27);
        var pwm = Number(points, T("Output"), rule.Values[graph.SelectedIndex], 0, 100, rule.Unit, 153, 66, p =>
        {
            if (updating) return;
            Remember();
            rule.SetPoint(graph.SelectedIndex, p);
            graph.Invalidate();
            _preview.Reset();
            RefreshValues();
        });
        Caption(points, "%", 223, 23);
        Choice(points, T("Curve"), [T("Linear"), T("Step")], rule.Step ? 1 : 0, 249, 100, i =>
        {
            Remember(); rule.Step = i == 1; Rebuild();
        });
        Caption(points, T("Unit"), 364, 68);
        int[] units = [1, 5, 10];
        Choice(points, T("Unit"), ["1", "5", "10"], Array.IndexOf(units, rule.Unit), 434, 65, i =>
        {
            Remember(); rule.ChangeUnit(units[i]); Rebuild();
        });
        var undo = Button(points, T("Undo"), 507, 85, () => { if (_history.TryPop(out var old)) Replace(old); });
        void Sync()
        {
            updating = true;
            temp.Value = graph.SelectedIndex * rule.Unit;
            pwm.Value = rule.Values[graph.SelectedIndex];
            undo.Enabled = _history.Count > 0;
            updating = false;
        }
        temp.Validated += (_, _) => Sync();
        pwm.Validated += (_, _) => Sync();
        graph.SelectionChanged += (_, _) => Sync();
        graph.EditStarted += (_, _) => Remember();
        graph.Edited += (_, _) => { _preview.Reset(); Sync(); RefreshValues(); };
        _live.Add(() => undo.Enabled = _history.Count > 0);
        Sync();
        if (channel != null) OutputSummary(channel);

        var tools = Row(34);
        string presetFilter = $"{T("Curve")} (*.preset)|*.preset";
        Button(tools, T("PresetOpen"), 0, 110, () => FileAction(() =>
        {
            using var picker = new OpenFileDialog { Title = T("PresetOpen"), Filter = presetFilter, RestoreDirectory = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            var preset = FanPreset.Read(picker.FileName);
            Remember();
            Replace(preset);
        }));
        Button(tools, T("PresetSave"), 117, 110, () => FileAction(() =>
        {
            using var picker = new SaveFileDialog { Title = T("PresetSave"), DefaultExt = "preset", Filter = presetFilter,
                RestoreDirectory = true, InitialDirectory = AppContext.BaseDirectory, OverwritePrompt = true };
            if (picker.ShowDialog(this) == DialogResult.OK) FanPreset.Write(picker.FileName, rule);
        }));
        var paste = Button(tools, T("Paste"), 351, 110, () =>
        {
            if (_clipboard == null) return;
            Remember();
            Replace(_clipboard.DeepClone());
        });
        paste.Enabled = _clipboard != null;
        Button(tools, T("Copy"), 234, 110, () => { _clipboard = rule.DeepClone(); paste.Enabled = true; });
        Button(tools, (_advanced ? "▴  " : "▾  ") + T("Advanced"), 468, 124, () =>
        {
            _advanced = !_advanced;
            Rebuild();
            if (_advanced) BeginInvoke((Action)(() => AutoScrollPosition = new Point(0, S(_y))));
        });
        if (_advanced)
        {
            var limits = Row(52, true);
            Caption(limits, T("Hysteresis") + " °C", 10, 117).Enabled = rule.Step;
            Number(limits, T("Hysteresis"), rule.Hysteresis, 0, 20, 1, 128, 57, v =>
                { rule.Hysteresis = v; _preview.Reset(); }).Enabled = rule.Step;
            Caption(limits, T("Delay") + " ms", 198, 107);
            Number(limits, T("Delay"), rule.DelayMs, 0, 9999, 100, 305, 68, v => rule.DelayMs = v);
            Caption(limits, T("Auto") + " °C", 384, 136);
            Number(limits, T("Auto"), rule.Auto, 0, 100, rule.Unit, 520, 62, v =>
                { rule.Auto = v; graph.Invalidate(); _preview.Reset(); });
            if (channel != null)
            {
                var alias = Row(36);
                Caption(alias, T("Sensor") + " · " + T("Name"), 0, 196);
                var input = Place(alias, new TextBox { Text = Plan.SensorNames.GetValueOrDefault(rule.SensorId, ""),
                    MaxLength = 100, PlaceholderText = SensorName(rule.SensorId), AccessibleName = T("Sensor") }, 200, 390, 24);
                input.TextChanged += (_, _) =>
                {
                    if (string.IsNullOrWhiteSpace(input.Text)) Plan.SensorNames.Remove(rule.SensorId);
                    else Plan.SensorNames[rule.SensorId] = input.Text.Trim();
                };
            }
        }
        if (channel != null) Caption(Row(26), T("Highest") + "    ·    " + T("Draft"), 0, WidthUnits);
    }
}
