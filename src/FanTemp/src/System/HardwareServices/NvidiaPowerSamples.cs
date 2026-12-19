// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;
using System.Text;

namespace FanTemp.src.SystemServices;

// Some NVIDIA drivers return NOT_SUPPORTED for instantaneous watts while still
// reporting total GPU power samples. Read the last second, in milliwatts.
internal sealed class NvidiaPowerSamples : IDisposable
{
    private const int TotalPowerSamples = 0, UnsignedInt = 1;
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    internal struct Sample
    {
        public ulong Timestamp;
        public uint Milliwatts; // low 32 bits of the 8-byte nvmlValue_t union
    }

    private readonly Sample[] _buffer = new Sample[256];
    private bool _initialized;
    private nint _device;

    internal NvidiaPowerSamples(string adapter, string? deviceId)
    {
        try
        {
            if (nvmlInit_v2() != 0) return;
            _initialized = true;

            // LHM exposes a Windows PnP instance ID, not an NVML enumeration index.
            // A known PCI address takes precedence even when two adapters share a name.
            if (GetPciBusId(deviceId) is string pci)
            {
                if (nvmlDeviceGetHandleByPciBusId_v2(pci, out var handle) == 0) _device = handle;
                return;
            }

            if (nvmlDeviceGetCount_v2(out uint count) != 0) return;
            var name = new StringBuilder(128);
            nint match = 0;
            for (uint i = 0; i < count; i++)
            {
                if (nvmlDeviceGetHandleByIndex_v2(i, out var device) != 0 ||
                    nvmlDeviceGetName(device, name, (uint)name.Capacity) != 0) return;
                if (!adapter.Equals(name.ToString(), StringComparison.OrdinalIgnoreCase)) continue;
                if (match != 0) return; // Identical adapters cannot be distinguished by name.
                match = device;
            }
            _device = match;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }

    private static string? GetPciBusId(string? deviceId)
    {
        const uint BusNumber = 0x16, Address = 0x1D; // CM_DRP_BUSNUMBER, CM_DRP_ADDRESS
        if (deviceId == null || !deviceId.StartsWith(@"PCI\VEN_10DE&", StringComparison.OrdinalIgnoreCase) ||
            CM_Locate_DevNodeW(out var node, deviceId, 0) != 0) return null;

        bool ReadDword(uint property, out uint value)
        {
            uint size = sizeof(uint);
            return CM_Get_DevNode_Registry_PropertyW(node, property, out var type, out value, ref size, 0) == 0 &&
                type == 4 && size == sizeof(uint); // REG_DWORD
        }

        return ReadDword(BusNumber, out var bus) && ReadDword(Address, out var address)
            ? FormatPciBusId(bus, address) : null;
    }

    internal static string? FormatPciBusId(uint bus, uint address)
    {
        // Windows packs PCI device/function in the high/low words. NVML accepts BB:DD.F in hex.
        uint device = address >> 16, function = address & 0xFFFF;
        return bus <= 255 && device <= 31 && function <= 7 ? $"{bus:X2}:{device:X2}.{function:X}" : null;
    }

    // Read on calibration refresh only. Optional NVML entry points vary by driver.
    internal (float? Clock, float? Power) ReadLimits()
    {
        if (_device == 0) return default;
        float? clock = null, power = null;
        try
        {
            const int GraphicsClock = 0;
            if (nvmlDeviceGetMaxClockInfo(_device, GraphicsClock, out uint mhz) == 0 && mhz is >= 100 and <= 10000)
                clock = mhz;
        }
        catch (EntryPointNotFoundException) { }
        try
        {
            if (nvmlDeviceGetEnforcedPowerLimit(_device, out uint mw) == 0 && mw is >= 1000 and <= 1_200_000)
                power = mw / 1000f;
        }
        catch (EntryPointNotFoundException) { }
        return (clock, power);
    }

    internal float? ReadWatts()
    {
        if (_device == 0) return null;
        ulong since = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000 - 1_000_000;
        uint count = (uint)_buffer.Length;
        try
        {
            if (nvmlDeviceGetSamples(_device, TotalPowerSamples, since, out int type, ref count, _buffer) != 0 ||
                type != UnsignedInt || count > _buffer.Length) return null;
            return AverageWatts(_buffer.AsSpan(0, (int)count), since);
        }
        catch (EntryPointNotFoundException) { _device = 0; return null; }
    }

    internal static float? AverageWatts(ReadOnlySpan<Sample> samples, ulong since)
    {
        long sum = 0;
        int count = 0;
        foreach (var s in samples)
        {
            if (s.Timestamp <= since || s.Milliwatts is 0 or > 1_200_000) continue;
            sum += s.Milliwatts;
            count++;
        }
        return count > 0 ? sum / (1000f * count) : null;
    }

    public void Dispose()
    {
        if (!_initialized) return;
        _device = 0;
        _initialized = false;
        nvmlShutdown();
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")]
    private static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")]
    private static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll", ExactSpelling = true)]
    private static extern int nvmlDeviceGetHandleByPciBusId_v2(string pciBusId, out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
        out uint value, ref uint length, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll", ExactSpelling = true)]
    private static extern int nvmlDeviceGetName(nint device, StringBuilder name, uint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll", ExactSpelling = true)]
    private static extern int nvmlDeviceGetMaxClockInfo(nint device, int type, out uint mhz);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll", ExactSpelling = true)]
    private static extern int nvmlDeviceGetEnforcedPowerLimit(nint device, out uint milliwatts);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("nvml.dll")]
    private static extern int nvmlDeviceGetSamples(nint device, int type, ulong since, out int valueType,
        ref uint count, [Out] Sample[] samples);
}
