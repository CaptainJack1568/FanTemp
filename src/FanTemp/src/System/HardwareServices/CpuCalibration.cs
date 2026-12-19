// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;
using LibreHardwareMonitor.PawnIo;

namespace FanTemp.src.SystemServices;

internal static class CpuCalibration
{
    internal static (float? Clock, float? Power) Read(IHardware cpu)
    {
        if (cpu is not GenericCpu { CpuId: [[var id, ..], ..] } info) return default;
        var sensors = cpu.Sensors;
        bool package = sensors.Any(s => s.SensorType == SensorType.Power &&
            s.Name is "Package" or "CPU Package");
        if (id.Vendor == Vendor.AMD) return (null, package ? PptLimit(sensors) : null);
        if (id.Vendor != Vendor.Intel) return default;

        float? clock = MaximumClock(id.Data), power = null;
        // LHM activates Intel package power only after a successful RAPL read.
        if (!package || !info.HasModelSpecificRegisters) return (clock, null);
        IntelMsr? msr = null;
        try
        {
            msr = new IntelMsr();
            if (msr.ReadMsr(0x606, out uint units, out _, id.Affinity) &&
                msr.ReadMsr(0x610, out uint pl1, out uint pl2, id.Affinity))
                power = PackageLimit(units, pl1, pl2);

            if (clock == null && HasSingleCoreTurboRatio(id) &&
                msr.ReadMsr(0x1AD, out uint ratios, out _, id.Affinity))
            {
                var bus = sensors.FirstOrDefault(s => s.SensorType == SensorType.Clock && s.Name == "Bus Speed");
                clock = TurboClockFromRatio(ratios, bus?.Value);
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException
                                  or System.ComponentModel.Win32Exception)
        {
            // Optional driver access may be unavailable even when CPUID succeeds.
        }
        finally { msr?.Close(); }
        return (clock, power);
    }

    // CPUID.16H:EBX reports the specified maximum. EAX alone is only the base clock.
    internal static float? MaximumClock(uint[,] data)
    {
        if (data.GetLength(0) <= 0x16 || data.GetLength(1) < 2) return null;
        uint maximum = data[0x16, 1] & 0xffff;
        return maximum is >= 100 and <= 12000 && maximum >= (data[0x16, 0] & 0xffff) ? maximum : null;
    }

    // Sandy Bridge through Broadwell use a 100 MHz reference and the one-core
    // turbo ratio in bits 7:0. Other models can have a different ratio table.
    private static bool HasSingleCoreTurboRatio(CpuId id) =>
        id.Family == 6 && id.Model is 0x2A or 0x2D or 0x3A or 0x3E or 0x3C or 0x3F or 0x45 or 0x46
            or 0x3D or 0x47 or 0x4F or 0x56 &&
        id.Data.GetLength(0) > 6 && (id.Data[6, 0] & 2) != 0;

    internal static float? TurboClockFromRatio(uint ratios, float? busMhz)
    {
        uint ratio = ratios & 0xff;
        return busMhz is >= 99 and <= 101 && ratio is >= 5 and <= 80 ? ratio * 100 : null;
    }

    // The two halves of MSR_PKG_POWER_LIMIT have independent enable bits.
    // Ignore disabled and unlimited settings and stay within the package sensor range.
    internal static float? PackageLimit(uint units, uint pl1, uint pl2)
    {
        if (units == 0) return null; // A failed module read can still report success with zero data.
        float divisor = 1 << (int)(units & 15);
        float? Watts(uint field)
        {
            uint raw = field & 0x7fff;
            if ((field & 0x8000) == 0 || raw == 0x7fff) return null;
            float watts = raw / divisor;
            return watts is >= 1 and <= 600 ? watts : null;
        }
        var sustained = Watts(pl1);
        var burst = Watts(pl2);
        return burst < sustained ? sustained : burst ?? sustained;
    }

    // A current "CPU PPT" reading is not a PPT limit.
    internal static float? PptLimit(ISensor[] sensors) =>
        sensors.FirstOrDefault(s => s.SensorType == SensorType.Power &&
            s.Name is "PPT Limit" or "CPU PPT Limit" && s.Value is >= 1 and <= 600)?.Value;
}
