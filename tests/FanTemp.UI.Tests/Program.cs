// Offscreen UI integration with simulated readings and WinForms timers.
using System.Reflection;
using FanTemp;
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.Plugins;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.Helpers;
using FanTemp.src.UI.SettingsPage;
using HardwareType = LibreHardwareMonitor.Hardware.HardwareType;

static partial class Program
{
    static int checks;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        checks++;
    }

    static IEnumerable<Control> Walk(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var item in Walk(child)) yield return item;
        }
    }

    [STAThread]
    static int Main()
    {
        try { Run(); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    static void Run()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        string dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Check(SettingsHelper.FilePath == Path.Combine(dataDir, "settings.json") &&
              PortablePaths.HardwareHistory == Path.Combine(dataDir, "HardwareHistory.json") &&
              PortablePaths.TrafficHistory == Path.Combine(dataDir, "TrafficHistory.json") &&
              PortablePaths.ErrorLog == Path.Combine(dataDir, "FanTemp_Error.log"), "portable data paths");
        UptimeChecks.Run(Check);
        GpuChecks.Run(Check);
        GpuCalibrationChecks.Run(Check);
        CpuReadingChecks.Run(Check);
        CpuCalibrationChecks.Run(Check);
        CheckCalibration();
        NetworkChecks.Run(Check);
        BatteryChecks.Run(Check);
        TemperatureChecks.Run(Check);
        FpsChecks.Run(Check);
        DiskChecks.Run(Check);
        MonitorChecks.Run(Check);
        CheckTaskbarSizing();
        StartupChecks.Run(Check);
        FanSpeedChecks.Run(Check);
        CheckTrayIcon();
        string[] langs = ["de", "en", "es", "fr", "ja", "ko", "ru", "zh-tw", "zh"];
        Check(LanguageManager.ResolveCode("zh-Hant-HK") == "zh-tw" && LanguageManager.ResolveCode("ZH_TW") == "zh-tw" &&
              LanguageManager.ResolveCode("zh-MO") == "zh-tw" && LanguageManager.ResolveCode("zh-SG") == "zh", "Chinese regions");
        Check(LanguageManager.ResolveCode("es-MX") == "es" && LanguageManager.ResolveCode("de-DE") == "de" &&
              LanguageManager.ResolveCode("../zh") == "en", "regional locales and unknown codes");
        FanSnapshot data = new(
            [new("case", "SYS_FAN1", 0, 100, 70, "gpu"), new("cpu", "CPU_FAN", 20, 100, null, null)],
            [new("cpu", "CPU Package", 65), new("gpu", "NVIDIA GPU Core", 60)], null);
        foreach (string lang in langs)
        {
            LanguageManager.Load(lang);
            CheckFanWaiting(lang);
            CheckFanFaults(lang, data);
            CheckPanelIcon(lang);
            CheckLanguageChoices(langs, lang);
            CheckFanReview(lang);
            using var about = new AboutForm();
            string productVersion = typeof(AboutForm).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            Check(productVersion.StartsWith('V') && Walk(about).Any(c => c.Text == $"FanTemp {productVersion}"), "localized About version");
            string T(string key) => LanguageManager.T("Fan." + key);
            Check(LanguageManager.CurrentLang == lang, "language");
            var settings = new Settings { Language = lang };
            var channel = new FanChannel { Name = lang == "zh" ? "前置机箱风扇" : "Front case fan", Id = "case", Mode = FanMode.Curve };
            channel.Rules.Add(new FanRule { SensorId = "cpu", Values = Enumerable.Range(0,21).Select(i => Math.Clamp(45 + (i - 13) * 5, 25, 100)).ToList() });
            channel.Rules.Add(new FanRule { SensorId = "gpu", Values = Enumerable.Range(0,21).Select(i=>Math.Min(100, Math.Max(25,i*5+10))).ToList() });
            settings.Fans.Profiles[0].Channels.Add(channel);
            var copy = settings.DeepClone();
            var cfg = copy.Fans;
            Check(FanActions.Binding(cfg, data) == null, "default disabled");
            cfg.Enabled = true;
            var signature = FanActions.Binding(cfg, data);
            Check(signature is {Length:32}, "valid binding");
            var display = data with { Devices = data.Devices.Select(d => d with { Kind = HardwareType.SuperIO, BoardModel = "Example" }).ToList() };
            Check(signature!.SequenceEqual(FanActions.Binding(cfg, display)!), "group titles never change control binding");
            Check(FanActions.Binding(cfg, data with { Temperatures = [] }) == null, "missing sensor");
            Check(FanActions.Binding(cfg, data with { Devices = [] }) == null, "missing channel");
            cfg.Enabled = false;
            using var page = new FanPage(() => data) { Size = new Size(640, 570), Font = UIFonts.Regular(9) };
            using var host = new Panel { Size = page.Size };
            host.Controls.Add(page);
            host.CreateControl();
            page.SetContext(copy, null!, null!);
            page.OnShow();
            page.CreateControl();
            void Click(string name)
            {
                var btn = Walk(page).OfType<Button>().First(b => b.Text.StartsWith(T(name), StringComparison.Ordinal));
                Check(btn.Enabled, name);
                btn.PerformClick();
                Application.DoEvents();
            }
            void Render(string suffix)
            {
                using var bitmap = new Bitmap(page.Width, page.Height);
                page.DrawToBitmap(bitmap, page.ClientRectangle);
                bitmap.Save(Path.Combine(AppContext.BaseDirectory, lang + "-" + suffix + ".png"));
                Check(!page.HorizontalScroll.Visible, "horizontal scroll");
            }
            Render("list");
            Check(Walk(page).Any(c => c.Text.Contains(T("CpuFan"))), "explicit CPU header");
            Click("Edit");
            Render("edit");
            Check(Walk(page).OfType<Button>().Any(b => b.Text == T("PresetOpen")) &&
                  Walk(page).OfType<Button>().Any(b => b.Text == T("PresetSave")), "single-curve preset actions");
            Check(Walk(page).OfType<Label>().Any(l => l.Text.Contains("70%") && l.Text.Contains("NVIDIA")), "winning source");
            var graph = Walk(page).OfType<FanCurveEditor>().Single();
            var point = Walk(page).OfType<NumericUpDown>().Single(n => n.AccessibleName == T("Output"));
            int original = channel.Rules[0].Values[graph.SelectedIndex];
            point.Value = 80;
            Check(cfg.Profiles[0].Channels[0].Rules[0].Values[graph.SelectedIndex] == 80, "draft edit");
            Check(channel.Rules[0].Values[graph.SelectedIndex] == original, "no live edit");
            Click("Undo");
            Check(cfg.Profiles[0].Channels[0].Rules[0].Values[10] == original, "undo");
            Check(Walk(page).OfType<Button>().Any(b => b.Text == "CPU Package"), "sensor selected");
            Click("Fixed");
            Check(cfg.Profiles[0].Channels[0].Mode == FanMode.Fixed, "fixed");
            Click("Curve");
            SettingsChanger.Merge(settings, copy);
            cfg.Profiles[0].Channels[0].Rules[0].SetPoint(10, 80);
            Check(settings.Fans.Profiles[0].Channels[0].Rules[0].Values[10] == original, "commit isolation");
            using var empty = new FanPage(() => new([], [], null)) { Size = new Size(640, 570) };
            empty.SetContext(new Settings(), null!, null!);
            empty.OnShow();
            Check(Walk(empty).Any(c => c.Text == T("NoDevice")), "empty page");
            Check(FanTemp.Properties.Resources.AppIcon != null, "resource");
            var persisted = new Settings { Language = lang };
            persisted.InitDefaultItems();
            using var settingsDialog = new FanTemp.src.UI.SettingsForm(persisted, null!, null!);
            using var container = new Panel { Size = settingsDialog.Size };
            settingsDialog.TopLevel = false;
            container.Controls.Add(settingsDialog);
            container.CreateControl();
            settingsDialog.Visible = true;
            settingsDialog.SwitchPage("Fans");
            settingsDialog.CreateControl();
            var preview = Walk(settingsDialog).OfType<FanPage>().Single();
            Check(Walk(preview).Any(c => c.Text == T("NoDevice")), "settings entry");
            Check(settingsDialog.FormBorderStyle == FormBorderStyle.Sizable && settingsDialog.MaximizeBox, "resizable settings");
            static byte[] IconBytes(Icon icon)
            {
                using var stream = new MemoryStream();
                icon.Save(stream);
                return stream.ToArray();
            }
            var appIcon = IconBytes(FanTemp.Properties.Resources.AppIcon!);
            Check(IconBytes(about.Icon!).SequenceEqual(appIcon) && IconBytes(settingsDialog.Icon!).SequenceEqual(appIcon), "application icon in settings and about");
            settingsDialog.Size = new Size(1120, 790);
            Check(preview.Width > 900, "settings content expands");
            settingsDialog.Size = settingsDialog.MinimumSize;
            Check(!preview.HorizontalScroll.Visible, "no horizontal scroll at minimum size");
            Check(Walk(settingsDialog).OfType<LiteNavBtn>().All(b =>
                TextRenderer.MeasureText(b.Text, b.Font).Width + UIUtils.S(12) <= b.Width), "navigation captions fit");
            Check(Walk(settingsDialog).OfType<LiteButton>().All(b =>
                TextRenderer.MeasureText(b.Text, b.Font).Width < b.Width), "settings button captions fit");
            settingsDialog.Size = new Size(Math.Max(820, settingsDialog.MinimumSize.Width), 680);
            using var image = new Bitmap(settingsDialog.Width, settingsDialog.Height);
            settingsDialog.DrawToBitmap(image, new Rectangle(Point.Empty, settingsDialog.Size));
            image.Save(Path.Combine(AppContext.BaseDirectory, lang + "-dialog.png"));
            Check(persisted.Fans.Enabled == false && persisted.Fans.Profiles.All(p => p.Channels.Count == 0), "read-only start");
            CheckBoard(lang, T, settingsDialog, preview);
            settingsDialog.SwitchPage("Monitor");
            var monitor = Walk(settingsDialog).OfType<MonitorPage>().Single();
            void CheckFanLabels(bool taskbar)
            {
                var rows = Walk(monitor).OfType<MonitorItemRow>().ToDictionary(row => row.Config.Key);
                foreach (string key in new[] { "CPU.Fan", "CPU.Pump", "CASE.Fan" })
                {
                    var label = rows[key].Controls.OfType<Label>().Single(c => c.Visible && c.Left == MonitorLayout.X_COL1);
                    string expected = taskbar ? LanguageManager.T("Items." + key) : key;
                    Check(label.GetType() == typeof(Label) && label.Text == expected && !label.Font.Underline,
                          $"plain {key} label in {lang}, taskbar={taskbar}");
                }
            }
            CheckFanLabels(false);
            Walk(monitor).OfType<Button>().Single(b => b.Text.EndsWith(" / " + LanguageManager.T("Menu.Horizontal"),
                StringComparison.Ordinal)).PerformClick();
            CheckFanLabels(true);
            settingsDialog.SwitchPage("System");
            var sources = Walk(settingsDialog).OfType<SystemHardwarPage>().Single();
            CheckCalibrationPage(lang, sources);
            sources.FillCpuClocks([("P", LanguageManager.T("Menu.PerformanceCores")),
                ("E", LanguageManager.T("Menu.EfficiencyCores"))]);
            sources.FillCpuVoltages([("VID", LanguageManager.T("Menu.CoreVid")), ("VOUT", "VR VOUT"), ("Vcore", "Vcore")]);
            var voltage = Walk(sources).OfType<LiteComboBox>().Single(box => box.Name == "CPU.Voltage");
            Check(voltage.Parent is LiteSettingsItem voltageRow && voltageRow.Label.Right <= voltage.Left &&
                  voltageRow.Label.Text == LanguageManager.GetOriginal("Items.CPU.Voltage") &&
                  voltage.Items.Count == 4 && voltage.SelectedValue == "" &&
                  voltage.Items[0]!.ToString() == LanguageManager.T("Menu.CpuVoltageAuto"),
                $"voltage source row fits in {lang}");
            var clock = Walk(sources).OfType<LiteComboBox>().Single(box => box.Name == "CPU.Clock");
            Check(clock.Parent is LiteSettingsItem clockRow && clockRow.Label.Right <= clock.Left &&
                  clock.Items.Count == 3 && clock.SelectedValue == "" &&
                  clock.Items[0]!.ToString() == LanguageManager.T("Menu.CpuClockAuto"),
                $"clock source row fits in {lang}");
            var pump = Walk(sources).OfType<LiteComboBox>().Single(box => box.Name == "CPU.Pump");
            var chassis = Walk(sources).OfType<LiteComboBox>().Single(box => box.Name == "CASE.Fan");
            static bool Aligned(Control box, Control above) => box.Size == above.Size &&
                box.PointToScreen(Point.Empty).X == above.PointToScreen(Point.Empty).X;
            var rows = clock.Parent!.Parent!.Controls.OfType<LiteSettingsItem>().OrderBy(row => row.TabIndex).ToArray();
            string[] sourceOrder = [
                "Menu.Refresh", "Menu.UseWinPerCounters", "Items.MOBO.Temp", "Menu.MemoryDisplayMode",
                "Items.CPU.Clock", "Items.CPU.Voltage", "Items.CPU.Temp", "Items.CPU.Fan",
                "Items.CPU.Pump", "Items.CASE.Fan", "Menu.GpuSource", "Items.GPU.Temp",
                "Menu.DiskSource", "Items.DISK.Temp", "Menu.NetworkSource", "Menu.IgnoreSMBTraffic"
            ];
            Check(rows.Select(row => row.Label.Text).SequenceEqual(sourceOrder.Select(key =>
                key == "Items.CPU.Voltage" ? LanguageManager.GetOriginal(key) : LanguageManager.T(key))),
                $"hardware settings in device and tab order in {lang}");
            settingsDialog.Width = settingsDialog.MinimumSize.Width;
            foreach (var row in new[] { rows[1], rows[^1] })
            {
                var choice = row.Controls.OfType<LiteComboBox>().Single();
                Check(choice.SelectedIndex == 0 && choice.Items.Cast<string>().SequenceEqual(
                    [LanguageManager.T("Menu.Enable"), LanguageManager.T("Menu.Disable")]) &&
                    row.Label.Right <= choice.Left && choice.Items.Cast<string>().All(text =>
                        TextRenderer.MeasureText(text, choice.Inner.Font).Width + SystemInformation.VerticalScrollBarWidth <= choice.Width),
                    $"localized enabled selector fits in {lang} at minimum width: {row.Label.Text}");
            }
            int step = rows[2].Top - rows[0].Top;
            int cpuTop = rows[0].Top + 2 * step;
            void CheckSourceGrid(bool hasGroups, bool hasVoltage)
            {
                Check(clock.Visible && clock.Enabled == hasGroups && voltage.Visible == hasVoltage &&
                      Aligned(clock, pump) && rows[4].Top == cpuTop &&
                      (hasGroups || clock.Items.Count == 1 && clock.Text == LanguageManager.T("Menu.Auto")) &&
                      (!hasVoltage || Aligned(voltage, chassis) && rows[5].Top == cpuTop),
                    $"stable CPU clock and voltage positions in {lang} ({hasGroups}, {hasVoltage})");
                bool PairFits(int i)
                {
                    int line = i / 2;
                    if (line == 2) return true; // CPU selectors checked above.
                    return rows[i].Visible && rows[i].Top == rows[0].Top + line * step &&
                        Aligned(rows[i].Controls.OfType<LiteComboBox>().Single(), i % 2 == 0 ? pump : chassis);
                }
                Check(step > 0 && rows[0].Left < rows[1].Left && Enumerable.Range(0, rows.Length).All(PairFits),
                    $"hardware pairs stay aligned without empty rows in {lang} ({hasGroups}, {hasVoltage})");
            }
            CheckSourceGrid(true, true);
            sources.FillCpuClocks([]);
            CheckSourceGrid(false, true);
            if (lang == "zh")
            {
                settingsDialog.DrawToBitmap(image, new Rectangle(Point.Empty, settingsDialog.Size));
                image.Save(Path.Combine(AppContext.BaseDirectory, "zh-uniform-cpu.png"));
            }
            sources.FillCpuVoltages([]);
            CheckSourceGrid(false, false);
            sources.FillCpuClocks([("P", LanguageManager.T("Menu.PerformanceCores")),
                ("E", LanguageManager.T("Menu.EfficiencyCores"))]);
            CheckSourceGrid(true, false);
            sources.FillCpuVoltages([("VID", LanguageManager.T("Menu.CoreVid")), ("VOUT", "VR VOUT"), ("Vcore", "Vcore")]);
            CheckSourceGrid(true, true);
            var temperatures = Walk(sources).OfType<LiteComboBox>()
                .Where(box => box.Name.EndsWith(".Temp", StringComparison.Ordinal)).ToArray();
            Check(temperatures.Length == 4 && temperatures.All(box =>
                box.Parent is LiteSettingsItem row && row.Label.Right <= box.Left &&
                box.Inner.DropDownWidth >= box.Width),
                $"temperature source rows fit in {lang}");
            settingsDialog.Size = image.Size;
            if (lang is "zh" or "en")
            {
                settingsDialog.DrawToBitmap(image, new Rectangle(Point.Empty, settingsDialog.Size));
                image.Save(Path.Combine(AppContext.BaseDirectory, lang + "-temperature-settings.png"));
            }
            CheckPluginAuthors(lang);
        }
        LanguageManager.Load("invalid");
        Check(LanguageManager.CurrentLang == "en", "fallback");
        Console.WriteLine($"{checks} UI checks passed");
    }

    static void CheckFanFaults(string lang, FanSnapshot data)
    {
        var stamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var fault = new FanFault("Fan.SampleStale", "case", "Mock board · SYS_FAN1", "gpu",
            "Mock GPU · GPU Core", 28, stamp);
        var snapshot = data with { Error = fault.Code, Fault = fault };
        string message = FanTemp.src.UI.FanLabels.Error(snapshot);
        Check(message == LanguageManager.T("Fan.SampleStale") + " · GPU Core → SYS_FAN1",
              $"localized fault shows the source and channel in {lang}");
        var channel = new FanFault("Fan.ChannelChanged", "case", "Mock board · SYS_FAN1");
        Check(FanTemp.src.UI.FanLabels.Error(data with { Error = channel.Code, Fault = channel }) ==
              LanguageManager.T(channel.Code) + " · Mock board · SYS_FAN1",
              $"channel-only fault identifies the device in {lang}");
        if (lang != "zh") return;
        FanActions.LogFault(fault);
        string line = File.ReadLines(PortablePaths.ErrorLog).Last();
        using var json = System.Text.Json.JsonDocument.Parse(line[line.IndexOf('{')..]);
        var entry = json.RootElement;
        Check(line.StartsWith($"[{fault.Time:O}] [FanControl] ") &&
              entry.GetProperty("Code").GetString() == fault.Code &&
              entry.GetProperty("ChannelId").GetString() == "case" &&
              entry.GetProperty("SensorId").GetString() == "gpu" &&
              entry.GetProperty("SampleUtc").GetDateTime() == stamp && entry.GetProperty("Value").GetDouble() == 28,
              "portable fault log records the original incident and sample");
    }

    static void WaitFor(Func<bool> condition, int timeoutMs = 2500)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < timeoutMs)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    static void CheckTrayIcon()
    {
        foreach (int size in new[] { 16, 24, 32, 48, 64, 96, 128, 192 })
        {
            var frames = new HashSet<string>();
            for (int index = 0; index < 8; index++)
            {
                using var icon = TrayFanAnimation.LoadFrame(index, new Size(size, size));
                using var pixels = icon.ToBitmap();
                using var stream = new MemoryStream();
                pixels.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                Check(icon.Size == new Size(size, size) && frames.Add(Convert.ToBase64String(stream.ToArray())),
                    $"distinct tray rotor frame {index} at {size}px");
                var center = pixels.GetPixel(size / 2, size / 2);
                Check(center.A == 255 && center.R == center.G && center.G == center.B && center.R < 32,
                    "black fan hub in all eight frames");
            }
        }
        var seen = new List<Icon>();
        bool enabled = false;
        using var tray = new TrayFanAnimation(seen.Add, () => enabled);
        var idle = tray.StaticIcon;
        Check(idle.Width >= 16 && idle.Width == idle.Height && seen.Count == 0, "initial tray icon");
        tray.SetEnabled(true);
        WaitFor(() => seen.Count != 0, 240);
        Check(seen.Count == 0, "animation waits for automatic control");
        enabled = true;
        WaitFor(() => seen.Count >= 11);
        Check(seen.Count >= 11 && seen.Take(8).Distinct().Count() == 8 && seen[0] == idle && seen[8] == idle,
            "animation starts at frame one and loops through eight icons");
        enabled = false;
        int count = seen.Count;
        WaitFor(() => seen.Count > count, 240);
        Check(seen.Count == count, "disabling control pauses on the current frame");
        enabled = true;
        WaitFor(() => seen.Count > count);
        Check(seen.Count > count && seen[count] == seen[count % 8], "resume at the next frame");
        tray.SetEnabled(false);
        count = seen.Count;
        WaitFor(() => seen.Count > count, 240);
        Check(seen.Count == count && seen[^1] == idle, "disabling animation restores frame one");
        tray.SetEnabled(true);
        WaitFor(() => seen.Count >= count + 2);
        Check(seen.Count >= count + 2 && seen[count] == idle && seen[count + 1] == seen[1], "animation restarts in order");
    }

    static void CheckLanguageChoices(string[] codes, string lang)
    {
        int index = Array.IndexOf(codes, lang);
        int next = (index + 1) % codes.Length;
        string? selected = null;
        using var menu = MenuManager.CreateLanguageMenu(lang, code => selected = code);
        var items = menu.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
        Check(items.Select(item => item.Text).SequenceEqual(codes.Select(code => code.ToUpperInvariant())), "language order");
        Check(items.Single(item => item.Checked) == items[index], "current language tick");
        if (lang == "zh")
        {
            var list = menu.DropDown;
            list.PerformLayout();
            using var image = new Bitmap(list.Width, list.Height);
            list.DrawToBitmap(image, list.ClientRectangle);
            image.Save(Path.Combine(AppContext.BaseDirectory, "zh-languages.png"));
        }
        items[next].PerformClick();
        Check(selected == codes[next], "language menu selection");

        var live = new Settings { Language = lang };
        var draft = live.DeepClone();
        using var host = new Panel { Size = new(638, 570) };
        using var page = new SystemHardwarPage();
        page.SetContext(draft, null!, null!);
        host.Controls.Add(page);
        host.CreateControl();
        var ports = Enumerable.Range(1, 7).Select(i => new FanReadings.Source($"Fan #{i}",
            $"Fan #{i} [ASUS B760M-D3H D4]", i == 2 ? 1035 : 0, i == 2 ? "CPU.Fan" : null)).ToArray();
        var selectors = Walk(page).OfType<LiteComboBox>()
            .Where(c => c.Name is "CPU.Fan" or "CPU.Pump" or "CASE.Fan").ToDictionary(c => c.Name);
        page.RefreshSources([]);
        Check(selectors.Count == 3 && selectors.Values.All(c => c.Items.Count == 1), "no invented fan headers");
        page.RefreshSources(ports);
        Check(selectors.Values.All(c => c.Items.Count == 8 && c.SelectedValue == "" &&
              c.Items[2]!.ToString()!.Contains("1035 RPM") && c.Items[7]!.ToString()!.Contains("0 RPM")),
              $"all seven headers appear after delayed hardware discovery in {lang}");
        Check(selectors["CPU.Fan"].Text.Contains("Fan #2") && !selectors["CASE.Fan"].Text.Contains("Fan #2"),
            "only the automatic CPU binding reports the spinning header");
        var chassis = selectors["CASE.Fan"];
        chassis.SelectedIndex = 3;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(chassis.Inner, [EventArgs.Empty]);
        Check(draft.PreferredCaseFan == ports[2].Value && live.PreferredCaseFan == "" &&
              !FanActions.Changed(live, draft), "choosing a case fan changes only the display draft");
        page.RefreshSources([]);
        Check(chassis.SelectedValue == ports[2].Value && chassis.Items.Count == 2, "retain an offline preference");
        ports[2] = ports[2] with { Rpm = 825 };
        page.RefreshSources(ports);
        Check(chassis.SelectedIndex == 3 && chassis.Text.Contains("825 RPM"), "restore case input after re-enumeration");
        // DrawToBitmap on a parent control omits the native combo's display area.
        // Exercise both WinForms owner-draw paths without opening a desktop popup.
        var combo = chassis.Inner;
        int height = combo.ItemHeight;
        using (var list = new Bitmap(combo.DropDownWidth, height * (combo.Items.Count + 1)))
        {
            using var g = Graphics.FromImage(list);
            g.Clear(Color.White);
            var draw = typeof(ComboBox).GetMethod("OnDrawItem", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (int rowIndex = 0; rowIndex <= combo.Items.Count; rowIndex++)
            {
                bool closed = rowIndex == 0;
                var bounds = new Rectangle(0, rowIndex * height, closed ? combo.Width - SystemInformation.VerticalScrollBarWidth : list.Width, height);
                var args = new DrawItemEventArgs(g, combo.Font, bounds, closed ? combo.SelectedIndex : rowIndex - 1,
                    closed ? DrawItemState.ComboBoxEdit : DrawItemState.None, Color.Black, Color.White);
                draw.Invoke(combo, [args]);
                Check(Enumerable.Range(bounds.Top, height).Any(y =>
                    Enumerable.Range(0, bounds.Width).Any(x => list.GetPixel(x, y).R < 150)), "fan source text is visible");
            }
            if (lang is "zh" or "en") list.Save(Path.Combine(AppContext.BaseDirectory, lang + "-fan-sources.png"));
        }
        var animationRow = Walk(page).OfType<LiteSettingsItem>().Single(r => r.Label.Text == LanguageManager.T("Menu.TrayIconAnimation"));
        var animation = Walk(animationRow).OfType<LiteCheck>().Single();
        Check(animation.Checked && draft.TrayIconAnimation && !draft.Fans.Enabled, "animation defaults on independently of fan control");
        animation.Checked = false;
        Check(!draft.TrayIconAnimation && live.TrayIconAnimation && !FanActions.Changed(live, draft),
            "tray preference stays in draft and does not change fan bindings");
        var box = Walk(page).OfType<LiteComboBox>().Single(c => c.Items.Count == codes.Length &&
            c.Items[0]?.ToString() == "DE · Deutsch");
        Check(box.Parent is LiteSettingsItem row && row.Label.Right <= box.Left &&
              TextRenderer.MeasureText(box.Text, box.Inner.Font).Width + SystemInformation.VerticalScrollBarWidth < box.Width,
              $"language name fits in {lang}");
        Check(box.SelectedIndex == index && box.Items.Cast<string>().Select(s => s.Split(' ')[0])
            .SequenceEqual(items.Select(item => item.Text)), "settings match menu");
        box.SelectedIndex = next;
        Check(draft.Language == selected && live.Language == lang && LanguageManager.CurrentLang == lang, "language draft only");
        SettingsChanger.Merge(live, draft);
        Check(!live.TrayIconAnimation && !live.DeepClone().TrayIconAnimation, "animation choice survives settings round trip");
        Check(live.Language == selected && !live.Fans.Enabled, "language commit");
        Check(live.DeepClone().PreferredCaseFan == ports[2].Value && live.PreferredCpuFan == "",
              "committed fan input survives settings round trip");

        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "resources", "lang", lang + ".json")));
        var terms = file.RootElement.GetProperty("Fan").EnumerateObject().ToArray();
        Check(terms.Length >= 100 && terms.All(t => !string.IsNullOrWhiteSpace(t.Value.GetString()) &&
            LanguageManager.T("Fan." + t.Name) == t.Value.GetString()), $"fan translations loaded for {lang}");
        Check(menu.Text == file.RootElement.GetProperty("Menu").GetProperty("Language").GetString(), "localized menu");
    }

    static void CheckPluginAuthors(string lang)
    {
        var templates = PluginManager.Instance.GetAllTemplates();
        var example = new PluginTemplate { Id = "sample", Meta = new() { Name = "Example", Author = "LiteMonitor" } };
        templates.Add(example);
        try
        {
            using var page = new PluginPage { Size = new(640, 570) };
            page.SetContext(new Settings { Language = lang, PluginInstances = [new() { Id = "example1", TemplateId = "sample" }] }, null!, null!);
            page.OnShow();
            page.CreateControl();
            string label = LanguageManager.T("Menu.PluginAuthor");
            using var bitmap = new Bitmap(page.Width, page.Height);
            page.DrawToBitmap(bitmap, page.ClientRectangle);
            bitmap.Save(Path.Combine(AppContext.BaseDirectory, lang + "-plugin.png"));
            Check(Walk(page).Any(c => c.Text == $"{label} · LiteMonitor") && !Walk(page).Any(c => c.Text.Contains("by:")), "localized template attribution");
            example.Meta.Author = "Other author";
            page.OnShow();
            Check(Walk(page).Any(c => c.Text == $"{label} · Other author"), "read template author dynamically");
            example.Meta.Author = " ";
            page.OnShow();
            Check(!Walk(page).Any(c => c.Text.Contains(label)), "no empty author label");
        }
        finally { templates.Remove(example); }
    }

    static void CheckBoard(string lang, Func<string, string> t, Form dialog, FanPage preview)
    {
        var devices = Enumerable.Range(1, 7).Select(i => new FanDevice($"mb{i}", $"Nuvoton NCT6798D · Fan #{i}", 0, 100, null, null)
            { Kind = HardwareType.SuperIO, BoardModel = "ASUS B760M-D3H D4" }).ToList();
        devices.Add(new("gpu", "NVIDIA GeForce RTX 3050 · GPU Fan", 0, 100, 35, "gpu") { Kind = HardwareType.GpuNvidia });
        FanSnapshot snapshot = new(devices, [], null);
        FanSpeed[] speeds = [
            new(devices[0].Name, 0, "mb1", true, 0),
            new(devices[1].Name, 910, "mb2", true, 37),
            new(devices[7].Name, 1499, "gpu", false)
        ];
        var draft = new Settings { Language = lang };
        using var host = new Panel { Size = new Size(644, 580) };
        using var page = new FanPage(() => snapshot, () => speeds) { Font = UIFonts.Regular(9) };
        host.Controls.Add(page);
        page.SetContext(draft, null!, null!);
        host.CreateControl();
        page.OnShow();
        page.CreateControl();
        void Render(string suffix)
        {
            using var bitmap = new Bitmap(page.Width, page.Height);
            page.DrawToBitmap(bitmap, page.ClientRectangle);
            bitmap.Save(Path.Combine(AppContext.BaseDirectory, lang + "-" + suffix + ".png"));
        }
        bool Has(string value) => Walk(page).Any(c => c.Text == value);
        void CheckRpmColumn()
        {
            var labels = Walk(page).OfType<Label>().Where(c => c.AccessibleName?.Contains(t("Tachometer")) == true).ToArray();
            Check(labels.Length == 8 && labels.All(c => c.TextAlign == ContentAlignment.MiddleCenter &&
                Math.Abs(c.Top + c.Bottom - c.Parent!.Height) <= 1) &&
                labels.Select(c => c.Left + c.Right).Distinct().Count() == 1,
                "zero, three- and four-digit RPM share one center axis");
        }
        void Resize(int width, int height)
        {
            host.Size = new Size(width, height);
            Application.DoEvents();
            Check(!page.HorizontalScroll.Visible && page.Controls.Cast<Control>().All(r => r.Right <= page.ClientSize.Width), $"rows fit {width}x{height}");
        }
        void CheckSections()
        {
            Control[] rows = page.Controls.Cast<Control>().ToArray();
            Check(rows.Length == 4 && rows.All(r => Math.Abs(r.Left + r.Right - page.ClientSize.Width) <= 1),
                "settings sections and footer centered after resizing");
            var titles = rows.Take(3).Select(r => r.Controls[0]).ToArray();
            Check(titles[0].Controls.OfType<Button>().Single().Text == t("Rescan") &&
                  Has(t("Backup")) && Has(t("Load")), "rescan is the only header action and backup actions remain");
            Check(titles.All(h => h.BackColor == UIColors.GroupHeader && h.Parent!.BackColor == UIColors.CardBg &&
                  h.Controls[0].Font.Bold && h.Controls[0].Font.SizeInPoints == 9) &&
                  titles.Max(h => h.Height) - titles.Min(h => h.Height) <= 1, "shared settings headers and font");
            Check(rows.Zip(rows.Skip(1)).All(pair => pair.Second.Top - pair.First.Bottom >= UIUtils.S(10)),
                  "groups separated from each other and from actions");
            int edge = Math.Max(page.ClientSize.Height, page.AutoScrollMinSize.Height) + page.AutoScrollPosition.Y;
            Check(edge - rows[^1].Bottom == UIUtils.S(12) && rows[^1].Controls.Count == 4, "four actions at bottom inset");
        }
        Resize(638, 480);
        Check(page.VerticalScroll.Visible, "vertical scroll on small window");
        page.AutoScrollPosition = new Point(0, 1000);
        CheckSections();
        Check(page.Controls[^1].Bottom <= page.ClientSize.Height, "last action reachable after scrolling");
        Resize(638, 570);
        CheckSections();
        CheckRpmColumn();
        Check(!page.VerticalScroll.Visible, "seven motherboard ports, GPU and actions fit at 638 x 570");
        Render("board-compact");
        var rescan = Walk(page).OfType<Button>().Single(c => c.Text == t("Rescan"));
        Check(TextRenderer.MeasureText(rescan.Text, rescan.Font).Width < rescan.Width, "rescan caption fits one line");
        Check(Has("910 RPM") && Walk(page).Count(c => c.Text == "0 RPM") == 6 && !Has(t("NoReading")), "missing and zero show 0 RPM");
        Check(Walk(page).Count(c => c.Text == "0 RPM" && c.AccessibleName?.Contains(t("NoReading")) == true) == 5,
              "missing readings stay distinct from reported zero");
        void CheckRow(string port, string value, string? percent)
        {
            var row = Walk(page).Single(c => c.Text == port).Parent!;
            var cells = row.Controls.Cast<Control>().Where(c => c.Visible).ToArray();
            Check(cells.Length == (percent == null ? 4 : 5) && cells.Any(c => c.Text == value) &&
                  cells.Any(c => c.Text == t("Hardware")) && (percent == null || cells.Any(c => c.Text == percent)),
                  $"only the available fields are shown for {port}");
            Check(cells.All(c => Math.Abs(c.Top + c.Bottom - row.Height) <= 1), $"vertically centered {port}");
        }
        CheckRow("Fan #1", "0 RPM", null);
        CheckRow("Fan #2", "910 RPM", "37%");
        CheckRow("Fan #3", "0 RPM", null);
        Check(Has("1499 RPM") && Has($"35%\n{t("Live")}"), "GPU feedback separate from command");
        Check(Enumerable.Range(1, 7).All(i => Has($"Fan #{i}")) && Has("GPU Fan"), "short physical channel names");
        Check(Walk(page).Count(c => c.Text == "ASUS B760M-D3H D4") == 1 && !Walk(page).Any(c => c.Text.Contains("Nuvoton")), "board model only");
        Check(Has("NVIDIA GeForce RTX 3050") && !Has(t("GpuFan")), "GPU model and short port without redundant role");
        string? selected = null;
        using (var menu = page.TemperatureMenu([
            new("package", "Intel Core i5-14600KF · CPU Package", 57),
            new("core", "Intel Core i5-14600KF · Core #1", 54),
            new("gpu", "NVIDIA GeForce RTX 3050 · GPU Core", 44),
            new("board", "Nuvoton NCT6798D · Temperature #1", 37)], sensor => selected = sensor.Id))
        {
            var groups = menu.Items.OfType<ToolStripMenuItem>().ToList();
            Check(groups.Count == 3 && groups[0].Text == "Intel Core i5-14600KF" && groups[0].DropDownItems.Count == 2, "temperature sources grouped by model");
            Check(groups[2].Text == "ASUS B760M-D3H D4", "temperature group uses only the board model");
            groups[2].DropDownItems[0].PerformClick();
            Check(selected == "board", "board sensor keeps its original ID");
            groups[0].DropDownItems[1].PerformClick();
            Check(selected == "core", "grouped menu retains sensor ID");
        }
        var rpm = Walk(page).Single(c => c.Text == "910 RPM");
        var duty = Walk(page).Single(c => c.Text == "37%");
        Check(rpm.Parent == duty.Parent && rpm.Right <= duty.Left && rpm.Top + rpm.Height / 2 == duty.Top + duty.Height / 2, "two live columns");
        Check(!Has("0%") && !Has("—"), "zero RPM hides even reported zero duty");
        speeds[1] = speeds[1] with { Rpm = 1321, ControlPercent = 52 };
        speeds[0] = speeds[0] with { ControlPercent = null };
        speeds[2] = speeds[2] with { ControlPercent = 30 };
        WaitFor(() => rpm.Text == "1321 RPM");
        Check(!rpm.IsDisposed && rpm.Text == "1321 RPM" && duty.Text == "52%", "timer refresh without clicking");
        Check(!Has("0%") && Has("0 RPM"), "lost percentage clears without losing tachometer");
        Check(Has("30%") && !Has($"35%\n{t("Live")}"), "reported duty takes priority over command");
        speeds[1] = speeds[1] with { Rpm = 910, ControlPercent = 37 };
        var summary = Walk(page).Single(c => c.Text.Contains(t("SingleTachHint")));
        Check(summary.Text.Contains("Fan #2") && !summary.Text.Contains("1499") && !summary.Text.Contains("Fan #1"), "single spinning board tachometer");
        CheckRow("Fan #1", "0 RPM", null);
        Check(!Walk(page).Any(c => c.AccessibleName?.Contains("Nuvoton") == true) &&
              !Walk(page).OfType<Button>().Any(c => c.AccessibleName?.Contains(t("CpuFan")) == true), "no chip prefix or guessed CPU mapping");
        if (lang == "zh")
        {
            var gpu = speeds[2];
            speeds[1] = speeds[1] with { Rpm = 1031, ControlPercent = 43 };
            page.RefreshSpeeds();
            Check(rpm.Text == "1031 RPM" && duty.Text == "43%", "speed labels update in the monitor tick");
            speeds[1] = speeds[1] with { Rpm = 1291 };
            page.RefreshSpeeds();
            Check(rpm.Text == "1291 RPM", "next speed does not wait for a page timer");
            speeds[1] = speeds[1] with { Rpm = 0, ControlPercent = 67 };
            speeds[2] = gpu with { Rpm = null, ControlPercent = null };
            WaitFor(() => rpm.Text == "0 RPM");
            Check(!duty.Visible && duty.Text == "" && duty.AccessibleName == "", "timer clears stale duty at zero RPM");
            CheckRow("Fan #2", "0 RPM", null);
            CheckRow("GPU Fan", "0 RPM", null);
            speeds[1] = speeds[1] with { Rpm = 910, ControlPercent = 37 };
            speeds[2] = gpu;
            WaitFor(() => rpm.Text == "910 RPM");
            Check(!rpm.IsDisposed && duty.Visible && duty.Text == "37%", "timer restores current duty once RPM returns");
        }
        speeds[0] = speeds[0] with { Rpm = 916, ControlPercent = 0 };
        page.OnShow();
        CheckRow("Fan #1", "916 RPM", "0%");
        Check(Has("916 RPM") && Has(t("IdentifyHint")) && !Walk(page).Any(c => c.Text.Contains(t("SingleTachHint"))), "multiple board signals");
        speeds[0] = speeds[0] with { Rpm = 0, ControlPercent = 69 };
        speeds = [.. speeds, .. Enumerable.Range(3, 5).Select(i =>
            new FanSpeed(devices[i - 1].Name, 0, $"mb{i}", true, i switch { 3 or 4 => 60, 5 or 6 => 100, _ => 0 }))];
        page.OnShow();
        summary = Walk(page).Single(c => c.Text.Contains(t("SingleTachHint")));
        foreach (int index in new[] { 1, 3, 4, 5, 6, 7 }) CheckRow($"Fan #{index}", "0 RPM", null);
        Check(draft.Fans.Profiles.All(p => p.Channels.Count == 0), "readings never configure a channel");
        if (lang == "zh")
        {
            var sample = new Settings { Language = lang };
            sample.Fans.Profiles[0].Channels.Add(new FanChannel { Id = "gpu", Mode = FanMode.Curve });
            var readings = speeds.Select(s => s.ControlId switch
            {
                "mb2" => s with { Rpm = 1378, ControlPercent = 61 },
                "gpu" => s with { Rpm = 1650, ControlPercent = 35 },
                _ => s
            }).ToArray();
            using var populated = new FanPage(() => snapshot, () => readings);
            populated.SetContext(sample, null!, null!);
            var content = preview.Parent!;
            content.Controls.Remove(preview);
            content.Controls.Add(populated);
            populated.OnShow();
            Check(Walk(populated).Count(c => c.Text.EndsWith('%')) == 2, "only two spinning ports show duty in settings");
            using var screenshot = new Bitmap(dialog.Width, dialog.Height);
            dialog.DrawToBitmap(screenshot, new Rectangle(Point.Empty, dialog.Size));
            screenshot.Save(Path.Combine(AppContext.BaseDirectory, "zh-settings.png"));
            content.Controls.Remove(populated);
            content.Controls.Add(preview);
        }
        Resize(920, 830);
        CheckSections();
        CheckRpmColumn();
        Check(!page.VerticalScroll.Visible && summary.Width > 750, "expanded list fits and stretches");
        Render("board-wide");
        Resize(644, 450);
        page.AutoScrollPosition = new Point(0, 280);
        var edit = Walk(page).OfType<Button>().Single(b => b.AccessibleName?.Contains("Fan #2") == true);
        edit.Select();
        Check(page.AutoScrollPosition.Y < 0, "list scrolled with edit selected");
        edit.PerformClick();
        Application.DoEvents();
        Check(page.Controls[0].Top == UIUtils.S(18) && page.AutoScrollPosition == Point.Empty, "no blank space above editor");
        Check(Has("910 RPM") && Has(t("Pump")), "live speed and pump naming in editor");
        Check(Has("ASUS B760M-D3H D4") && !Walk(page).Any(c => c.Text.Contains("Nuvoton")), "editor board model only");
        var name = Walk(page).OfType<TextBox>().Single();
        Walk(page).OfType<Button>().Single(b => b.Text == t("CpuFan")).PerformClick();
        Resize(644, 480);
        Check(name.Text == t("CpuFan") && !name.IsDisposed, "rename survives resize");
        Check(draft.Fans.Profiles[0].Channels.Single() is { Id: "mb2", Mode: FanMode.Hardware } && !draft.Fans.Enabled, "name only, still hardware automatic");
        Check(draft.Fans.Profiles.Skip(1).All(p => p.Channels.Count == 0), "only current profile");
        Render("board-edit");
        Walk(page).OfType<Button>().Single(b => b.Text == "‹  " + t("Back")).PerformClick();
        Application.DoEvents();
        Check(page.Controls[0].Top == UIUtils.S(18) && page.AutoScrollPosition == Point.Empty, "list returns to top");
        page.AutoScrollPosition = new Point(0, 192);
        var first = Walk(page).OfType<Button>().Single(b => b.AccessibleName?.Contains("Fan #1") == true);
        first.Select();
        first.PerformClick();
        Application.DoEvents();
        Check(page.Controls[0].Top == UIUtils.S(18), "scrolled first row opens without leading gap");
        foreach (string key in new[] { "Fixed", "Hardware", "Back" })
        {
            var action = Walk(page).OfType<Button>().Single(b => b.Text == (key == "Back" ? "‹  " : "") + t(key));
            action.Select();
            action.PerformClick();
            Application.DoEvents();
            Check(page.Controls[0].Top == UIUtils.S(18), $"after {key} no focus-induced gap");
        }
        Check(Has(t("CpuFan")) && Has("Fan #2") && Walk(page).Any(c => c.AccessibleName?.Contains("ASUS B760M-D3H D4 · Fan #2") == true), "keep port and model after rename");
        Resize(700, 830);
        Render("board-named");
        Resize(960, 500);
        page.AutoScrollPosition = new Point(0, 300);
        Resize(638, 480);
        Check(page.AutoScrollPosition.Y < 0, "retain scroll position on resize");
        float originalScale = UIUtils.ScaleFactor;
        try
        {
            foreach (float scale in new[] { 1.25f, 1.5f })
            {
                UIUtils.ScaleFactor = scale;
                host.Size = UIUtils.S(new Size(640, 570));
                page.OnShow();
                Resize(host.Width, host.Height);
                CheckSections();
                CheckRpmColumn();
                Check(Walk(page).OfType<Button>().All(b => b.Right <= b.Parent!.ClientSize.Width), "scaled buttons fit");
            }
        }
        finally { UIUtils.ScaleFactor = originalScale; }
        draft.Fans.Profiles[0].Channels.Clear();
        speeds = [new(devices[0].Name, 0, "mb1", true), new(devices[3].Name, 1248, "mb4", true),
            new(devices[7].Name, 802, "gpu", false, 35)];
        Resize(638, 570);
        page.OnShow();
        CheckRow("Fan #4", "1248 RPM", null);
        CheckRow("Fan #5", "0 RPM", null);
        CheckRow("GPU Fan", "802 RPM", "35%");
        CheckRpmColumn();
        Check(!Walk(page).Any(c => c.Text.Contains("Nuvoton") || c.Text.Contains("用途待确认")), "no repeating chip or pending label");
        Render("board-ports");
        var fourth = Walk(page).OfType<Button>().Single(b => b.AccessibleName?.Contains("Fan #4") == true);
        fourth.PerformClick();
        Application.DoEvents();
        Resize(644, 480);
        Check(Has(t("Normal") + "   /   Fan #4") && Has("1248 RPM") && Has("ASUS B760M-D3H D4"), "only short port in editor title");
        Check(!Walk(page).Any(c => c.Text.Contains("Nuvoton")) && Walk(page).OfType<TextBox>().Single().PlaceholderText == "Fan #4", "no controller names in editor");
        Render("board-port4");
        Walk(page).OfType<Button>().Single(b => b.Text == "‹  " + t("Back")).PerformClick();
        Application.DoEvents();
        snapshot = new([
            new("cpu", "Chip · CPU_FAN", 0, 100, null, null) { Kind = HardwareType.SuperIO },
            new("case", "Chip · CHA_FAN1", 0, 100, null, null) { Kind = HardwareType.SuperIO },
            new("pump", "Chip · AIO_PUMP", 0, 100, null, null) { Kind = HardwareType.SuperIO },
            new("other", "Controller · Fan #8", 0, 100, null, null),
            new("unknown", "Fan #9", 0, 100, null, null)
        ], [], null);
        draft.Fans.Profiles[0].Channels.Clear();
        page.OnShow();
        Check(Has(t("CpuFan")) && Has(t("CaseFan")) && Has(t("Pump")), "explicit CPU, chassis and pump labels");
        Check(!Has("Chip") && Has(t("Motherboard")) && Has("Controller") && Has("Fan #8"), "no chip name even if the board model is unavailable");
        Check(Has("Fan #9") && Has(t("OtherDevice")), "category fallback only for unnamed hardware");
        snapshot = new([
            new("cpu", "Chip · CPU_FAN", 0, 100, null, null) { Kind = HardwareType.SuperIO, BoardModel = "Example Board" },
            new("case", "Chip · CHA_FAN1", 0, 100, null, null) { Kind = HardwareType.SuperIO, BoardModel = "Example Board" },
            new("pump", "Chip · AIO_PUMP", 0, 100, null, null) { Kind = HardwareType.SuperIO, BoardModel = "Example Board" },
            devices[7]
        ], [new("package", "Intel Core i5-14600KF · CPU Package", 55)], null);
        speeds = [new("Chip · CPU_FAN", 1250, "cpu", true, 55), new("Chip · AIO_PUMP", 2310, "pump", true),
                  new("Chip · Tach only", 741, null, true), new("Other · Fan #12", 926, "non-writable", false),
                  new(devices[7].Name, 1470, "gpu", false, 33)];
        draft.Fans.Profiles[0].Channels.Add(new() { Id = "offline", Name = "Old fan" });
        page.OnShow();
        Check(Walk(page).Count(c => c.Text == "Example Board") == 1 && Has("CPU_FAN") && Has("CHA_FAN1") &&
              Has("AIO_PUMP") && Has(t("Pump")) && Has("2310 RPM") && Has("GPU Fan"), "one group per model and each controllable port");
        Check(!Walk(page).Any(c => c.Text.Contains("Tach only") || c.Text.Contains("741 RPM") || c.Text.Contains("Fan #12")
              || c.Text.Contains("Intel Core") || c.Text.Contains("CPU Package") || c.Text.Contains("Old fan")), "no read-only or offline rows");
        Check(Walk(page).OfType<Button>().Count(b => b.Text == t("Edit") + "  ›") == 4 &&
              Walk(page).Any(c => c.Text.Contains(t("Bind"))) && draft.Fans.Profiles[0].Channels.Single().Id == "offline",
              "only four controls editable, imported rule can be rebound separately");
        draft.Fans.Profiles[0].Channels.Clear();
        page.OnShow();
        Render("writable-ports");
        foreach (var target in snapshot.Devices)
        {
            string port = FanTemp.src.UI.FanLabels.Port(target.Name);
            Walk(page).Single(c => c.Text == port).Parent!.Controls.OfType<Button>().Single().PerformClick();
            Application.DoEvents();
            Check(Has(t("Normal") + "   /   " + port) && Has(t("Fixed")) && Has(t("Curve")), "editor for " + port);
            Walk(page).OfType<Button>().Single(b => b.Text == "‹  " + t("Back")).PerformClick();
            Application.DoEvents();
        }
        Check(draft.Fans.Profiles[0].Channels.Count == 0 && !draft.Fans.Enabled, "opening control rows changes no settings");
        draft.Fans.Profiles[0].Channels.Add(new() { Id = "gpu", Name = "Custom GPU alias" });
        page.OnShow();
        Check(Has("Custom GPU alias") && Has("GPU Fan") && !Has(t("GpuFan")), "retain user-defined GPU name");
    }
}
