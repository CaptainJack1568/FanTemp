// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using FanTemp;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.SettingsPage;
using LibreHardwareMonitor.Hardware;

internal static class MonitorChecks
{
    static void CheckRateSnapshot(Action<bool, string> check)
    {
        var cfg = new Settings { MonitorItems = [
            new() { Key = "NET.Up", VisibleInPanel = false, VisibleInTaskbar = true },
            new() { Key = "NET.Down", VisibleInPanel = true },
            new() { Key = "DATA.DayUp", VisibleInPanel = true },
            new() { Key = "DATA.DayDown", VisibleInPanel = true },
            new() { Key = "DISK.Read", VisibleInPanel = true },
            new() { Key = "DISK.Write", VisibleInPanel = false, VisibleInTaskbar = false },
            new() { Key = "FPS", VisibleInPanel = true }
        ] };
        object gate = new();
        using var provider = new HardwareValueProvider(new Computer(), cfg, new SensorMap(),
            null!, null!, null!, null!, gate);
        // Supply this tick's already sampled values without starting PresentMon or reading hardware.
        var cache = (Dictionary<string, float?>)typeof(HardwareValueProvider)
            .GetField("_tickCache", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(provider)!;
        cache["NET.Up"] = 0;
        cache["NET.Down"] = 113 * 1024;
        cache["DATA.DayUp"] = 12288;
        cache["DATA.DayDown"] = 345678;
        cache["FPS"] = 60;
        cache["DISK.Read"] = null;
        cache["DISK.Write"] = 123;
        var frame = new Dictionary<string, float?>();
        provider.CaptureMetrics(frame, false, preview: true);
        check(frame.Count == 0, "processor preview never polls rates");
        lock (gate) provider.CaptureMetrics(frame, false);
        check(frame.Count == 6 && !frame.ContainsKey("DISK.Write") && frame["DISK.Read"] == null,
            "enabled rates are sampled once, including missing data");
        lock (gate)
        {
            var blocked = Task.Run(() => provider.GetValue("NET.Down")).GetAwaiter().GetResult();
            check(blocked == null && frame["NET.Up"] == 0 && frame["NET.Down"] == 113 * 1024 &&
                frame["FPS"] == 60 && frame["DATA.DayUp"] == 12288 && frame["DATA.DayDown"] == 345678,
                "hardware lock contention after sampling cannot blank a completed frame");
        }
        cache["FPS"] = null;
        var next = new Dictionary<string, float?>();
        provider.CaptureMetrics(next, true);
        check(next["FPS"] == null && frame["FPS"] == 60 && next["DISK.Write"] == 123,
            "expired frames stay missing and never reuse a previous FPS");
    }

    public static void Run(Action<bool, string> check)
    {
        CheckRateSnapshot(check);
        var arch = typeof(IHardware).Assembly.GetType("LibreHardwareMonitor.Hardware.Cpu.IntelCpu+MicroArchitecture");
        check(arch?.GetEnumNames().Contains("PantherLake") == true, "CPU library includes Panther Lake");
        var cfg = new Settings();
        cfg.InitDefaultItems();
        cfg.MonitorItems.RemoveAll(x => x.Key == "GPU.Voltage");
        cfg.CheckAndAppendMissingItems();
        cfg.CheckAndAppendMissingItems();
        var gpuVoltage = cfg.MonitorItems.Single(x => x.Key == "GPU.Voltage");
        check(!gpuVoltage.VisibleInPanel && !gpuVoltage.VisibleInTaskbar &&
              gpuVoltage.SortIndex == cfg.MonitorItems.Single(x => x.Key == "GPU.Power").SortIndex + 1,
              "GPU voltage is optional and added once after power");

        var voltage = new CpuVoltage();
        Dictionary<string, object?> Add(HardwareType type, string device, string name, float value)
        {
            var sensor = DispatchProxy.Create<ISensor, FanSpeedChecks.ReadOnlyProxy>();
            var fields = new Dictionary<string, object?> { ["get_Name"] = name, ["get_Value"] = value };
            ((FanSpeedChecks.ReadOnlyProxy)(object)sensor).Values = fields;
            voltage.Add(type, device, sensor);
            return fields;
        }
        Add(HardwareType.GpuNvidia, "GPU", "Vcore", 1.01f);
        Add(HardwareType.SuperIO, "Board", "Vcore SoC", 1.02f);
        Add(HardwareType.SuperIO, "Board", "CPU VDDIO", 1.03f);
        check(voltage.Read().Value == null, "CPU ignores unrelated voltage rails");
        var vid = Add(HardwareType.Cpu, "Intel Core", "CPU Core", 1.24f);
        check(voltage.Read() == (CpuVoltage.Source.Vid, 1.24f), "Intel CPU Core reports VID");
        var board = Add(HardwareType.SuperIO, "Board", "CPU VCore", 1.18f);
        var vr = Add(HardwareType.SuperIO, "Board", "CPU VR VOUT", 1.17f);
        Add(HardwareType.Cpu, "CPU", "CPU Core Voltage", 1.09f);
        check(voltage.Read() == (CpuVoltage.Source.Vid, 1.24f), "automatic selection prefers VID over supply readings");
        vid["get_Value"] = null;
        check(voltage.Read() == (CpuVoltage.Source.VrOut, 1.17f), "CPU VR output precedes Vcore");
        vr["get_Value"] = float.NaN;
        check(voltage.Read() == (CpuVoltage.Source.Vcore, 1.18f), "Vcore precedes a generic core voltage");
        board["get_Value"] = 0f;
        check(voltage.Read() == (CpuVoltage.Source.Core, 1.09f), "automatic selection falls back to core telemetry");
        board["get_Value"] = 1.2f;
        check(voltage.Read() == (CpuVoltage.Source.Vcore, 1.2f), "Vcore recovers without remapping");
        vid["get_Value"] = 1.31f;
        check(voltage.Read() == (CpuVoltage.Source.Vid, 1.31f), "automatic selection returns to VID when it recovers");

        check(MetricUtils.GetValueStr("CPU.Temp", 38.8f, dashboard: true) == "39" &&
              MetricUtils.GetValueStr("GPU.Load", 31.3f, dashboard: true) == "31", "dashboard whole degrees and percentages");
        check(MetricUtils.GetValueStr("CPU.Voltage", 1.24f, dashboard: true) == 1.24f.ToString("0.00") &&
              MetricUtils.GetValueStr("CPU.Temp", 38.8f) != "39", "voltage and detail precision preserved");
        var gpuClock = new MetricItem { Key = "GPU.Clock", BoundConfig = new MonitorItemConfig { Key = "GPU.Clock" },
            Value = 210 };
        string idleClock = 0.21f.ToString("0.00") + "GHz";
        check(gpuClock.GetFormattedText(false) == idleClock && gpuClock.GetFormattedText(true) == idleClock,
            "GPU GHz value uses two decimal places on both displays");
        gpuClock.Value = 1777;
        check(gpuClock.GetFormattedText(false) == 1.78f.ToString("0.00") + "GHz", "active GPU rounded GHz");
        gpuClock.BoundConfig.UnitTaskbar = "MHz";
        check(gpuClock.GetFormattedText(true) == "1777MHz", "custom frequency unit converts the value");
        gpuClock.BoundConfig.UnitTaskbar = "MHZ";
        gpuClock.BoundConfig.UnitPanel = "ghz";
        check(gpuClock.GetFormattedText(true) == "1777MHZ" &&
              gpuClock.GetFormattedText(false) == 1.78f.ToString("0.00") + "ghz",
              "case-insensitive unit change with an unchanged sample");
        gpuClock.Value = 1777.75f;
        check(gpuClock.GetFormattedText(true) == "1778MHZ", "MHz rounds to the nearest integer");
        check(MetricUtils.GetValueStr("CPU.Clock", 4549) == 4.55f.ToString("0.00") &&
              MetricUtils.GetValueStr("CPU.Clock", 4500) == 4.5f.ToString("0.00"), "CPU clock precision");
        var item = new MetricItem { Key = "GPU.Load", BoundConfig = new MonitorItemConfig { Key = "GPU.Load" } };
        check(MetricUtils.GetValueStr("GPU.Power", 0.375f, dashboard: true) == 0.375.ToString("0.000") &&
              MetricUtils.GetValueStr("CPU.Power", 5.91f, dashboard: true) == 5.9.ToString("0.0") &&
              MetricUtils.GetValueStr("GPU.Power", 47.6f, dashboard: true) == "48",
              "CPU/GPU power precision follows the monitoring panel scale");
        check(item.GetFormattedText(false) == "--", "missing GPU load");
        foreach (int percent in new[] { 20, 30, 27, 3, 0 })
        {
            item.Value = percent;
            check(item.GetFormattedText(false).StartsWith(percent.ToString()) && item.CachedPercent == percent / 100d,
                $"bar and number change together at {percent} percent");
        }
        item.Value = null;
        check(item.GetFormattedText(true) == "--" && item.CachedUnitText == "", "missing value clears stale display");
        foreach (string key in new[] { "FPS", "CASE.Fan", "MOBO.Temp", "MEM.Load", "BAT.Power", "GPU.Clock", "DISK.Read", "NET.Up" })
        {
            var missing = new MetricItem { Key = key, BoundConfig = new MonitorItemConfig { Key = key }, Value = 60 };
            missing.GetFormattedText(false);
            missing.Value = null;
            check(missing.GetFormattedText(false) == "--" && missing.GetFormattedText(true) == "--" &&
                missing.CachedUnitText == "" && missing.CachedPercent == 0, $"missing {key} clears text and bar");
        }
        foreach (var (bytes, number, unit) in new (float, string, string)[] {
            (0, "0", "KB"), (300, "1", "KB"), (88000, "86", "KB"),
            (1023.6f * 1024, 1d.ToString("F1"), "MB"), (1.26f * 1048576, 1.3.ToString("F1"), "MB"),
            (2.5f * 1073741824, 2.5.ToString("F2"), "GB") })
        {
            check(MetricUtils.GetValueStr("NET.Up", bytes) == number &&
                MetricUtils.GetValueStr("DISK.Read", bytes) == number &&
                MetricUtils.GetUnitStr("NET.Up", bytes, MetricUtils.UnitContext.Panel) == unit + "/s" &&
                MetricUtils.GetUnitStr("DISK.Read", bytes, MetricUtils.UnitContext.Taskbar) == unit,
                $"panel and taskbar rates agree at {bytes} bytes/s");
        }
        var settings = Settings.Load();
        int mode = settings.MemoryDisplayMode;
        float total = Settings.DetectedRamTotalGB;
        try
        {
            Settings.DetectedRamTotalGB = 32;
            settings.MemoryDisplayMode = 1;
            check(MetricUtils.GetValueStr("MEM.Load", 25, dashboard: true) == 8d.ToString("F1") &&
                MetricUtils.GetUnitStr("MEM.Load", 25, MetricUtils.UnitContext.Panel) == "GB", "GB precision");
            settings.MemoryDisplayMode = 0;
            check(MetricUtils.GetValueStr("MEM.Load", 25, dashboard: true) == "25" &&
                MetricUtils.GetUnitStr("MEM.Load", 25, MetricUtils.UnitContext.Panel) == "%", "custom RAM percentage");
        }
        finally
        {
            settings.MemoryDisplayMode = mode;
            Settings.DetectedRamTotalGB = total;
        }
        check(cfg.RefreshMs == 1000 && UIController.NextRefresh(0, 100, cfg.RefreshMs) == 1100,
            "default cadence is independent of foreground window and visibility");
        var saved = new Settings { RefreshMs = 500, ShowTaskbar = true, HideMainForm = true }.DeepClone();
        check(saved.RefreshMs == 500 && saved.ShowTaskbar && saved.HideMainForm &&
              UIController.NextRefresh(1000, 1005, saved.RefreshMs) == 1500,
              "taskbar-only settings retain a custom refresh rate after serialization");
        long due = UIController.NextRefresh(0, 400, 1000);
        for (int i = 0; i < 100; i++)
            due = UIController.NextRefresh(due, due + i % 35, 1000);
        check(due == 101400, "normal timer jitter does not shift the sampling grid");
        check(UIController.NextRefresh(due, due + 2500, 1000) == due + 3500 &&
              UIController.NextRefresh(due, due + 990, 1000) == due + 1990, "late refresh does not queue catch-up samples");
        check(UIController.NextRefresh(1000, 1010, 100) == 1100, "manual fast refresh stays on its own cadence");
        check(HardwareMonitor.BoardReadDue(990) && !HardwareMonitor.BoardReadDue(500),
            "normal jitter keeps a board update while faster ticks are limited");
        CheckSensorChoices(check);
    }

    private static void CheckSensorChoices(Action<bool, string> check)
    {
        LanguageManager.Load("zh");
        var live = new Settings();
        var draft = live.DeepClone();
        using var page = new SystemHardwarPage();
        page.SetContext(draft, null!, null!);
        LiteComboBox Box(string key) => page.Controls.Find(key, true).OfType<LiteComboBox>().Single();
        void Choose(string key, int index)
        {
            var box = Box(key);
            box.SelectedIndex = index;
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(box.Inner, [EventArgs.Empty]);
        }

        var counters = Box(nameof(Settings.PreferSystemCounters));
        var smb = Box(nameof(Settings.ExcludeSmbFromTotals));
        check(draft.PreferSystemCounters && draft.ExcludeSmbFromTotals &&
              counters.Text == "启用" && smb.Text == "启用", "both collection options default to enabled");
        counters.SelectedIndex = 1;
        check(!draft.PreferSystemCounters && draft.ExcludeSmbFromTotals && live.PreferSystemCounters,
            "counter selection affects only its draft setting");
        smb.SelectedIndex = 1;
        check(!draft.ExcludeSmbFromTotals && live.ExcludeSmbFromTotals && smb.Text == "不启用",
            "SMB exclusion selection affects only the draft");

        var cpu = Box("CPU.Temp");
        draft.PreferredCpuTemp = "/intelcpu/0/temperature/16";
        page.FillTemperatureSource("CPU.Temp", null);
        check(!cpu.Enabled && cpu.SelectedValue == draft.PreferredCpuTemp &&
              cpu.Text == LanguageManager.T("Fan.Waiting") && live.PreferredCpuTemp == "",
            "a busy first scan waits for the saved sensor instead of reporting it missing");
        int attempts = 0;
        page.RefreshPendingTemperatures((key, device) =>
        {
            attempts++;
            check(key == "CPU.Temp" && device == "", "retry only the pending CPU temperature");
            return [(draft.PreferredCpuTemp, "CPU Package · 33 °C")];
        });
        check(attempts == 1 && cpu.Enabled && cpu.SelectedValue == draft.PreferredCpuTemp && cpu.Text.Contains("33 °C"),
            "the settings refresh restores the saved CPU sensor after a busy scan");
        page.FillTemperatureSource("CPU.Temp", null);
        page.RefreshPendingTemperatures((_, _) => null);
        check(!cpu.Enabled && cpu.Text.Contains("33 °C") && cpu.SelectedValue == draft.PreferredCpuTemp,
            "continued contention retains the last matched CPU choice");
        page.RefreshPendingTemperatures((_, _) => [(draft.PreferredCpuTemp, "CPU Package · 34 °C")]);
        page.RefreshPendingTemperatures((_, _) => throw new InvalidOperationException("completed discovery was retried"));
        check(cpu.Enabled && cpu.Text.Contains("34 °C"), "retry stops after a successful scan");
        Choose("CPU.Temp", 0);
        page.FillTemperatureSource("CPU.Temp", [("CPU.MaxCore", "Core Max · 72 °C"),
            ("cpu/0/temp/0", "CPU Package · 65 °C")]);
        check(cpu.SelectedValue == "" && cpu.Items[1]!.ToString() == "最高核心温度 · 72 °C" &&
              Box("MOBO.Temp").SelectedValue == "", "automatic and localized temperature sources");
        const string board = "System [ASUS B760M-D3H D4]";
        draft.PreferredMoboTemp = board;
        page.FillTemperatureSource("MOBO.Temp", [(board, "System · 42 °C")]);
        check(Box("MOBO.Temp").SelectedValue == board && Box("MOBO.Temp").Text.Contains("42 °C") &&
              draft.PreferredMoboTemp == board, "show the current board reading without rewriting a saved choice");
        typeof(ComboBox).GetMethod("OnDropDown", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(cpu.Inner, [EventArgs.Empty]);
        check(cpu.Enabled && cpu.Items.Count == 3, "busy discovery keeps the open list usable");
        Choose("CPU.Temp", 1);
        page.RefreshPendingTemperatures((_, _) => [("CPU.MaxCore", "Core Max · 74 °C")]);
        check(cpu.SelectedValue == "CPU.MaxCore" && cpu.Text.Contains("74 °C") && draft.PreferredCpuTemp == "CPU.MaxCore",
            "a pending scan honors a new choice committed from the open list");
        page.FillTemperatureSource("CPU.Temp", []);
        check(cpu.Enabled && cpu.Text.Contains(LanguageManager.T("Fan.Missing")) &&
              cpu.SelectedValue == "CPU.MaxCore" && draft.PreferredCpuTemp == "CPU.MaxCore" &&
              live.PreferredCpuTemp == "", "retain an offline temperature choice in the draft");
        page.FillTemperatureSource("CPU.Temp", [("cpu/0/temp/0", "CPU Package · 70 °C"),
            ("CPU.MaxCore", "Core Max · 76 °C")]);
        check(cpu.SelectedIndex == 2 && cpu.Text.Contains("76 °C"), "restore a sensor by ID after a sample change");

        var clock = Box("CPU.Clock");
        page.FillCpuClocks([]);
        check(clock.Visible && !clock.Enabled && clock.Items.Count == 1 &&
              clock.Text == LanguageManager.T("Menu.Auto") && draft.PreferredCpuClock == "",
            "a uniform CPU shows a read-only automatic clock source");
        var voltage = Box("CPU.Voltage");
        page.FillCpuVoltages([]);
        check(!voltage.Parent!.Visible && draft.PreferredCpuVoltage == "", "no CPU voltage sources hides the selector");
        page.FillCpuVoltages([("VID", LanguageManager.T("Menu.CoreVid"))]);
        check(voltage.Visible && voltage.SelectedValue == "" && voltage.Text == "自动（VID 优先）" &&
              voltage.Items.Count == 2 && voltage.Items[1]!.ToString() == "核心 VID",
            "a uniform CPU can show VID and use automatic by default");
        Choose("CPU.Voltage", 1);
        page.FillCpuVoltages(null);
        check(voltage.SelectedValue == "VID" && draft.PreferredCpuVoltage == "VID" && live.PreferredCpuVoltage == "",
            "busy discovery keeps the draft voltage choice");
        List<(string Value, string Label)> groups = [("P", LanguageManager.T("Menu.PerformanceCores")),
            ("E", LanguageManager.T("Menu.EfficiencyCores"))];
        page.FillCpuClocks(groups);
        check(clock.Visible && clock.Enabled && clock.SelectedValue == "" && clock.Text == "自动（整体速度）" &&
              clock.Items.Count == 3 && clock.Items[1]!.ToString() == "性能核", "show automatic and detected groups");
        Choose("CPU.Clock", 2);
        page.FillCpuClocks(null);
        check(clock.Visible && clock.SelectedValue == "E" && draft.PreferredCpuClock == "E" &&
              live.PreferredCpuClock == "" && draft.PreferredCpuTemp == "CPU.MaxCore",
            "busy discovery keeps the draft clock separate from the live clock and temperature");
        page.FillCpuClocks([.. groups, ("LP", LanguageManager.T("Menu.LowPowerCores"))]);
        Choose("CPU.Clock", 3);
        page.FillCpuClocks([]);
        check(clock.Visible && !clock.Enabled && clock.SelectedValue == "" && draft.PreferredCpuClock == "LP",
            "a uniform CPU keeps the portable preference while using automatic speed");
        page.FillCpuClocks(groups);
        check(clock.SelectedValue == "LP" && clock.Text.StartsWith("自动（整体速度）") && clock.SelectedIndex != 0,
            "an unsupported group uses overall speed without overwriting the draft");
        List<(string Value, string Label)> rails = [("VID", LanguageManager.T("Menu.CoreVid")),
            ("VOUT", "VR VOUT"), ("Vcore", "Vcore"), ("Core", LanguageManager.T("Menu.CoreVoltage"))];
        page.FillCpuVoltages(rails);
        Choose("CPU.Voltage", 3);
        page.FillCpuVoltages([("VID", "核心 VID")]);
        check(voltage.SelectedValue == "Vcore" && voltage.Text.Contains(LanguageManager.T("Fan.Missing")) &&
              draft.PreferredCpuVoltage == "Vcore" && draft.PreferredCpuClock == "LP",
            "missing voltage source keeps its identity and leaves frequency unchanged");
        page.FillCpuVoltages([]);
        check(voltage.Visible && voltage.SelectedValue == "Vcore" && voltage.Items.Count == 2,
            "a portable copy without any voltage channels can still return to automatic");
        page.FillCpuVoltages(rails);
        check(voltage.SelectedIndex == 3 && voltage.Text == "Vcore", "restore a returning voltage source by ID");
        Choose("CPU.Voltage", 2);
        page.FillTemperatureSource("GPU.Temp", [("gpu/0/temp/1", "GPU Hot Spot · 63 °C")]);
        page.FillTemperatureSource("DISK.Temp", [("disk/0/temp/2", "Temperature #2 · 45 °C")]);
        Choose("GPU.Temp", 1);
        Choose("DISK.Temp", 1);
        SettingsChanger.Merge(live, draft);
        var saved = live.DeepClone();
        check(!saved.PreferSystemCounters && !saved.ExcludeSmbFromTotals,
            "both collection choices survive apply and serialization");
        counters.SelectedIndex = 0;
        smb.SelectedIndex = 0;
        check(draft.PreferSystemCounters && draft.ExcludeSmbFromTotals, "both options can be re-enabled");
        check(saved.PreferredCpuClock == "LP", "CPU clock preference survives settings round trip");
        check(saved.PreferredCpuVoltage == "VOUT", "CPU voltage preference survives settings round trip");
        check(saved.PreferredMoboTemp == board && saved.PreferredCpuTemp == "CPU.MaxCore" && saved.PreferredGpuTemp == "gpu/0/temp/1" &&
              saved.PreferredDiskTemp == "disk/0/temp/2", "temperature source IDs survive settings round trip");
        Box(nameof(Settings.PreferredGpu)).AddItem("Second GPU", "gpu/1");
        Choose(nameof(Settings.PreferredGpu), 1);
        check(draft.PreferredGpu == "gpu/1" && draft.PreferredGpuTemp == "" &&
              draft.PreferredDiskTemp == saved.PreferredDiskTemp, "switching GPU resets only its temperature source");
        Box(nameof(Settings.PreferredDisk)).AddItem("Second disk", "Second disk");
        Choose(nameof(Settings.PreferredDisk), 1);
        check(draft.PreferredDisk == "Second disk" && draft.PreferredDiskTemp == "" &&
              draft.PreferredCpuTemp == "CPU.MaxCore", "switching disk leaves CPU source unchanged");
        check(new[] { "GPU.Temp", "DISK.Temp" }.All(key =>
            !Box(key).Enabled && Box(key).Items.Count == 1 && Box(key).Text == LanguageManager.T("Fan.Waiting")),
            "a busy scan after a device change removes the previous device's choices");
        int busyReads = 0;
        page.RefreshPendingTemperatures((_, _) => { busyReads++; return null; });
        check(busyReads == 1, "a busy refresh does not wait for the same hardware lock twice");
        page.RefreshPendingTemperatures((key, device) => (key, device) switch
        {
            ("GPU.Temp", "gpu/1") => [("gpu/1/temp/0", "GPU Core · 28 °C")],
            ("DISK.Temp", "Second disk") => [("disk/1/temp/0", "Temperature · 37 °C")],
            _ => throw new InvalidOperationException("retried an unrelated source or an old device")
        });
        check(Box("GPU.Temp").Enabled && Box("DISK.Temp").Enabled &&
              Box("GPU.Temp").Items.Count == 2 && Box("DISK.Temp").Items.Count == 2 &&
              draft.PreferredGpuTemp == "" && draft.PreferredDiskTemp == "",
            "retry uses each new device and leaves its automatic selection intact");
        Choose("CPU.Temp", 0);
        check(draft.PreferredCpuTemp == "" && live.PreferredCpuTemp == "CPU.MaxCore", "restore automatic selection");
        Choose("CPU.Clock", 0);
        page.FillCpuClocks(groups);
        check(clock.SelectedIndex == 0 && clock.Items.Count == 3 && draft.PreferredCpuClock == "" &&
              live.PreferredCpuClock == "LP", "explicit automatic discards only the draft preference");
        Choose("CPU.Voltage", 0);
        page.FillCpuVoltages(rails);
        check(voltage.SelectedIndex == 0 && draft.PreferredCpuVoltage == "" && live.PreferredCpuVoltage == "VOUT",
            "restore automatic voltage in the draft only");
        SettingsChanger.Merge(live, draft);
        check(live.DeepClone().PreferredCpuClock == "", "automatic CPU speed persists after apply");
        check(live.DeepClone().PreferredCpuVoltage == "", "automatic CPU voltage persists after apply");
    }
}
