// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices;

internal static class SensorTemperature
{
    internal const string MaxCore = "CPU.MaxCore";

    // Keep the original Celsius value, including zero. Fan safety checks run separately.
    internal static float? Read(ISensor? sensor) =>
        sensor?.SensorType == SensorType.Temperature && sensor.Value is float t && float.IsFinite(t) ? t : null;

    // Only the initial choice of an unnamed header uses a narrower temperature range.
    internal static float? BoardReading(ISensor? sensor) =>
        Read(sensor) is float value and > 0 and <= 125 ? value : null;

    // Distances and trip points are reported as Temperature too, but aren't measurements.
    internal static bool IsMeasurement(ISensor sensor) =>
        sensor.SensorType == SensorType.Temperature &&
        !sensor.Name.Contains("distance", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("tjmax", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("critical", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("warning", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("limit", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("threshold", StringComparison.OrdinalIgnoreCase) &&
        !sensor.Name.Contains("trip point", StringComparison.OrdinalIgnoreCase);

    private static bool IsCoreMaximum(string name) =>
        name.Equals("Core Max", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("CPU Core Max", StringComparison.OrdinalIgnoreCase);

    // The LHM sensor identifier includes the parent device path. Never find a similar
    // label on another device when the original sensor disappears.
    internal static ISensor[] Select(IHardware? device, string preference)
    {
        if (device == null || string.IsNullOrEmpty(preference)) return [];
        if (preference == MaxCore && device.HardwareType == HardwareType.Cpu)
            return device.Sensors.Where(s => IsMeasurement(s) && CpuRank(s.Name) == 4).ToArray();
        foreach (var sensor in device.Sensors)
            if (IsMeasurement(sensor) && sensor.Identifier.ToString() == preference) return [sensor];
        return [];
    }

    internal static float? Selected(ISensor[] selected)
    {
        float? maximum = null;
        foreach (var sensor in selected)
            if (Read(sensor) is float value and > 0 and <= 200 && (maximum == null || value > maximum))
                maximum = value;
        return maximum;
    }

    internal static string Label(string name, float? temp) =>
        temp.HasValue ? $"{name} · {temp.Value:0} °C" : $"{name} · --";

    // Snapshot names and existing readings only. Opening a selector must not wake a disk.
    internal static List<(string Value, string Label)> Options(IHardware? device)
    {
        var options = new List<(string Value, string Label)>();
        if (device == null) return options;
        bool cpu = device.HardwareType == HardwareType.Cpu;
        if (cpu && Select(device, MaxCore) is { Length: > 0 } cores)
            options.Add((MaxCore, Label("Core Max", Selected(cores))));

        var sensors = device.Sensors.Where(s => IsMeasurement(s) && (!cpu || !IsCoreMaximum(s.Name)));
        foreach (var group in sensors.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var sensor in group)
            {
                string label = group.Count() == 1 ? sensor.Name : $"{sensor.Name} #{sensor.Index}";
                options.Add((sensor.Identifier.ToString(), Label(label, Selected([sensor]))));
            }
        }
        return options;
    }

    internal static int CpuRank(string name)
    {
        string label = name.Trim().ToUpperInvariant();
        if (label.StartsWith("CPU ", StringComparison.Ordinal)) label = label[4..];
        return label switch
        {
            "PACKAGE" or "CORE (TCTL/TDIE)" or "TCTL/TDIE" => 1,
            "CORE (TDIE)" or "TDIE" => 2,
            "CORE (TCTL)" or "TCTL" => 3,
            "CORE" or "CORES" or "CORE MAX" => 4,
            _ when Numbered(label, "CORE #") || Numbered(label, "P-CORE #") || Numbered(label, "E-CORE #") => 4,
            _ => 0
        };
    }

    internal static float? Cpu(List<(ISensor Sensor, int Rank)> candidates)
    {
        float? result = null;
        int best = int.MaxValue;
        foreach (var (sensor, rank) in candidates)
        {
            if (rank > best || Read(sensor) is not float value || value is <= 0 or > 200) continue;
            if (rank < best || value > result) result = value;
            best = rank;
        }
        return result;
    }

    internal static string? GpuKey(string name) => name.Trim().ToUpperInvariant() switch
    {
        "GPU CORE" => "GPU.Temp",
        "GPU HOT SPOT" => "GPU.Temp.HotSpot",
        _ => null
    };

    internal static float? Gpu(Dictionary<string, ISensor> sensors, bool alert = false)
    {
        if (Read(sensors.GetValueOrDefault("GPU.Temp")) is float core and > 0 and <= 200) return core;
        if (!alert) return null;
        return Read(sensors.GetValueOrDefault("GPU.Temp.HotSpot")) is float hot and > 0 and <= 200 ? hot : null;
    }

    // Select a stable board channel, never the hottest unrelated VRM, DIMM or CPU sensor.
    internal static ISensor? Board(IEnumerable<ISensor> candidates)
    {
        ISensor? result = null;
        int best = int.MaxValue;
        foreach (var sensor in candidates)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            string name = sensor.Name.Trim().ToUpperInvariant();
            int rank = name switch
            {
                "SYSTEM" or "SYSTIN" => 1,
                "MOTHERBOARD" or "MAINBOARD" => 2,
                _ when Numbered(name, "SYSTEM #") || Numbered(name, "SYSTEM ") => 3,
                "CHIPSET" or "PCH" or "PCH CHIP" or "PCH CORE" or "PCHCORE" => 4,
                _ when name == "TEMPERATURE" || Numbered(name, "TEMPERATURE #") =>
                    Read(sensor) switch { >= 15 and <= 68 => 5, > 0 and < 95 => 6, _ => 0 },
                _ => 0
            };
            if (rank == 0 || rank >= best) continue;
            result = sensor;
            best = rank;
        }
        return result;
    }

    private static bool Numbered(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan(prefix.Length), out _);
}
