// SPDX-License-Identifier: GPL-3.0-only
using FanTemp.src.SystemServices;
using LibreHardwareMonitor.Hardware;

internal static class GpuCalibrationChecks
{
    private static ISensor Sensor(string name, float value, SensorType type = SensorType.Power) =>
        FanSpeedChecks.Stub<ISensor>(new()
        {
            ["get_Name"] = name, ["get_SensorType"] = type, ["get_Value"] = value
        });

    internal static void Run(Action<bool, string> check)
    {
        check(GpuCalibration.ClockMhz(1_845_000_000) == 1845 && GpuCalibration.ClockMhz(1845) == null &&
            GpuCalibration.ClockMhz(ulong.MaxValue) == null, "GPU limits use driver Hz and reject invalid units");
        check(GpuCalibration.FanRpm(3500) == 3500 && GpuCalibration.FanRpm(0) == null &&
            GpuCalibration.FanRpm(65535) == null, "GPU fan limits ignore unavailable or invalid driver responses");

        var ppt = Sensor("GPU PPT", 47);
        var limit = Sensor("GPU PPT Limit", 120);
        ISensor[] sensors = [
            Sensor("GPU Core", 36), Sensor("GPU Core", 1700, SensorType.Clock),
            Sensor("GPU Fan", 1100, SensorType.Fan), Sensor("GPU Board Power Limit", 150),
            Sensor("GPU PPT Limit", 100, SensorType.Load), ppt, limit
        ];
        var gpu = FanSpeedChecks.Stub<IHardware>(new()
        {
            ["get_Name"] = "AMD Radeon RX 5500 XT", ["get_HardwareType"] = HardwareType.GpuAmd,
            ["get_Identifier"] = new Identifier(["gpu-amd", "0"]),
            ["get_Sensors"] = sensors
        });
        using var telemetry = new GpuTelemetry(sensors, gpu);
        var values = GpuCalibration.Read(gpu, telemetry);
        check(values.Power == 120 && telemetry.Power == 47 && values.Clock == null && values.Fan == null,
            "PPT uses explicit PPT watts only, and instantaneous RPM and MHz are never limits");
        foreach (float invalid in new[] { float.NaN, 0, -1, 1201, float.PositiveInfinity })
        {
            ((FanSpeedChecks.ReadOnlyProxy)limit).Values["get_Value"] = invalid;
            check(GpuCalibration.Read(gpu, telemetry).Power == null, "invalid GPU limits do not become automatic values");
        }
        ((FanSpeedChecks.ReadOnlyProxy)limit).Values["get_Value"] = 120f;
        ((FanSpeedChecks.ReadOnlyProxy)ppt).Values["get_Value"] = null;
        check(telemetry.PowerSource == "GPU Core" && GpuCalibration.Read(gpu, telemetry).Power == null,
            "falling back to GPU core watts must not reuse board or PPT limits");
        ((FanSpeedChecks.ReadOnlyProxy)ppt).Values["get_Value"] = 52f;
        telemetry.RefreshEngines(gpu, monitorLoad: false, sleeping: true);
        check(GpuCalibration.Read(gpu, telemetry) == default((float?, float?, float?)),
            "sleeping GPU skips all calibration lookups");

        var computer = FanSpeedChecks.Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { gpu } });
        var map = new SensorMap();
        map.SetGpu(gpu);
        var sampler = new CalibrationSampler();
        var processor = new ComponentProcessor(computer);
        float? Read(long now) => sampler.Read(now, computer, map, processor, false, true, [], new()).GpuPower;
        check(Read(1000) == 120, "GPU limit read on discovery");
        ((FanSpeedChecks.ReadOnlyProxy)ppt).Values["get_Value"] = null;
        check(Read(1100) == null, "discard the cached limit immediately when power domain changes");
        ((FanSpeedChecks.ReadOnlyProxy)ppt).Values["get_Value"] = 55f;
        check(Read(1200) == null && Read(4200) == 120, "debounce repeated capability probes and recover");
        map.SetGpu(null);
        check(Read(4300) == null, "removing a GPU clears its cached limits");
    }
}
