// SPDX-License-Identifier: GPL-3.0-only
using FanTemp.src.SystemServices;
using LibreHardwareMonitor.Hardware;
using static FanSpeedChecks;

internal static class CpuCalibrationChecks
{
    public static void Run(Action<bool, string> check)
    {
        const uint pl1 = 0x8000 | 120 * 8, pl2 = 0x8000 | 144 * 8;
        check(CpuCalibration.PackageLimit(0xA0E03, pl1, pl2) == 144 &&
              CpuCalibration.PackageLimit(3, pl1, 144 * 8) == 120 &&
              CpuCalibration.PackageLimit(3, 0, pl2) == 144, "RAPL unit, separate PL1/PL2 enable bits");
        check(CpuCalibration.PackageLimit(3, pl1, 0xffff) == 120 &&
              CpuCalibration.PackageLimit(0, 0x8000 | 120, 0x8000 | 144) == null &&
              CpuCalibration.PackageLimit(3, pl2, pl1) == 144 &&
              CpuCalibration.PackageLimit(3, 0, 0x8000 | 700 * 8) == null &&
              CpuCalibration.PackageLimit(3, 0x8000, 0) == null, "invalid, unlimited and reversed package limits");

        var data = new uint[0x17, 4];
        data[0x16, 0] = 2400;
        check(CpuCalibration.MaximumClock(data) == null && CpuCalibration.MaximumClock(new uint[16, 4]) == null,
            "base frequency and missing maximum leaf cannot stand in for the maximum");
        data[0x16, 1] = 3300;
        check(CpuCalibration.MaximumClock(data) == 3300, "CPUID maximum is in MHz");
        data[0x16, 1] = 1100;
        check(CpuCalibration.MaximumClock(data) == null, "reject a maximum below the base frequency");
        check(CpuCalibration.TurboClockFromRatio(0x1f202121, 99.77f) == 3300 &&
              CpuCalibration.TurboClockFromRatio(0x1f202121, 133f) == null &&
              CpuCalibration.TurboClockFromRatio(0xff, 100f) == null, "one-core ratio requires a supported reference clock");

        ISensor Watts(string name, float? value) => Stub<ISensor>(new()
        {
            ["get_Name"] = name, ["get_SensorType"] = SensorType.Power, ["get_Value"] = value
        });
        check(CpuCalibration.PptLimit([Watts("CPU PPT", 80), Watts("PPT Limit", float.NaN)]) == null &&
              CpuCalibration.PptLimit([Watts("CPU PPT Limit", 142)]) == 142, "only an explicit AMD PPT limit");
        var package = Watts("CPU Package", null);
        var cpu = Stub<IHardware>(new()
        {
            ["get_HardwareType"] = HardwareType.Cpu,
            ["get_Sensors"] = new[] { package, Watts("CPU Cores", 45) }
        });
        var processor = new ComponentProcessor(Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { cpu } }));
        check(!processor.UsingCorePowerOnly && processor.GetCpuPower() == 45 && processor.UsingCorePowerOnly,
            "a core-only sample must not use package power limits");
        ((ReadOnlyProxy)package).Values["get_Value"] = 55f;
        check(processor.GetCpuPower() == 55 && !processor.UsingCorePowerOnly, "package power recovers after missing data");
    }
}
