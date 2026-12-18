// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;

namespace FanTemp.src.SystemServices;

// Match only the processor core rail, never the SoC, graphics or memory rails.
internal sealed class CpuVoltage
{
    // Automatic selection follows this order after checking live per-core requests.
    internal enum Source { None, Vid, VrOut, Vcore, Core }
    private readonly List<(Source Kind, ISensor Sensor)> _candidates = [];
    private readonly List<(IHardware Cpu, bool Intel)> _processors = [];

    internal void TrackCpu(IHardware cpu)
    {
        if (cpu.HardwareType != HardwareType.Cpu) return;
        bool intel = cpu.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase);
        if (cpu is GenericCpu { CpuId: [[var id, ..], ..] })
        {
            intel = id.Vendor == Vendor.Intel;
            if (!intel && (id.Vendor != Vendor.AMD || !SupportsAmdCoreVid(id.Family, id.Model))) return;
        }
        _processors.Add((cpu, intel));
    }

    // Later AMD families need different telemetry. The legacy MSR conversion
    // used for "Core #n VID" is not reliable there. Keep SVI2 as a separate source.
    internal static bool SupportsAmdCoreVid(uint family, uint model) =>
        family is 0x17 or 0x18 || (family == 0x19 && model < 0x60);

    private static bool IsCoreVid(ISensor sensor, bool intel)
    {
        ReadOnlySpan<char> name = sensor.Name.AsSpan().Trim();
        // AMD exposes "Core #n VID". Intel uses the same names as its clock
        // channels, with voltage index zero reserved for the unpinned reading.
        if (name.EndsWith(" VID", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
            if (!name.Contains('#')) return false;
        }
        else if (!intel || sensor.Index == 0) return false;
        if (name.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase)) name = name[4..];
        return ComponentProcessor.IsCore(name);
    }

    private float? HighestCoreVid()
    {
        float? highest = null;
        // The library deactivates a core on read failure without clearing its
        // old value. Only the currently active array represents this sample.
        foreach (var (cpu, intel) in _processors)
            foreach (var sensor in cpu.Sensors)
                if (sensor.SensorType == SensorType.Voltage && IsCoreVid(sensor, intel) &&
                    sensor.Value is float volts and >= 0.1f && volts <= (intel ? 2f : 1.55f) &&
                    (highest == null || volts > highest))
                    highest = volts;
        return highest;
    }

    internal void Add(HardwareType hardware, string device, ISensor sensor)
    {
        bool cpu = hardware == HardwareType.Cpu;
        if (!cpu && hardware is not (HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController))
            return;

        var kind = sensor.Name.Trim().ToUpperInvariant() switch
        {
            "CPU VR VOUT" or "VR VOUT (CPU)" or "IA VR VOUT" or "CPU VOUT" => Source.VrOut,
            "VR VOUT" when cpu => Source.VrOut,
            "VCORE" or "CPU VCORE" or "CPU VCORE VOLTAGE" or "VCORE CPU" => Source.Vcore,
            "CPU CORE" or "CPU CORE VOLTAGE" when !cpu => Source.Vcore,
            // IntelCpu exposes IA32_PERF_STATUS VID under the name "CPU Core".
            "CPU CORE" or "CPU CORE VOLTAGE" when device.Contains("Intel", StringComparison.OrdinalIgnoreCase) => Source.Vid,
            "CPU CORE" or "CPU CORE VOLTAGE" or "CPU VDDCR_VDD" => Source.Core,
            "CORE (SVI2 TFN)" when cpu => Source.Core,
            "CPU CORES" when cpu => Source.Vid, // Amd10Cpu reports the highest COFVID_STATUS request.
            "CPU VID" or "CPU CORE VID" => Source.Vid,
            "VID" or "CORE VID" when cpu => Source.Vid,
            _ => Source.None
        };
        if (kind != Source.None) _candidates.Add((kind, sensor));
    }

    internal (Source Kind, float? Value) Read(string? preference = null)
    {
        Source selected = preference switch
        {
            "VID" => Source.Vid,
            "VOUT" => Source.VrOut,
            "Vcore" => Source.Vcore,
            "Core" => Source.Core,
            _ => Source.None
        };
        if ((selected is Source.None or Source.Vid) && HighestCoreVid() is float vid)
            return (Source.Vid, vid);

        Source best = Source.None;
        float? value = null;
        foreach (var (kind, sensor) in _candidates)
        {
            if (selected != Source.None && selected != kind) continue;
            if (best != Source.None && best <= kind) continue;
            if (sensor.Value is not float v || !float.IsFinite(v) || v <= 0) continue;
            if (kind == Source.Vid && (v is < 0.1f or > 2f)) continue;
            (best, value) = (kind, v);
        }
        return (selected == Source.None ? best : selected, value);
    }
}
