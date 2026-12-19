// SPDX-License-Identifier: GPL-3.0-only
namespace FanTemp.src.Core;

// A hardware sample describes capabilities, never observed peaks or control targets.
internal sealed record CalibrationReadings(
    string Cpu = "", float? CpuPower = null, float? CpuClock = null,
    string GpuId = "", string GpuName = "", float? GpuPower = null, float? GpuClock = null,
    float? GpuFan = null, string CpuFan = "", string Pump = "", string CaseFan = "")
{
    internal static readonly CalibrationReadings Empty = new();

    internal bool MatchesGpu(string? preferred) =>
        GpuId.Length > 0 && (string.IsNullOrEmpty(preferred) ||
        string.Equals(GpuId, preferred, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(GpuName, preferred, StringComparison.OrdinalIgnoreCase));
}

internal enum CalibrationSource { Default, Auto, Manual }

internal sealed record HardwareCalibration(string Key, string Unit, float Default, int Maximum)
{
    internal static readonly HardwareCalibration[] Items =
    [
        new("CPU.Power", "W",     65,  2000),
        new("CPU.Clock", "MHz", 4200, 12000),
        new("GPU.Power", "W",    100,  2000),
        new("GPU.Clock", "MHz", 1800, 10000),
        new("CPU.Fan",   "RPM", 4000, 20000),
        new("CPU.Pump",  "RPM", 5000, 30000),
        new("GPU.Fan",   "RPM", 3500, 20000),
        new("CASE.Fan",  "RPM", 3000, 20000)
    ];

    private static readonly Dictionary<string, HardwareCalibration> ByKey = Items.ToDictionary(i => i.Key);
    internal static HardwareCalibration? Find(string key) => string.IsNullOrEmpty(key) ? null : ByKey.GetValueOrDefault(key);
    internal bool Valid(float value) => value > 0 && value <= Maximum;

    // Separately remember different adapters, fan ports and processor clock groups.
    // A selection made in the draft may not have reached the monitor yet.
    private string StorageKey(Settings settings, CalibrationReadings hw)
    {
        string device = Key switch
        {
            "CPU.Power" => hw.Cpu,
            "CPU.Clock" => string.IsNullOrEmpty(settings.PreferredCpuClock) ? hw.Cpu
                : $"{hw.Cpu}/{settings.PreferredCpuClock}",
            "CPU.Fan" => Choose(settings.PreferredCpuFan, hw.CpuFan),
            "CPU.Pump" => Choose(settings.PreferredCpuPump, hw.Pump),
            "CASE.Fan" => Choose(settings.PreferredCaseFan, hw.CaseFan),
            _ => hw.MatchesGpu(settings.PreferredGpu) ? $"{hw.GpuId}/{hw.GpuName}" : settings.PreferredGpu ?? ""
        };
        return device.Length == 0 ? Key : $"{Key}|{device}";

        static string Choose(string? selected, string resolved) => string.IsNullOrEmpty(selected) ? resolved : selected;
    }

    internal (float Value, CalibrationSource Source) Resolve(Settings settings)
    {
        var hw = settings.DetectedLimits;
        var manual = settings.ManualCalibration;
        if (manual.Count != 0 && manual.TryGetValue(StorageKey(settings, hw), out float value) && Valid(value))
            return (value, CalibrationSource.Manual);

        return Automatic(settings);
    }

    internal (float Value, CalibrationSource Source) Automatic(Settings settings)
    {
        var hw = settings.DetectedLimits;
        float? reported = Key switch
        {
            "CPU.Power" => hw.CpuPower,
            "CPU.Clock" when string.IsNullOrEmpty(settings.PreferredCpuClock) => hw.CpuClock,
            "GPU.Power" when hw.MatchesGpu(settings.PreferredGpu) => hw.GpuPower,
            "GPU.Clock" when hw.MatchesGpu(settings.PreferredGpu) => hw.GpuClock,
            "GPU.Fan" when hw.MatchesGpu(settings.PreferredGpu) => hw.GpuFan,
            _ => null
        };
        return reported is float limit && limit >= 1 && Valid(limit)
            ? (MathF.Round(limit, 2), CalibrationSource.Auto) : (Default, CalibrationSource.Default);
    }

    internal void SetManual(Settings draft, float? value)
    {
        var key = StorageKey(draft, draft.DetectedLimits);
        if (value == null) draft.ManualCalibration.Remove(key);
        else if (Valid(value.Value)) draft.ManualCalibration[key] = value.Value;
    }

    // Bind previously unassigned values once when the first device becomes available.
    // Replace the map as a whole so display readers never observe an in-place edit.
    internal static void Accept(Settings settings, CalibrationReadings readings)
    {
        if (settings.DetectedLimits == readings) return;
        Dictionary<string, float>? updated = null;
        if (settings.ManualCalibration.Count != 0)
        {
            foreach (var item in Items)
            {
                string unbound = item.StorageKey(settings, CalibrationReadings.Empty);
                if (!settings.ManualCalibration.TryGetValue(unbound, out float value)) continue;
                string bound = item.StorageKey(settings, readings);
                if (unbound == bound) continue;
                updated ??= new(settings.ManualCalibration);
                updated.Remove(unbound);
                updated[bound] = value;
            }
        }
        if (updated != null) settings.ManualCalibration = updated;
        settings.DetectedLimits = readings;
    }
}
