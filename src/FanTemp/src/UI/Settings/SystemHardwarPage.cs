using System;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FanTemp.src.Core;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;

namespace FanTemp.src.UI.SettingsPage
{
    public class SystemHardwarPage : SettingsPageBase
    {
        private Panel _container;
        
        private LiteComboBox _cbDisk, _cbNet, _cbGpu;
        private LiteComboBox _cbClock = null!; // Created in CreateSourceCard before OnShow.
        private LiteComboBox _cbVoltage = null!;
        private bool _clockPending, _voltagePending;
        private bool _loadingSources;
        private readonly Dictionary<string, LiteComboBox> _temperatureBoxes = new();
        private readonly HashSet<string> _temperaturePending = new();
        private readonly Dictionary<string, LiteComboBox> _fanBoxes = new();
        private readonly List<CalibrationEditor> _calibration = new();
        private CalibrationReadings? _shownLimits;
        private IReadOnlyList<FanReadings.Source>? _sources;

        public SystemHardwarPage()
        {
            this.BackColor = UIColors.MainBg;
            this.Dock = DockStyle.Fill;
            this.Padding = new Padding(0);
            _container = new BufferedPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(20) }; 
            this.Controls.Add(_container);

            InitializeUI();
        }

        private void InitializeUI()
        {
            CreateSourceCard();
            CreateCalibrationCard();
            CreateSystemCard();
        }

        public override void OnShow()
        {
            base.OnShow();
            if (Config == null) return;
            _sources = null;
            RefreshCpuClocks();
            RefreshCpuVoltages();
            PopulateAsyncData();
            UI?.RefreshVisiblePanel();
        }

        private async void PopulateAsyncData()
        {
            var monitor = HardwareMonitor.Instance;
            if (monitor == null || _loadingSources) return;

            // Don't let a user open a placeholder list while discovery is still pending.
            void EnableSelectors(bool enabled)
            {
                _cbDisk.Enabled = _cbGpu.Enabled = _cbNet.Enabled = enabled;
                foreach (var (key, box) in _temperatureBoxes)
                    box.Enabled = enabled && !_temperaturePending.Contains(key);
            }

            _loadingSources = true;
            EnableSelectors(false);
            try
            {
                var (disks, networks, gpus) = await Task.Run(() =>
                {
                    lock (monitor.SyncLock)
                    {
                        var computer = monitor.ComputerInstance;
                        return (HardwareScanner.ListAllDisks(computer), HardwareScanner.ListAllNetworks(computer),
                                HardwareScanner.ListAllGpuOptions(computer));
                    }
                });
                if (IsDisposed) return;

                static IEnumerable<(string, string)> Names(List<string> items) => items.Select(s => (s, s));
                FillOptions(_cbDisk, Names(disks), Config.PreferredDisk);
                FillOptions(_cbNet, Names(networks), Config.PreferredNetwork);
                var selected = gpus.FirstOrDefault(g =>
                    string.Equals(g.Value, Config.PreferredGpu, StringComparison.OrdinalIgnoreCase));
                var byName = gpus.Where(g => string.Equals(g.Name, Config.PreferredGpu,
                    StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (selected == null && byName.Length == 1) selected = byName[0];
                FillOptions(_cbGpu, gpus.Select(g => (g.Value, g.Label)), selected?.Value ?? Config.PreferredGpu);
                _temperaturePending.UnionWith(_temperatureBoxes.Keys);
                RefreshPendingTemperatures(monitor.ListTemperatureSources);
            }
            catch (Exception ex)
            {
                // 记录日志，或者只是简单地忽略（硬件读取失败不应该影响用户进入设置）
                Console.WriteLine("硬件列表加载失败: " + ex.Message);
            }
            finally
            {
                _loadingSources = false;
                if (!IsDisposed) EnableSelectors(true);
            }
        }

        internal void RefreshSources(IReadOnlyList<FanReadings.Source> sources)
        {
            if (_shownLimits != Config.DetectedLimits) RefreshCalibration();
            // Retry only while discovery is pending, using the existing settings refresh.
            if (_clockPending && !_cbClock.Inner.DroppedDown) RefreshCpuClocks();
            if (_voltagePending && !_cbVoltage.Inner.DroppedDown) RefreshCpuVoltages();
            if (!_loadingSources && _temperaturePending.Count > 0 && HardwareMonitor.Instance is { } monitor)
                RefreshPendingTemperatures(monitor.ListTemperatureSources);
            // Keep the list stable while the user is choosing a port.
            if (_fanBoxes.Values.Any(box => box.Inner.DroppedDown)) return;
            if (_sources == null || !_sources.SequenceEqual(sources) ||
                _fanBoxes.Any(pair => pair.Value.SelectedValue != Preference(pair.Key)))
            {
                _sources = sources;
                foreach (var (key, box) in _fanBoxes) FillSources(key, box, sources);
            }
        }

        private string Preference(string key) => key switch
        {
            "CPU.Fan" => Config.PreferredCpuFan,
            "CPU.Pump" => Config.PreferredCpuPump,
            _ => Config.PreferredCaseFan
        };

        private void FillSources(string key, LiteComboBox box, IReadOnlyList<FanReadings.Source> sources)
        {
            string current = Preference(key) ?? "";
            string auto = LanguageManager.T("Menu.Auto");
            var resolved = sources.FirstOrDefault(s => s.Role == key);
            if (resolved != null && current.Length == 0) auto = $"{resolved.Name} · {auto}";
            else if (sources.Count == 0) auto = LanguageManager.T("Fan.NoReading");
            bool missing = current.Length != 0 && !sources.Any(s => s.Value == current);
            box.Inner.BeginUpdate();
            try
            {
                box.Items.Clear();
                box.AddItem(auto, "");
                foreach (var source in sources)
                {
                    string rpm = source.Rpm is int value ? $"{value} RPM" : LanguageManager.T("Fan.NoReading");
                    box.AddItem($"{source.Name}   ·   {rpm}   {source.Value[source.Name.Length..]}", source.Value);
                }
                if (missing) box.AddItem($"{LanguageManager.T("Fan.Missing")} · {current}", current);
                box.SelectValue(current);
            }
            finally { box.Inner.EndUpdate(); }
        }

        // Keep every selector read-only during discovery so offline selections survive a refresh.
        private static void FillOptions(LiteComboBox box, IEnumerable<(string Value, string Label)> options,
            string current, string autoKey = "Menu.Auto")
        {
            box.Inner.BeginUpdate();
            try
            {
                box.Items.Clear();
                box.AddItem(LanguageManager.T(autoKey), "");
                foreach (var (value, label) in options)
                    box.AddItem(value == SensorTemperature.MaxCore
                        ? label.Replace("Core Max", LanguageManager.T("Menu.MaxCoreTemp")) : label, value);
                if (!box.SelectValue(current ?? ""))
                {
                    box.AddItem($"{LanguageManager.T("Fan.Missing")} · {current}", current);
                    box.SelectedIndex = box.Items.Count - 1;
                }
            }
            finally { box.Inner.EndUpdate(); }
        }

        private static LiteComboBox AddSource(LiteSettingsGroup group, string key, string title, Action<string> set)
        {
            var box = new LiteComboBox { Name = key };
            box.AddItem(LanguageManager.T("Menu.Auto"), "");
            box.Inner.SelectedIndex = 0;
            box.Inner.DropDownWidth = UIUtils.S(356);
            box.Inner.SelectionChangeCommitted += (_, _) => set(box.SelectedValue);
            // The selector describes the metric even while the panel label follows VID or Vcore.
            string caption = key == "CPU.Voltage" ? LanguageManager.GetOriginal(title) : LanguageManager.T(title);
            group.AddItem(new LiteSettingsItem(caption, box));
            return box;
        }

        private void AddSensor(LiteSettingsGroup group, string key, Action<string> set)
        {
            var box = AddSource(group, key, "Items." + key, set);
            bool fan = FanReadings.IsFan(key);
            if (fan) _fanBoxes.Add(key, box);
            else if (key is "CPU.Clock" or "CPU.Voltage")
            {
                if (key == "CPU.Clock")
                {
                    _cbClock = box;
                    box.Enabled = false;
                    box.Inner.DropDown += (_, _) => RefreshCpuClocks();
                }
                else
                {
                    _cbVoltage = box;
                    box.Parent!.Visible = false;
                    box.Inner.DropDown += (_, _) => RefreshCpuVoltages();
                }
            }
            else
            {
                _temperatureBoxes.Add(key, box);
                // Read the latest cached temperatures on demand, without polling sensors here.
                box.Inner.DropDown += (_, _) => RefreshTemperatureSource(key);
            }

            // Keep the closed selector compact. The open list shows current readings.
            box.Inner.DrawMode = DrawMode.OwnerDrawFixed;
            box.Inner.ItemHeight = box.Inner.Font.Height + UIUtils.S(2);
            box.Inner.DrawItem += (_, e) =>
            {
                if (e.Index < 0 || e.Index >= box.Items.Count) return;
                e.DrawBackground();
                string text = box.Items[e.Index]?.ToString() ?? "";
                bool closed = (e.State & DrawItemState.ComboBoxEdit) != 0;
                if (closed && e.Index == 0 && (key is "CPU.Clock" or "CPU.Voltage"))
                    text = LanguageManager.T("Menu.Auto");
                else if (closed && e.Index > 0)
                {
                    int suffix = fan ? -1 : text.LastIndexOf(" · ", StringComparison.Ordinal);
                    if (suffix > 0) text = text[..suffix];
                    else if (fan && _sources != null && e.Index <= _sources.Count)
                        text = _sources[e.Index - 1].Name;
                }
                TextRenderer.DrawText(e.Graphics, text, e.Font, e.Bounds, e.ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
        }

        // The left column already supplies the gap. Leave room for the longer right-hand labels.
        private static Padding SourceRightMargin => UIUtils.S(new Padding(0, 2, 0, 2));

        private void RefreshCpuClocks() => FillCpuClocks(HardwareMonitor.Instance?.ListCpuClocks());

        internal void FillCpuClocks(List<(string Value, string Label)>? options)
        {
            _clockPending = options == null;
            if (options == null) return;
            _cbClock.Enabled = options.Count > 0;
            if (options.Count == 0)
            {
                // A uniform CPU uses overall speed. Retain any group saved on another PC.
                FillOptions(_cbClock, options, "");
                return;
            }

            // Keep an unavailable preference distinct from explicitly choosing automatic.
            string current = Config.PreferredCpuClock;
            if (!string.IsNullOrEmpty(current) && options.All(o => o.Value != current))
                options = [.. options, (current, $"{LanguageManager.T("Menu.CpuClockAuto")} · {LanguageManager.T("Fan.Missing")} ({current})")];
            FillOptions(_cbClock, options, current, "Menu.CpuClockAuto");
        }

        private void RefreshCpuVoltages() => FillCpuVoltages(HardwareMonitor.Instance?.ListCpuVoltages());

        internal void FillCpuVoltages(List<(string Value, string Label)>? options)
        {
            _voltagePending = options == null;
            if (options == null) return;
            // A portable copy must let users clear a missing manual source.
            _cbVoltage.Parent!.Visible = options.Count > 0 || !string.IsNullOrEmpty(Config.PreferredCpuVoltage);
            FillOptions(_cbVoltage, options, Config.PreferredCpuVoltage, "Menu.CpuVoltageAuto");
        }

        private string TemperatureDevice(string key) => key switch
        {
            "GPU.Temp" => Config.PreferredGpu,
            "DISK.Temp" => Config.PreferredDisk,
            _ => ""
        };

        internal void RefreshPendingTemperatures(Func<string, string, List<(string Value, string Label)>?> read)
        {
            // All temperature sources share one hardware lock. Don't retry it after a timeout in this pass.
            bool busy = false;
            foreach (var (key, box) in _temperatureBoxes)
            {
                if (!_temperaturePending.Contains(key) || box.Inner.DroppedDown) continue;
                var options = busy ? null : read(key, TemperatureDevice(key));
                busy = options == null;
                FillTemperatureSource(key, options);
            }
        }

        private void RefreshTemperatureSource(string key, bool deviceChanged = false)
        {
            var options = HardwareMonitor.Instance?.ListTemperatureSources(key, TemperatureDevice(key));
            if (options == null && !deviceChanged)
            {
                // The user is opening the list. Keep its existing choices until it closes.
                _temperaturePending.Add(key);
                return;
            }
            FillTemperatureSource(key, options, deviceChanged);
        }

        internal void FillTemperatureSource(string key, List<(string Value, string Label)>? options, bool deviceChanged = false)
        {
            var box = _temperatureBoxes[key];
            string current = key switch
            {
                "GPU.Temp" => Config.PreferredGpuTemp,
                "DISK.Temp" => Config.PreferredDiskTemp,
                "MOBO.Temp" => Config.PreferredMoboTemp,
                _ => Config.PreferredCpuTemp
            };
            if (options == null)
            {
                // Only a completed scan can mark a saved sensor as missing.
                _temperaturePending.Add(key);
                box.Enabled = false;
                if (deviceChanged || box.SelectedValue != current)
                {
                    box.Items.Clear();
                    box.AddItem(LanguageManager.T("Fan.Waiting"), current);
                    box.SelectedIndex = 0;
                }
                return;
            }

            _temperaturePending.Remove(key);
            FillOptions(box, options, current);
            box.Enabled = !_loadingSources;
        }

        private void CreateSourceCard()
        {
            var group = new LiteSettingsGroup(LanguageManager.T("Menu.HardwareSettings"))
            {
                RightColumnMargin = SourceRightMargin
            };
            string[] switchOptions = { LanguageManager.T("Menu.Enable"), LanguageManager.T("Menu.Disable") };

            int[] rates = { 100, 200, 300, 500, 600, 700, 800, 1000, 1500, 2000, 3000 };
            group.AddCombo(this, "Menu.Refresh", rates.Select(r => r + " ms"),
                () => (Config?.RefreshMs ?? 1000) + " ms",
                v => { if (Config != null) Config.RefreshMs = MetricUtils.ParseInt(v); }
            );
            group.AddComboIndex(this, "Menu.UseWinPerCounters", switchOptions,
                () => Config?.PreferSystemCounters == false ? 1 : 0,
                index => Config.PreferSystemCounters = index == 0).Name = nameof(Settings.PreferSystemCounters);

            AddSensor(group, "MOBO.Temp", v => Config.PreferredMoboTemp = v);
            string[] memOptions = { LanguageManager.T("Menu.Percent"), LanguageManager.T("Menu.UsedSize") };
            group.AddComboIndex(this, "Menu.MemoryDisplayMode", memOptions,
                () => Config?.MemoryDisplayMode ?? 0,
                idx => { if (Config != null) Config.MemoryDisplayMode = idx; }
            );

            // Reserve the clock and voltage row even when no voltage source is available.
            AddSensor(group, "CPU.Clock", v => Config.PreferredCpuClock = v);
            AddSensor(group, "CPU.Voltage", v => Config.PreferredCpuVoltage = v);
            group.AddFullItem(new Panel { Height = 0, TabStop = false });
            AddSensor(group, "CPU.Temp", v => Config.PreferredCpuTemp = v);
            AddSensor(group, "CPU.Fan", v => Config.PreferredCpuFan = v);
            AddSensor(group, "CPU.Pump", v => Config.PreferredCpuPump = v);
            AddSensor(group, "CASE.Fan", v => Config.PreferredCaseFan = v);

            _cbGpu = AddSource(group, nameof(Settings.PreferredGpu), "Menu.GpuSource", v =>
            {
                if (Config.PreferredGpu == v) return;
                Config.PreferredGpu = v;
                Config.PreferredGpuTemp = "";
                RefreshTemperatureSource("GPU.Temp", deviceChanged: true);
            });
            AddSensor(group, "GPU.Temp", v => Config.PreferredGpuTemp = v);

            _cbDisk = AddSource(group, nameof(Settings.PreferredDisk), "Menu.DiskSource", v =>
            {
                if (Config.PreferredDisk == v) return;
                Config.PreferredDisk = v;
                Config.PreferredDiskTemp = "";
                RefreshTemperatureSource("DISK.Temp", deviceChanged: true);
            });
            AddSensor(group, "DISK.Temp", v => Config.PreferredDiskTemp = v);

            _cbNet = AddSource(group, nameof(Settings.PreferredNetwork), "Menu.NetworkSource", v => Config.PreferredNetwork = v);
            group.AddComboIndex(this, "Menu.IgnoreSMBTraffic", switchOptions,
                () => Config?.ExcludeSmbFromTotals == false ? 1 : 0,
                index => Config.ExcludeSmbFromTotals = index == 0).Name = nameof(Settings.ExcludeSmbFromTotals);

            AddGroupToPage(group);
        }

        private void RefreshCalibration()
        {
            _shownLimits = Config.DetectedLimits;
            foreach (var editor in _calibration) editor.RefreshValue();
        }

        internal bool CommitCalibration()
        {
            foreach (var editor in _calibration)
                if (!editor.Commit()) return false;
            return true;
        }

        internal void FocusInvalidCalibration() => _calibration.FirstOrDefault(c => c.Invalid)?.FocusError();

        private void CreateCalibrationCard()
        {
            var group = new LiteSettingsGroup(LanguageManager.T("Menu.Calibration"));
            group.AddHint(LanguageManager.T("Menu.CalibrationTip"));
            foreach (var item in HardwareCalibration.Items)
            {
                var editor = new CalibrationEditor(item, () => Config);
                _calibration.Add(editor);
                var row = new LiteSettingsItem(LanguageManager.T("Items." + item.Key), editor);
                row.Label.AutoSize = false;
                row.Label.AutoEllipsis = true;
                row.Layout += (_, _) => row.Label.Width = Math.Max(0, editor.Left - UIUtils.S(3));
                group.AddItem(row);
            }
            RegisterRefresh(RefreshCalibration);
            _cbGpu.Inner.SelectionChangeCommitted += (_, _) => RefreshCalibration();
            _cbClock.Inner.SelectionChangeCommitted += (_, _) => RefreshCalibration();
            foreach (var box in _fanBoxes.Values)
                box.Inner.SelectionChangeCommitted += (_, _) => RefreshCalibration();
            AddGroupToPage(group);
        }

        private void CreateSystemCard()
        {
            var group = new LiteSettingsGroup(LanguageManager.T("Menu.SystemSettings"));
            
            var languages = LanguageManager.AvailableLanguages();
            var languageBox = group.AddComboIndex(this, "Menu.Language", languages.Select(l => $"{l.Code.ToUpperInvariant()} · {l.Name}"),
                () => Array.FindIndex(languages, l => l.Code == (Config?.Language ?? LanguageManager.CurrentLang)),
                index => { if (Config != null) Config.Language = languages[index].Code; }, fullWidth: true
            );
            languageBox.Width = UIUtils.S(168);
            languageBox.Inner.MaxDropDownItems = Math.Max(1, languages.Length);

            group.AddToggle(this, "Menu.AutoStart", () => Config?.AutoStart ?? false, v => { if(Config!=null) Config.AutoStart = v; });


            var chkTray = group.AddToggle(this, "Menu.HideTrayIcon", 
                () => Config?.HideTrayIcon ?? false, 
                v => { if(Config!=null) Config.HideTrayIcon = v; });
            chkTray.CheckedChanged += (s, e) => { if(Config!=null) EnsureSafeVisibility(null, chkTray, null); };
            group.AddToggle(this, "Menu.TrayIconAnimation", () => Config?.TrayIconAnimation ?? true,
                v => { if (Config != null) Config.TrayIconAnimation = v; });

            AddGroupToPage(group);
        }

        private void AddGroupToPage(LiteSettingsGroup group)
        {
            var wrapper = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 20) };
            wrapper.Controls.Add(group);
            _container.Controls.Add(wrapper);
            _container.Controls.SetChildIndex(wrapper, 0);
        }
    }
}
