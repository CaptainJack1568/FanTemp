// SPDX-License-Identifier: GPL-3.0-only
using FanTemp;
using FanTemp.FanControl;
using FanTemp.src.Core;
using FanTemp.src.Core.Actions;
using FanTemp.src.SystemServices;
using FanTemp.src.UI;
using FanTemp.src.UI.Controls;
using FanTemp.src.UI.SettingsPage;
using HardwareType = LibreHardwareMonitor.Hardware.HardwareType;

static partial class Program
{
    private sealed class ReviewHost(Settings settings) : SettingsForm(settings, null!, null!)
    {
        internal void Escape()
        {
            var msg = new Message();
            ProcessCmdKey(ref msg, Keys.Escape);
        }
    }

    static void CheckFanReview(string lang)
    {
        string T(string key) => LanguageManager.T("Fan." + key);
        const string gpu = "NVIDIA GeForce RTX 3050";
        const string board = "ASUS B760M-D3H D4";
        FanSnapshot data = new([
            new("gpu", gpu + " · GPU Fan", 0, 100, 35, "core") { Kind = HardwareType.GpuNvidia },
            new("cpu", "Nuvoton NCT6798D · Fan #2", 0, 100, null, null) { Kind = HardwareType.SuperIO, BoardModel = board },
            new("case", "Nuvoton NCT6798D · Fan #3", 0, 100, null, null) { Kind = HardwareType.SuperIO, BoardModel = board }
        ], [new("core", gpu + " · GPU Core", 41), new("pkg", "Intel Core i5-14600KF · CPU Package", 63)], null);
        var live = new Settings { Language = lang };
        live.InitDefaultItems();
        live.Fans.Profiles[0].Channels.AddRange([
            new() { Id = "gpu", Mode = FanMode.Curve, Rules = [new() { SensorId = "core" }] },
            new() { Id = "cpu", Mode = FanMode.Curve, Rules = [new() { SensorId = "pkg" }] },
            new() { Id = "case", Mode = FanMode.Hardware }
        ]);
        using var host = new Panel { Size = new Size(1024, 780) };
        using var dialog = new ReviewHost(live) { TopLevel = false };
        host.Controls.Add(dialog);
        host.CreateControl();
        dialog.Visible = true;
        dialog.SwitchPage("Fans");
        var page = Walk(dialog).OfType<FanPage>().Single();
        var enabled = Walk(page).OfType<LiteCheck>().Single();
        var interval = Walk(page).OfType<NumericUpDown>().Single();
        Check(interval.Value == 1000 && interval.Minimum == 100 && interval.Maximum == 5000 && interval.Increment == 100 &&
            interval.AccessibleDescription == T("SampleHint") && T("SampleHint").Contains("1000"), "sampling explanation and original range");
        enabled.Checked = true;
        int accepts = 0;
        FanReview Open()
        {
            dialog.ShowFanReview(data, () => accepts++);
            return Walk(dialog).OfType<FanReview>().Single();
        }
        static void Save(Control view, string file)
        {
            using var bitmap = new Bitmap(view.Width, view.Height);
            view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.Size));
            bitmap.Save(Path.Combine(AppContext.BaseDirectory, file + ".png"));
        }
        static bool Has(Control group, string text) => Walk(group).Any(c => c.Text == text);
        void CheckFooter(FanReview view)
        {
            Control note = Walk(view).Single(c => c.Text == T("ApplyWarn"));
            foreach (var item in new Control[] { view.ApplyButton, view.BackButton, note })
            {
                for (Control c = item; c != view; c = c.Parent!)
                    Check(c.Parent!.ClientRectangle.Contains(c.Bounds), $"{lang} footer {c.GetType().Name} {c.Bounds} in {c.Parent.ClientRectangle}");
            }
            Check(note.Bottom <= view.ApplyButton.Parent!.Top &&
                note.Height >= TextRenderer.MeasureText(note.Text, note.Font, new Size(note.Width - note.Padding.Horizontal, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + note.Padding.Vertical, "full safety text above actions");
        }
        var review = Open();
        Check(!page.Visible && review.Visible && review.ApplyButton.Text == T("StartControl"), "in-window start review");
        Check(Has(review, T("ReviewPort")) && Has(review, T("ReviewRule")) && Has(review, board) && Has(review, gpu),
            "headings separate ports and speed rules");
        Check(Walk(review).All(c => !c.Text.Contains('←') && !c.Text.Contains('→') && !c.Text.Contains("Nuvoton")) &&
            !Has(review, "Fan #3") && Has(review, T("ApplyWarn")), "no arrow notation or unused output");
        var table = Walk(review).OfType<TableLayoutPanel>().Single();
        foreach (var (port, source) in new[] { ("GPU Fan", "GPU Core"), ("Fan #2", "CPU Package") })
        {
            var row = table.GetRow(Walk(review).Single(c => c.Text == port).Parent!);
            Check(Has(table.GetControlFromPosition(1, row)!, T("FollowTemp").Replace("{0}", source)),
                $"temperature in correct row for {port}");
        }
        Save(dialog, lang + "-review");
        CheckFooter(review);
        dialog.Size = dialog.MinimumSize;
        CheckFooter(review);
        Check(review.BackButton.Visible && review.ApplyButton.Visible && review.BackButton.Left >= 0 &&
              review.BackButton.Right < review.ApplyButton.Left, "both review actions fit");
        dialog.Escape();
        Check(accepts == 0 && review.IsDisposed && page.Visible && enabled.Checked && !live.Fans.Enabled,
            "escape retains draft and leaves live control disabled");
        Open().BackButton.PerformClick();
        Check(accepts == 0 && page.Visible && enabled.Checked, "back to editing without accepting");
        Open().ApplyButton.PerformClick();
        Check(accepts == 1 && page.Visible && !live.Fans.Enabled, "one explicit callback without hardware");

        live.Fans.Enabled = true;
        var draft = live.DeepClone();
        draft.ShowTaskbar = !live.ShowTaskbar;
        Check(!FanActions.Changed(live, draft), "unrelated settings do not trigger a fan review");
        draft.Fans.Profiles[0].Channels[1].Name = T("CpuFan");
        using var same = new FanReview(live.Fans, draft.Fans, data);
        Check(Has(same, T("ReviewSame")) && same.ApplyButton.Text == T("ApplyChanges"), "label edit keeps existing rules");
        var channels = draft.Fans.Profiles[0].Channels;
        channels[0].Mode = FanMode.Hardware;
        channels[1].Rules.Add(new FanRule { SensorId = "core" });
        channels[2].Mode = FanMode.Fixed;
        channels[2].FixedPercent = 63;
        draft.Fans.IntervalMs = 1500;
        var stamp = FanActions.Binding(draft.Fans, data)!;
        Check(!stamp.SequenceEqual(FanActions.Binding(draft.Fans, data with
            { Devices = [data.Devices[0], data.Devices[1] with { Maximum = 99 }, data.Devices[2]] })!),
            "changing device limits invalidates reviewed snapshot");
        Check(!stamp.SequenceEqual(FanActions.Binding(draft.Fans, data with
            { Temperatures = [data.Temperatures[0], new("pkg", "New sensor", 60)] })!),
            "changing the sensor invalidates reviewed snapshot");
        Check(stamp.SequenceEqual(FanActions.Binding(draft.Fans, data with
            { Temperatures = [data.Temperatures[0], data.Temperatures[1] with { Value = 52 }] })!),
            "changing temperature readings do not repeat the review");
        using var sample = new FanReview(live.Fans, draft.Fans, data, tray: true);
        using var holder = new Panel { Size = new Size(620, 420) };
        holder.Controls.Add(sample);
        holder.CreateControl();
        Check(Has(sample, T("Fixed") + "  63%") && Has(sample, T("Restore")) && Has(sample, T("Highest")) &&
            Has(sample, T("ReviewChanged")) && !Has(sample, T("ReviewSame")), "fixed, released and multi-sensor channels");
        Save(sample, lang + "-review-changes");
        CheckFooter(sample);
        holder.Size = new Size(470, 300);
        CheckFooter(sample);
        Check(Walk(sample).OfType<Panel>().Any(p => p.AutoScroll && p.VerticalScroll.Visible && !p.HorizontalScroll.Visible),
            "long review scrolls vertically");
        Check(sample.BackButton.Left >= 0 && sample.ApplyButton.Visible, "tray review actions fit");
        SettingsChanger.Merge(live, draft);
        Check(!FanActions.Changed(live, draft), "OK after Apply does not repeat review");
    }
}
