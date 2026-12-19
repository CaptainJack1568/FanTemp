// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices;

// A tachometer is a display hint only. Never use it to approve or select an output.
internal sealed record FanSpeed(string Name, int? Rpm, string? ControlId, bool OnBoard, int? ControlPercent = null)
{
    internal static int? ToRpm(float? value) =>
        value is >= 0 and < int.MaxValue and not 65535f ? (int)MathF.Round(value.Value) : null;
}

// One display sample. All reads happen under the existing hardware lock.
internal sealed class FanReadings
{
    internal Core.CalibrationReadings? Limits { get; set; }
    internal List<FanSpeed> Channels { get; } = [];
    internal sealed record Source(string Name, string Value, int? Rpm, string? Role);
    internal List<Source> Sources { get; } = [];

    // A board may return zero or no RPM during its first update. Reuse the current
    // sample until one unassigned header spins, then retain that binding even at zero.
    internal void ResolveCpuFan(List<FanMapper.Input> inputs, Dictionary<string, ISensor> map, string? preference)
    {
        if (map.ContainsKey("CPU.Fan") || !string.IsNullOrEmpty(preference)) return;
        var pump = map.GetValueOrDefault("CPU.Pump");
        var chassis = map.GetValueOrDefault("CASE.Fan");
        ISensor? candidate = null;
        foreach (var input in inputs)
        {
            if (!input.GenericHeader || input.Sensor == pump || input.Sensor == chassis || Capture(input.Sensor) is not > 0)
                continue;
            if (candidate != null) return;
            candidate = input.Sensor;
        }
        if (candidate != null) map["CPU.Fan"] = candidate;
    }

    internal void AddInputs(IEnumerable<FanMapper.Input> inputs, Dictionary<string, ISensor> map)
    {
        foreach (var input in inputs)
        {
            var sensor = input.Sensor;
            string? role = sensor == map.GetValueOrDefault("CPU.Fan") ? "CPU.Fan" :
                sensor == map.GetValueOrDefault("CPU.Pump") ? "CPU.Pump" :
                sensor == map.GetValueOrDefault("CASE.Fan") ? "CASE.Fan" : null;
            Sources.Add(new(sensor.Name, input.Value, Capture(sensor), role));
        }
    }
    private readonly Dictionary<ISensor, int?> _rpm = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int?> _roles = new();

    internal static bool IsFan(string key) => key is "CPU.Fan" or "CPU.Pump" or "CASE.Fan" or "GPU.Fan";
    internal int? Get(string key) => _roles.GetValueOrDefault(key);
    internal int? Get(ISensor sensor) => _rpm.GetValueOrDefault(sensor);

    private int? Capture(ISensor sensor)
    {
        if (!_rpm.TryGetValue(sensor, out int? value))
            _rpm[sensor] = value = FanSpeed.ToRpm(sensor.Value);
        return value;
    }

    internal void Bind(string key, ISensor? sensor)
    {
        if (sensor?.SensorType == SensorType.Fan) _roles[key] = Capture(sensor);
    }

    internal void Collect(IHardware hardware)
    {
        bool board = hardware.HardwareType is HardwareType.Motherboard or HardwareType.SuperIO;
        var groups = hardware.Sensors.Where(s => s.SensorType is SensorType.Fan or SensorType.Control)
            .GroupBy(s => s.Name, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var fans = group.Where(s => s.SensorType == SensorType.Fan).ToArray();
            var outputs = group.Where(s => s.SensorType == SensorType.Control).ToArray();
            string name = $"{hardware.Name} · {group.Key}";
            bool paired = fans.Length == 1 && outputs.Length == 1;
            if (!paired)
                foreach (var fan in fans) Channels.Add(new(name, Capture(fan), null, board));

            // Duty and tachometer data are independent. A readable duty does not
            // establish a sensor pairing and never grants permission to control.
            foreach (var output in outputs)
            {
                int? percent = output.Value is float value and >= 0 and <= 100 ? (int)MathF.Round(value) : null;
                if (!paired && percent == null) continue;
                Channels.Add(new(name, paired ? Capture(fans[0]) : null,
                    "LHM/Control" + output.Identifier, board, percent));
            }
        }
        foreach (var child in hardware.SubHardware) Collect(child);
    }
}
