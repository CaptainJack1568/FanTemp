// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Cryptography;
using System.Text.Json;
using FanTemp.FanControl;
using FanTemp.src.SystemServices;
using FanTemp.src.UI;

namespace FanTemp.src.Core.Actions;

internal static class FanActions
{
    public static readonly string[] ModeNames = ["Normal", "Quiet", "Performance", "Game"];
    private static System.Windows.Forms.Timer? _observer;
    private static long _restoreUntil;
    private static string? _lastError;
    private static string T(string name) => LanguageManager.T("Fan." + name);
    private static FanRuntime? Runtime => HardwareMonitor.Instance?.Fans;

    public static bool Changed(Settings live, Settings draft) =>
        !JsonSerializer.SerializeToUtf8Bytes(live.Fans).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(draft.Fans));

    // Bind only an explicitly confirmed plan. No serial numbers or machine identifiers
    // are exported. The DPAPI token is local to the Windows user, never to the app path.
    internal static byte[]? Binding(FanSettings plan, FanSnapshot snapshot)
    {
        if (!plan.IsValid() || !plan.Enabled) return null;
        var targets = new List<object>();
        foreach (var channel in plan.Profiles[plan.Mode].Channels)
        {
            if (channel.Mode == FanMode.Hardware) continue;
            var device = snapshot.Devices.FirstOrDefault(d => d.Id == channel.Id);
            if (device == null) return null;
            targets.Add(new { device.Id, device.Name, device.Minimum, device.Maximum });
            bool Allowed(int p) => p >= device.Minimum && p <= device.Maximum;
            if (channel.Mode == FanMode.Fixed)
            {
                if (!Allowed(channel.FixedPercent)) return null;
                continue;
            }
            foreach (var rule in channel.Rules)
            {
                var source = snapshot.Temperatures.FirstOrDefault(t => t.Id == rule.SensorId);
                if (source == null || rule.Values.Any(p => !Allowed(p))) return null;
                targets.Add(new { source.Id, source.Name });
            }
        }
        return targets.Count == 0 ? null : SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { plan, targets }));
    }

    internal static bool Confirm(IWin32Window owner, Settings draft, Func<FanSnapshot, byte[], bool> review)
    {
        var settings = draft.Fans;
        if (!settings.IsValid()) return Warn(owner, "Invalid");
        if (!settings.Enabled) { draft.FanBinding = ""; return true; }
        if (Runtime == null) return Warn(owner, "NoDevice");
        var snapshot = Runtime.Snapshot;
        var hash = Binding(settings, snapshot);
        if (hash == null) return Warn(owner, "Invalid");
        if (!review(snapshot, hash)) return false;
        try
        {
            draft.FanBinding = Convert.ToBase64String(ProtectedData.Protect(hash, null, DataProtectionScope.CurrentUser));
            return true;
        }
        catch (CryptographicException) { return Warn(owner, "Error"); }
    }

    private static bool Warn(IWin32Window owner, string key)
    {
        MessageBox.Show(owner, T(key), T("Title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private static bool Bound(Settings cfg, FanSnapshot snapshot)
    {
        if (Runtime == null || string.IsNullOrEmpty(cfg.FanBinding)) return false;
        var expected = Binding(cfg.Fans, snapshot);
        if (expected == null) return false;
        try
        {
            var saved = ProtectedData.Unprotect(Convert.FromBase64String(cfg.FanBinding), null, DataProtectionScope.CurrentUser);
            return CryptographicOperations.FixedTimeEquals(expected, saved);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    public static void Start(MainForm form, Settings cfg)
    {
        if (cfg.Fans.Enabled) _restoreUntil = Environment.TickCount64 + 20000;
        _observer = new System.Windows.Forms.Timer { Interval = 1000 };
        _observer.Tick += (_, _) =>
        {
            if (Runtime == null) return;
            var snapshot = Runtime.Snapshot;
            if (_restoreUntil != 0)
            {
                if (!cfg.Fans.Enabled) _restoreUntil = 0;
                else if (snapshot.Devices.Count == 0 && Environment.TickCount64 < _restoreUntil) return;
                else Apply(cfg);
                return;
            }
            if (snapshot.Error == null) { _lastError = null; return; }
            if (cfg.Fans.Enabled)
            {
                cfg.Fans.Enabled = false;
                cfg.FanBinding = "";
                cfg.Save();
            }
            if (_lastError != snapshot.Error)
                form.ShowNotification(T("Title"), LanguageManager.T(snapshot.Error), ToolTipIcon.Warning);
            _lastError = snapshot.Error;
        };
        _observer.Start();
    }

    public static void Apply(Settings cfg)
    {
        _restoreUntil = 0;
        if (!cfg.Fans.Enabled) { Runtime?.Stop(); return; }
        var runtime = Runtime;
        var approved = runtime?.Snapshot;
        if (approved != null && Bound(cfg, approved)) runtime!.Apply(cfg.Fans, approved);
        else
        {
            Stop(cfg);
            if (Application.OpenForms.OfType<MainForm>().FirstOrDefault() is { } main) Warn(main, "ThisPC");
        }
    }

    public static void Close()
    {
        _observer?.Dispose();
        _observer = null;
        _restoreUntil = 0;
        Runtime?.Stop();
    }

    private static void Stop(Settings cfg)
    {
        _restoreUntil = 0;
        Runtime?.Stop();
        cfg.Fans.Enabled = false;
        cfg.FanBinding = "";
        if (!cfg.TrySave() && Application.OpenForms.OfType<MainForm>().FirstOrDefault() is { } form)
            Warn(form, "FailureSave");
    }

    public static ToolStripMenuItem CreateMenu(MainForm form, Settings cfg, UIController? ui)
    {
        var root = new ToolStripMenuItem(T("Title"));
        var stop = root.DropDownItems.Add(T("Stop"), null, (_, _) => Stop(cfg));
        root.DropDownItems.Add(T("Settings") + "…", null, (_, _) =>
        {
            if (Application.OpenForms.OfType<SettingsForm>().FirstOrDefault() is { } current)
            {
                current.SwitchPage("Fans");
                current.Activate();
                return;
            }
            using var dialog = new SettingsForm(cfg, ui!, form);
            dialog.SwitchPage("Fans");
            dialog.ShowDialog(form);
        });
        root.DropDownItems.Add(new ToolStripSeparator());
        var items = new List<ToolStripMenuItem>();
        for (int i = 0; i < ModeNames.Length; i++)
        {
            int mode = i;
            var item = new ToolStripMenuItem(T(ModeNames[i]));
            item.Click += (_, _) =>
            {
                var next = cfg.DeepClone();
                next.Fans.Mode = mode;
                next.Fans.Enabled = true;
                if (!Confirm(form, next, (snapshot, _) => FanReview.ShowTray(form, cfg.Fans, next.Fans, snapshot))) return;
                if (!next.TrySave()) { Warn(form, "FailureSave"); return; }
                cfg.Fans = next.Fans;
                cfg.FanBinding = next.FanBinding;
                Apply(cfg);
            };
            root.DropDownItems.Add(item);
            items.Add(item);
        }
        root.DropDownOpening += (_, _) =>
        {
            stop.Enabled = cfg.Fans.Enabled || Runtime?.IsTesting == true;
            for (int i = 0; i < items.Count; i++)
            {
                items[i].Checked = cfg.Fans.Enabled && cfg.Fans.Mode == i;
                items[i].Enabled = !(items[i].Checked && Runtime?.IsRunning == true)
                    && cfg.Fans.Profiles[i].Channels.Any(c => c.Mode != FanMode.Hardware)
                    && !Application.OpenForms.OfType<SettingsForm>().Any();
            }
        };
        return root;
    }
}
