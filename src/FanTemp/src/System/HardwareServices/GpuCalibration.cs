// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;

namespace FanTemp.src.SystemServices;

internal static class GpuCalibration
{
    // Called at discovery / infrequent refresh under the same lock as GpuTelemetry.
    internal static (float? Clock, float? Power, float? Fan) Read(IHardware gpu, GpuTelemetry telemetry)
    {
        if (telemetry.Sleeping) return default;
        var sensors = gpu.Sensors;
        var source = telemetry.PowerSource;
        float? power = SensorLimit(sensors, source);
        if (gpu is not GenericGpu adapter) return (null, power, null);

        var (clock, fan) = ReadWindows(adapter.DeviceId, sensors.Count(s => s.SensorType == SensorType.Fan) == 1);
        if (adapter.HardwareType == HardwareType.GpuNvidia)
        {
            var nv = telemetry.ReadNvidiaLimits(adapter);
            clock ??= nv.Clock;
            // LHM's NVIDIA "GPU Package" and our NVML samples both use total device watts.
            if (source is "GPU Package" or "GPU Board Power" or "GPU Total") power ??= nv.Power;
        }
        return (clock, power, fan);
    }

    private static float? SensorLimit(ISensor[] sensors, string? source)
    {
        // An AMD package reading can be ASIC or board watts. Never infer its
        // scope from the card name, a %TDP counter, or the current power draw.
        if (source == null) return null;
        string name = source + " Limit";
        foreach (var sensor in sensors)
            if (sensor.SensorType == SensorType.Power && sensor.Name == name &&
                sensor.Value is float watts and >= 1 and <= 1200)
                return watts;
        return null;
    }

    internal static float? ClockMhz(ulong hz) =>
        hz is >= 100_000_000 and <= 10_000_000_000 ? MathF.Round(hz / 1_000_000f) : null;

    internal static float? FanRpm(uint rpm) => rpm is >= 300 and <= 20000 ? rpm : null;

    private static (float? Clock, float? Fan) ReadWindows(string? deviceId, bool singleFan)
    {
        if (string.IsNullOrEmpty(deviceId) || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
            return default;
        try
        {
            var adapter = new OpenAdapter { Luid = WindowsGpuEngines.AdapterLuid(deviceId) };
            if (adapter.Luid == 0 || D3DKMTOpenAdapterFromLuid(ref adapter) != 0) return default;
            try
            {
                uint handle = adapter.Handle;
                // LUID alone cannot identify a physical GPU in a linked adapter.
                if (Query<uint>(handle, Info.PhysicalAdapterCount) != 1) return default;
                float? fan = null;
                if (singleFan && Query<AdapterCaps>(handle, Info.AdapterPerfDataCaps) is { } caps)
                    fan = FanRpm(caps.MaxFanRpm);
                // Node 0 need not be the 3D engine. Ordinals are contiguous.
                const uint Engine3D = 1;
                for (uint index = 0; index < 64; index++)
                {
                    var node = Query(handle, Info.NodeMetadata, new NodeMetadata { Ordinal = index });
                    if (node == null) break;
                    if (node.Value.Engine != Engine3D) continue;
                    var data = Query(handle, Info.NodePerfData, new NodePerfData { Ordinal = index });
                    return (ClockMhz(data?.MaxFrequency ?? 0), fan);
                }
                return (null, fan);
            }
            finally { D3DKMTCloseAdapter(in adapter.Handle); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return default;
        }
    }

    private static T? Query<T>(uint adapter, Info type, T value = default) where T : unmanaged
    {
        var buffer = GCHandle.Alloc(value, GCHandleType.Pinned);
        try
        {
            var query = new QueryInfo
            {
                Adapter = adapter, Type = type,
                Data = buffer.AddrOfPinnedObject(), Size = (uint)Marshal.SizeOf<T>()
            };
            return D3DKMTQueryAdapterInfo(in query) == 0 ? (T)buffer.Target! : null;
        }
        finally { buffer.Free(); }
    }

    // WDDM 2.4+ d3dkmthk.h / d3dkmdt.h layouts on x64. Only consumed fields
    // are named. D3DKMT_NODEMETADATA uses byte packing, including its 32 WCHAR name.
    private enum Info : uint { NodeMetadata = 25, PhysicalAdapterCount = 30, NodePerfData = 61, AdapterPerfDataCaps = 63 }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct OpenAdapter { public ulong Luid; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { public uint Adapter; public Info Type; public nint Data; public uint Size; }
    [StructLayout(LayoutKind.Explicit, Pack = 1, Size = 78)]
    private struct NodeMetadata
    {
        [FieldOffset(0)] public uint Ordinal;
        [FieldOffset(4)] public uint Engine;
    }
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct NodePerfData
    {
        [FieldOffset(0)] public uint Ordinal;
        [FieldOffset(16)] public ulong MaxFrequency;
    }
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct AdapterCaps { [FieldOffset(24)] public uint MaxFanRpm; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTQueryAdapterInfo(in QueryInfo query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTCloseAdapter(in uint handle);
}
