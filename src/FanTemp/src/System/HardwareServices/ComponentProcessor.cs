using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;

namespace FanTemp.src.SystemServices;

// Cache sensor references only. Values can change or disappear between samples.
public class ComponentProcessor(IComputer computer)
{
    private readonly List<ISensor> _loads = [];
    private readonly List<ISensor> _clocks = [];
    private readonly List<(ISensor Sensor, int Rank)> _temperatures = [];
    private ISensor? _totalLoad, _averageClock, _packagePower, _coresPower;
    private bool _mapped;
    internal bool UsingCorePowerOnly { get; private set; }

    public void ClearCache()
    {
        _mapped = false;
        UsingCorePowerOnly = false;
        _loads.Clear();
        _clocks.Clear();
        _temperatures.Clear();
        _totalLoad = _averageClock = _packagePower = _coresPower = null;
    }

    internal static bool IsCore(ReadOnlySpan<char> name)
    {
        if (name.Equals("Core", StringComparison.OrdinalIgnoreCase)) return true;
        int hash = name.IndexOf('#');
        return hash > 0 && (name[..hash].Equals("Core ", StringComparison.OrdinalIgnoreCase) ||
            name[..hash].Equals("P-Core ", StringComparison.OrdinalIgnoreCase) ||
            name[..hash].Equals("E-Core ", StringComparison.OrdinalIgnoreCase)) &&
            uint.TryParse(name[(hash + 1)..], out _);
    }

    private void MapCpu()
    {
        if (_mapped) return;
        var cpu = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        if (cpu == null) return;

        foreach (var sensor in cpu.Sensors)
        {
            string name = sensor.Name.Trim().ToUpperInvariant();
            if (name.StartsWith("CPU ", StringComparison.Ordinal)) name = name[4..];
            switch (sensor.SensorType)
            {
                case SensorType.Load:
                    if (name == "TOTAL") _totalLoad = sensor;
                    int thread = name.IndexOf(" THREAD #", StringComparison.Ordinal);
                    if (thread > 0 && uint.TryParse(name.AsSpan(thread + 9), out _)) name = name[..thread];
                    if (IsCore(name)) _loads.Add(sensor);
                    break;
                case SensorType.Clock:
                    // AMD reports separate nominal, effective and aggregate clocks.
                    if (IsCore(name)) _clocks.Add(sensor);
                    else if (name == "CORES (AVERAGE)") _averageClock = sensor;
                    break;
                case SensorType.Power:
                    if (name == "PACKAGE") _packagePower = sensor;
                    else if (name == "CORES") _coresPower = sensor;
                    break;
                case SensorType.Temperature:
                    int rank = SensorTemperature.CpuRank(name);
                    if (rank != 0) _temperatures.Add((sensor, rank));
                    break;
            }
        }
        // A single reporting P-core must never stand in for an entire hybrid CPU.
        if (cpu is GenericCpu info)
        {
            if (_clocks.Count != info.CpuId.Length) _clocks.Clear();
            if (_loads.Count != info.CpuId.Sum(core => core.Length)) _loads.Clear();
        }
        _mapped = true;
    }

    internal static float? ValidClock(float? mhz) => mhz is > 0 and <= 12000 ? mhz : null;

    private static float? Mean(List<ISensor> sensors, bool clock)
    {
        double sum = 0;
        foreach (var sensor in sensors)
        {
            if (sensor.Value is not float value) return null;
            if (clock ? ValidClock(value) == null : value is not (>= 0 and <= 100)) return null;
            sum += value;
        }
        return sensors.Count == 0 ? null : (float)(sum / sensors.Count);
    }

    public float? GetCpuLoad()
    {
        MapCpu();
        return _totalLoad?.Value is float total and >= 0 and <= 100 ? total : Mean(_loads, clock: false);
    }

    public float? GetCpuClock()
    {
        MapCpu();
        return Mean(_clocks, clock: true) ?? ValidClock(_averageClock?.Value);
    }

    public float? GetCpuPower()
    {
        MapCpu();
        UsingCorePowerOnly = false;
        // LHM already divides the RAPL energy change by elapsed seconds.
        var package = _packagePower?.Value;
        if (package is > 0 and <= 600) return package;
        if (_coresPower?.Value is float cores and >= 0 and <= 600)
        {
            UsingCorePowerOnly = true;
            return cores;
        }
        return package == 0 ? 0 : null;
    }

    public float? GetCpuTemp()
    {
        MapCpu();
        return SensorTemperature.Cpu(_temperatures);
    }
}
