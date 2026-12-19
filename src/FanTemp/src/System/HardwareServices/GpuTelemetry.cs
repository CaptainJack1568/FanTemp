// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;

namespace FanTemp.src.SystemServices;

// Cache candidates only for the selected adapter. Their live values may change without a remap.
internal sealed class GpuTelemetry : IDisposable
{
    private readonly ISensor[] _power;
    private readonly ISensor[] _clocks;
    private readonly ISensor[] _engines;
    private readonly (ISensor? Used, ISensor? Total) _local, _dedicated, _shared;
    private readonly ISensor[] _voltage;
    private NvidiaPowerSamples? _samples;
    private float? _sampleWatts;
    private WindowsGpuEngines? _windowsEngines;
    private float? _processLoad;
    internal bool Sleeping { get; private set; }

    internal void RefreshEngines(IHardware gpu, bool monitorLoad, bool sleeping)
    {
        Sleeping = sleeping;
        _sampleWatts = null;
        if (monitorLoad)
            _processLoad = (_windowsEngines ??= new WindowsGpuEngines((gpu as GenericGpu)?.DeviceId)).Read();
        else
        {
            _processLoad = null;
            _windowsEngines?.Dispose();
            _windowsEngines = null;
        }
    }

    internal GpuTelemetry(ISensor[] sensors, IHardware? gpu = null)
    {
        // Driver clocks are in MHz. A memory or shader clock is a different measurement.
        _clocks = sensors.Where(s => s.SensorType == SensorType.Clock &&
            s.Name is "GPU Core" or "GPU Graphics" or "GPU Core Clock" or "Graphics Clock")
            .OrderBy(s => s.Name != "GPU Core").ToArray();
        _engines = sensors.Where(s => s.SensorType == SensorType.Load &&
            (s.Name is "GPU Core" or "GPU Render/Compute" or "GPU Media" or "GPU Video Engine" ||
             s.Name.StartsWith("D3D ", StringComparison.OrdinalIgnoreCase))).ToArray();

        ISensor? Memory(string name) =>
            sensors.FirstOrDefault(s => s.SensorType == SensorType.SmallData && s.Name == name);
        _local = (Memory("GPU Memory Used"), Memory("GPU Memory Total"));
        // WDDM reports residency. Some drivers expose the physical VRAM capacity only via the vendor API.
        _dedicated = (Memory("D3D Dedicated Memory Used"), Memory("D3D Dedicated Memory Total") ?? _local.Total);
        _shared = (Memory("D3D Shared Memory Used"), Memory("D3D Shared Memory Total"));

        // NVIDIA also exposes "GPU Board Power" and "GPU Power" as percentages (Load).
        // AMD's "GPU PPT" is a current power reading. Never accept a limit or the SoC rail.
        // An APU's package can include the CPU. Unknown AMD adapters get graphics-only watts.
        bool amd = gpu?.HardwareType == HardwareType.GpuAmd;
        bool graphicsOnly = amd && (HardwareRules.GetHwPriority(gpu!) != 0 ||
            gpu!.Name.Contains("RX Vega", StringComparison.OrdinalIgnoreCase));
        bool unverified = amd && UnverifiedAmdPower((gpu as GenericGpu)?.DeviceId);
        _power = sensors.Where(s => s.SensorType == SensorType.Power && !unverified &&
                (!graphicsOnly || s.Name == "GPU Core"))
            .Select(s => (Sensor: s, Rank: s.Name switch
            {
                "GPU Total" or "GPU Board Power" => 1,
                "GPU Package" or "GPU Power" => 2,
                "GPU PPT" => 3,
                "GPU Core" => 4,
                _ => 0
            }))
            .Where(x => x.Rank != 0).OrderBy(x => x.Rank).Select(x => x.Sensor).ToArray();
        _voltage = sensors.Where(s => s.SensorType == SensorType.Voltage &&
            s.Name is "GPU Core Voltage" or "GPU Core").ToArray();
    }

    // The graphics power domain on Granite Ridge and Raphael is not independently verified.
    internal static bool UnverifiedAmdPower(string? deviceId) =>
        deviceId?.Split('\0')[0].Split('&').Any(id =>
            id.Equals("DEV_13C0", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("DEV_164E", StringComparison.OrdinalIgnoreCase)) == true;

    internal float? Clock => Sleeping ? null : ReadPositive(_clocks, 10000f);

    // Windows engines can overlap. Report the busiest engine or higher vendor core activity.
    internal float? Load
    {
        get
        {
            if (Sleeping) return _processLoad;
            float? busy = _processLoad;
            foreach (var engine in _engines)
                if (engine.Value is float value and >= 0 and <= 100 && (busy == null || value > busy))
                    busy = value;
            return busy;
        }
    }

    internal (float? Percent, float TotalGB) ReadMemory(bool shared)
    {
        if (Sleeping) return (null, 0f);
        static (float? Percent, float TotalGB)? Pair((ISensor? Used, ISensor? Total) pair)
        {
            // LHM SmallData reports MiB. Never mix allocations from different memory pools.
            if (pair.Total?.Value is not float total || !float.IsFinite(total) || total <= 0 ||
                pair.Used?.Value is not float used || !(used >= 0 && used <= total)) return null;
            return (used / total * 100f, total / 1024f);
        }
        // AMD's "GPU Memory" load is memory activity, not allocated capacity.
        return Pair(shared ? _shared : _dedicated) ?? Pair(_local) ?? (null, 0f);
    }

    // A zero power report cannot distinguish idle from an unsupported reading.
    internal float? Power => PowerReading().Watts;
    internal string? PowerSource => PowerReading().Source;

    private (float? Watts, string? Source) PowerReading()
    {
        if (Sleeping) return default;
        if (_sampleWatts.HasValue) return (_sampleWatts, "GPU Board Power");
        foreach (var sensor in _power)
            if (sensor.Value is float value and > 0 and <= 1200) return (value, sensor.Name);
        return default;
    }

    internal (float? Clock, float? Power) ReadNvidiaLimits(GenericGpu gpu) =>
        (_samples ??= new NvidiaPowerSamples(gpu.Name, gpu.DeviceId)).ReadLimits();

    internal float? Voltage => Sleeping ? null : ReadPositive(_voltage, 3f);

    internal void RefreshPower(IHardware gpu)
    {
        _sampleWatts = null;
        if (!Sleeping && gpu.HardwareType == HardwareType.GpuNvidia &&
            !_power.Any(s => s.Name != "GPU Core" && s.Value is > 0 and <= 1200))
            _sampleWatts = (_samples ??= new NvidiaPowerSamples(gpu.Name, (gpu as GenericGpu)?.DeviceId)).ReadWatts();
    }

    public void Dispose()
    {
        _windowsEngines?.Dispose();
        _samples?.Dispose();
    }

    private static float? ReadPositive(ISensor[] sensors, float max)
    {
        foreach (var sensor in sensors)
            if (sensor.Value is float value && value > 0 && value <= max) return value;
        return null;
    }
}
