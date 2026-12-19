// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using FanTemp;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.SettingsPage;

static partial class Program
{
    static void CheckCalibration()
    {
        var live = new Settings();
        var items = HardwareCalibration.Items;
        Check(items.Select(i => i.Default).SequenceEqual([65f, 4200, 100, 1800, 4000, 5000, 3500, 3000]) &&
              items.All(i => i.Resolve(live) == (i.Default, CalibrationSource.Default)), "eight stable fallbacks");
        var hw = new CalibrationReadings("CPU A", 144, 3300, "/gpu/0", "Card A", 125, 1737, 3000,
            "Fan #1", "Pump #2", "Fan #3");
        var cpu = HardwareCalibration.Find("CPU.Power")!;
        var gpu = HardwareCalibration.Find("GPU.Clock")!;
        var fan = HardwareCalibration.Find("CPU.Fan")!;
        HardwareCalibration.Accept(live, hw);
        Check(cpu.Resolve(live) == (144, CalibrationSource.Auto) &&
              gpu.Resolve(live) == (1737, CalibrationSource.Auto) &&
              fan.Resolve(live) == (4000, CalibrationSource.Default), "limits only for verified capabilities");
        Check(MetricUtils.GetState("CPU.Power", 199) == MetricUtils.STATE_SAFE &&
              MetricUtils.GetState("GPU.Fan", 7000) == MetricUtils.STATE_SAFE, "a full bar is not a fault");
        var draft = live.DeepClone();
        cpu.SetManual(draft, 150);
        gpu.SetManual(draft, 2000);
        fan.SetManual(draft, 1800);
        Check(live.ManualCalibration.Count == 0, "cancel leaves no manual values");
        SettingsChanger.Merge(live, draft);
        cpu.SetManual(draft, null);
        HardwareCalibration.Accept(live, hw with { CpuPower = 155 });
        Check(cpu.Resolve(live) == (150, CalibrationSource.Manual), "refresh and later draft changes preserve applied value");
        var json = JsonSerializer.Serialize(live);
        var restored = JsonSerializer.Deserialize<Settings>(json)!;
        Check(!json.Contains("DetectedLimits") && json.Contains(nameof(Settings.ManualCalibration)) &&
              restored.DetectedLimits == CalibrationReadings.Empty, "only overrides persisted");
        HardwareCalibration.Accept(restored, hw);
        Check(cpu.Resolve(restored) == (150, CalibrationSource.Manual) &&
              fan.Resolve(restored) == (1800, CalibrationSource.Manual), "manual survives restart");
        HardwareCalibration.Accept(restored, hw with { Cpu = "CPU B", GpuName = "Card B", CpuFan = "Fan #2" });
        Check(cpu.Resolve(restored).Source == CalibrationSource.Auto && gpu.Resolve(restored).Source == CalibrationSource.Auto &&
              fan.Resolve(restored).Source == CalibrationSource.Default, "new device or port has independent limits");
        HardwareCalibration.Accept(restored, hw);
        Check(gpu.Resolve(restored).Value == 2000 && fan.Resolve(restored).Value == 1800, "original limits restored on return");
        restored.PreferredGpu = "/gpu/1";
        Check(gpu.Resolve(restored).Source == CalibrationSource.Default, "pending GPU switch cannot reuse other GPU");
        gpu.SetManual(restored, 1850);
        HardwareCalibration.Accept(restored, hw with { GpuId = "/gpu/1" });
        Check(gpu.Resolve(restored) == (1850, CalibrationSource.Manual), "bind an edit made before hardware refresh");
        restored.PreferredCpuFan = "Fan #3";
        Check(fan.Resolve(restored).Source == CalibrationSource.Default, "new fan channel is independent");
        cpu.SetManual(restored, null);
        HardwareCalibration.Accept(restored, hw with { CpuPower = float.PositiveInfinity });
        Check(cpu.Resolve(restored) == (65, CalibrationSource.Default), "invalid reported limit falls back");
        HardwareCalibration.Accept(restored, hw);
        Check(cpu.Resolve(restored) == (144, CalibrationSource.Auto), "clear follows hardware again");
        var display = Settings.Load();
        var before = display.DetectedLimits;
        var overrides = display.ManualCalibration;
        try
        {
            display.ManualCalibration = new();
            HardwareCalibration.Accept(display, hw);
            Check(MetricUtils.GetProgressValue("CPU.Power", 72) == 0.5, "bar uses the reported scale");
            cpu.SetManual(display, 100);
            Check(MetricUtils.GetProgressValue("CPU.Power", 72) == 0.72 &&
                  MetricUtils.GetProgressValue("CPU.Power", 110) == 1 && cpu.Resolve(display).Value == 100,
                  "bar uses the manual value and caps overflow without learning it");
            cpu.SetManual(display, null);
            HardwareCalibration.Accept(display, CalibrationReadings.Empty);
            Check(MetricUtils.GetProgressValue("CPU.Power", 32.5) == 0.5, "bar uses the fallback scale");
        }
        finally
        {
            display.ManualCalibration = overrides;
            display.DetectedLimits = before;
        }
    }

    static void CheckCalibrationPage(string lang, SystemHardwarPage page)
    {
        var editors = Walk(page).OfType<CalibrationEditor>().ToDictionary(c => c.Name);
        Check(editors.Count == 8, "all calibration inputs available " + lang);
        foreach (var editor in editors.Values)
        {
            var row = (LiteSettingsItem)editor.Parent!;
            var field = Walk(editor).OfType<TextBox>().Single();
            var label = editor.Controls.OfType<Label>().Single();
            Check(row.Label.Right <= editor.Left && editor.Left > 0 && field.Enabled && !field.ReadOnly &&
                float.TryParse(field.Text, out var value) && value > 0 &&
                label.Text == LanguageManager.T("Menu.CalibrationDefault") && label.ForeColor == UIColors.TextSub &&
                TextRenderer.MeasureText(label.Text, label.Font).Width <= label.Width, "editable value and source fit " + lang);
        }
        var power = editors["Calibration.CPU.Power"];
        var input = Walk(power).OfType<TextBox>().Single();
        var source = power.Controls.OfType<Label>().Single();
        input.Text = "145";
        page.RefreshSources([]);
        Check(input.Text == "145" && page.CommitCalibration() && source.ForeColor == UIColors.TextSub &&
              power.Controls.OfType<Button>().Single().ForeColor == UIColors.Primary &&
              source.Text == LanguageManager.T("Menu.CalibrationManual"), "manual entry survives refresh " + lang);
        power.Controls.OfType<Button>().Single().PerformClick();
        Check(input.Text == "65" && source.Text == LanguageManager.T("Menu.CalibrationDefault"), "one-row reset " + lang);
        foreach (string bad in new[] { "0", "-5", "NaN", "1e7", "2001", "text" })
        {
            input.Text = bad;
            Check(!page.CommitCalibration() && power.Invalid, "reject invalid scale " + bad);
        }
        input.Clear();
        Check(page.CommitCalibration() && input.Text == "65", "clearing restores a numeric fallback");
        if (lang != "zh") return;

        using var host = new Panel { Size = new(628, 570) };
        using var sample = new SystemHardwarPage();
        var cfg = new Settings { Language = lang };
        HardwareCalibration.Accept(cfg, new("CPU", 144, 3300, "/gpu/0", "GPU", null, 1737, 3000, "Fan #1"));
        HardwareCalibration.Find("CPU.Fan")!.SetManual(cfg, 1800);
        sample.SetContext(cfg, null!, null!);
        host.Controls.Add(sample);
        host.CreateControl();
        var automatic = Walk(sample).OfType<CalibrationEditor>().Single(e => e.Name == "Calibration.CPU.Power");
        var card = automatic.Parent!.Parent!.Parent!.Parent!;
        using var bitmap = new Bitmap(card.Width, card.Height);
        card.DrawToBitmap(bitmap, card.ClientRectangle);
        bitmap.Save(Path.Combine(AppContext.BaseDirectory, "zh-calibration.png"));
        var text = Walk(automatic).OfType<TextBox>().Single();
        Check(text.Text == "144" && !text.ReadOnly && automatic.Controls.OfType<Label>().Single().ForeColor == UIColors.TextSub,
              "auto value is editable and its source uses the same colour as the other labels");
        text.Text = "140";
        HardwareCalibration.Accept(cfg, cfg.DetectedLimits with { CpuPower = 150 });
        sample.RefreshSources([]);
        Check(text.Text == "140" && sample.CommitCalibration() && cfg.ManualCalibration.Count == 2,
              "discovery cannot interrupt an edit");
        text.Clear();
        Check(sample.CommitCalibration() && text.Text == "150" && cfg.ManualCalibration.Count == 1,
              "clear restores latest detected limit and leaves other rows untouched");
    }
}
