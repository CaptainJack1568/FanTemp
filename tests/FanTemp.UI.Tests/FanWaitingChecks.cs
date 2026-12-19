// SPDX-License-Identifier: GPL-3.0-only
using FanTemp;
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.SystemServices;
using FanTemp.src.UI;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.SettingsPage;

static partial class Program
{
    static void CheckFanWaiting(string lang)
    {
        string T(string key) => LanguageManager.T("Fan." + key);
        var waiting = new FanFault("Fan.SampleStale", "cpu", "Mock board · Fan #1",
            "package", "Mock CPU · CPU Package", 33, DateTime.UtcNow.AddSeconds(-9));
        FanSnapshot snapshot = new([new("cpu", "Mock board · Fan #1", 20, 100, null, null)],
            [new("package", "Mock CPU · CPU Package", null)], null) { Waiting = waiting };
        var draft = new Settings { Language = lang };
        draft.Fans.Enabled = true;
        draft.Fans.Profiles[0].Channels.Add(new() { Id = "cpu", Mode = FanMode.Fixed, FixedPercent = 50 });

        using var host = new Panel { Size = new Size(638, 570) };
        using var page = new FanPage(() => snapshot);
        host.Controls.Add(page);
        host.CreateControl();
        page.SetContext(draft, null!, null!);
        page.OnShow();

        var state = Walk(page).OfType<Label>().Single(label => label.Text == "●  " + T("WaitingTemp"));
        var reason = FanLabels.Waiting(snapshot);
        Check(!state.Text.Contains("Fan.WaitingTemp") && TextRenderer.MeasureText(state.Text, state.Font).Width <= state.Width &&
              Walk(page).OfType<LiteCheck>().Single(c => c.Text == T("Enable")).Checked &&
              Walk(page).Any(c => c.Text == reason && c.ForeColor == state.ForeColor) &&
              reason.Contains("CPU Package") && reason.Contains("Fan #1"), $"waiting preserves enabled state and identifies source in {lang}");

        Walk(page).OfType<Button>().Single(b => b.Text == T("Edit") + "  ›").PerformClick();
        Application.DoEvents();
        var test = Walk(page).OfType<Button>().Single(b => b.Text == T("Test") + " · 5 s");
        Check(!test.Enabled && Walk(page).Any(c => c.Text == reason), $"waiting disables temporary tests in {lang}");
        if (lang != "zh") return;
        snapshot = snapshot with { Waiting = null };
        WaitFor(() => test.Enabled);
        Check(!test.IsDisposed && test.Enabled && draft.Fans.Enabled && !Walk(page).Any(c => c.Text == reason),
              "recovery clears the warning without closing the editor or changing the draft");
    }
}
