// SPDX-License-Identifier: GPL-3.0-only
using FanTemp.src.Core;
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices;

// Called by the existing hardware sampler. Do not query driver capabilities at the UI refresh rate.
internal sealed class CalibrationSampler
{
    private IHardware? _cpu, _gpu;
    private long _nextCpu, _nextGpu;
    private string? _powerSource;
    private float? _cpuPower, _cpuClock, _gpuPower, _gpuClock, _gpuFan;
    private GpuTelemetry? _telemetry;

    internal CalibrationReadings Read(long now, IComputer computer, SensorMap map, ComponentProcessor processor,
        bool cpuActive, bool gpuActive, List<FanMapper.Input> inputs, Dictionary<string, ISensor> sensors)
    {
        var cpu = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        if (!ReferenceEquals(_cpu, cpu))
        {
            _cpu = cpu;
            _cpuPower = _cpuClock = null;
            _nextCpu = 0;
        }
        if (cpuActive && cpu != null && now >= _nextCpu)
        {
            // Sensors may still be appearing on the first pass. Retry once after startup.
            _nextCpu = now + (_nextCpu == 0 ? 3_000 : 60_000);
            var limits = CpuCalibration.Read(cpu);
            _cpuPower = limits.Power;
            _cpuClock = limits.Clock ?? _cpuClock;
        }

        var gpu = map.CachedGpu;
        var telemetry = map.GpuReadings;
        if (!ReferenceEquals(_gpu, gpu))
        {
            _gpu = gpu;
            _gpuPower = _gpuClock = _gpuFan = null;
            _powerSource = null;
            _nextGpu = 0;
        }
        if (!ReferenceEquals(_telemetry, telemetry))
        {
            _telemetry = telemetry;
            _gpuFan = null; // A new fan may have appeared since the last single-fan check.
            _nextGpu = 0;
        }
        if (gpuActive && gpu != null && !telemetry.Sleeping)
        {
            if (telemetry.PowerSource is { } source && source != _powerSource)
            {
                // Never mix a board/PPT limit with a core reading, even for one frame.
                // Alternating sensors must not reopen the adapter on every refresh.
                _gpuPower = null;
                _powerSource = source;
                _nextGpu = Math.Min(_nextGpu, now + 3_000);
            }
            if (now >= _nextGpu)
            {
                _nextGpu = now + 60_000;
                var limits = GpuCalibration.Read(gpu, telemetry);
                _gpuClock = limits.Clock ?? _gpuClock;
                _gpuPower = limits.Power;
                _gpuFan = limits.Fan ?? _gpuFan;
            }
        }

        string Port(string key)
        {
            if (sensors.TryGetValue(key, out var selected))
                foreach (var input in inputs)
                    if (ReferenceEquals(input.Sensor, selected)) return input.Value;
            return "";
        }

        return new(cpu?.Name ?? "", processor.UsingCorePowerOnly ? null : _cpuPower, _cpuClock,
            gpu?.Identifier?.ToString() ?? "", gpu?.Name ?? "", _gpuPower, _gpuClock, _gpuFan,
            Port("CPU.Fan"), Port("CPU.Pump"), Port("CASE.Fan"));
    }
}
