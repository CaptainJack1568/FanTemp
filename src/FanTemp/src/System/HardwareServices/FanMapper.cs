using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices;

// Display roles only. A speed sensor never determines where control is written.
internal static class FanMapper
{
    internal sealed record Input(string Value, ISensor Sensor, bool GenericHeader);

    private static bool IsGenericHeader(IHardware hw, string name)
    {
        if (hw.HardwareType is not (HardwareType.Motherboard or HardwareType.SuperIO)) return false;
        if (!name.StartsWith("Fan", StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = name.AsSpan(3).Trim();
        return suffix.IsEmpty || uint.TryParse(suffix.TrimStart('#'), out _);
    }

    internal static List<Input> ScanAndMapFans(IComputer computer, Settings cfg, Dictionary<string, ISensor> map,
        ISensor? previousCpu = null)
    {
        var fans = new List<Input>();
        void Collect(IHardware hardware)
        {
            if (HardwareScanner.IsGpuHardware(hardware) ||
                hardware.HardwareType is HardwareType.Cpu or HardwareType.Storage or HardwareType.Memory or HardwareType.Network)
                return;
            foreach (var sensor in hardware.Sensors)
                if (sensor.SensorType == SensorType.Fan)
                    fans.Add(new(HardwareScanner.GenerateSmartName(sensor, hardware, computer), sensor,
                        IsGenericHeader(hardware, sensor.Name)));
            foreach (var child in hardware.SubHardware) Collect(child);
        }
        foreach (var hardware in computer.Hardware) Collect(hardware);

        // For repeated names on one board, expose distinct sensor IDs instead of guessing.
        foreach (var group in fans.GroupBy(f => f.Value).Where(g => g.Count() > 1).ToArray())
            foreach (var fan in group)
            {
                int index = fans.IndexOf(fan);
                fans[index] = fan with { Value = $"{fan.Value} · {fan.Sensor.Identifier}" };
            }

        // Keep a manually selected header even if its fan has stopped.
        var used = new HashSet<ISensor>(ReferenceEqualityComparer.Instance);
        void Select(string key, string preference)
        {
            if (string.IsNullOrEmpty(preference)) return;
            var matches = fans.Where(f => f.Value == preference).Take(2).ToArray();
            if (matches.Length != 1) return;
            map[key] = matches[0].Sensor;
            used.Add(matches[0].Sensor);
        }
        Select("CPU.Fan", cfg.PreferredCpuFan);
        Select("CPU.Pump", cfg.PreferredCpuPump);
        Select("CASE.Fan", cfg.PreferredCaseFan);

        static bool Pump(string name) => SensorMap.Has(name, "pump") || name.Equals("AIO", StringComparison.OrdinalIgnoreCase);
        static bool Chassis(string name) => SensorMap.Has(name, "rear") || SensorMap.Has(name, "chassis") ||
            SensorMap.Has(name, "sys") || SensorMap.Has(name, "case") || SensorMap.Has(name, "cha_fan");
        void Auto(string key, string preference, Func<string, bool> match)
        {
            if (!string.IsNullOrEmpty(preference)) return;
            var sensor = fans.FirstOrDefault(f => !used.Contains(f.Sensor) && match(f.Sensor.Name))?.Sensor;
            if (sensor == null) return;
            map[key] = sensor;
            used.Add(sensor);
        }
        Auto("CPU.Pump", cfg.PreferredCpuPump, Pump);
        Auto("CPU.Fan", cfg.PreferredCpuFan, n => SensorMap.Has(n, "cpu") && !Pump(n));
        Auto("CASE.Fan", cfg.PreferredCaseFan, Chassis);

        // An unrelated remap (e.g. a newly available GPU sensor) must not switch a stopped fan.
        if (previousCpu != null && string.IsNullOrEmpty(cfg.PreferredCpuFan) && !map.ContainsKey("CPU.Fan") &&
            !used.Contains(previousCpu) && fans.Any(f => f.GenericHeader && ReferenceEquals(f.Sensor, previousCpu)))
            map["CPU.Fan"] = previousCpu;
        return fans;
    }
}
