// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using System.Runtime.InteropServices;

namespace FanTemp.src.SystemServices;

// One English PDH wildcard query covers all processes. Resolve the selected PnP
// instance once, so even identically named adapters cannot contribute to each other.
internal sealed class WindowsGpuEngines : IDisposable
{
    private nint _query;
    private readonly nint _counter;
    private readonly EngineTotals? _totals;
    private byte[] _buffer = [];

    // DEVPKEY_Device_PowerData. Query the OS before asking a sleeping GPU's driver.
    private static readonly PropertyKey PowerData = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 32);
    [StructLayout(LayoutKind.Sequential, Size = 56)]
    private struct PowerInfo
    {
        public uint Size, MostRecentState;
    }

    internal static bool IsPoweredDown(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return false;
        uint size = (uint)Marshal.SizeOf<PowerInfo>();
        return CM_Locate_DevNodeW(out uint node, deviceId, 0) == 0 &&
            CM_Get_DevNode_PropertyW(node, PowerData, out uint type, out PowerInfo data, ref size, 0) == 0 &&
            type == 0x1003 && size >= 8 && data.Size >= 8 && data.MostRecentState is 2 or 3 or 4;
    }

    internal WindowsGpuEngines(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return;
        try
        {
            ulong luid = AdapterLuid(deviceId);
            if (luid == 0 || PdhOpenQueryW(0, 0, out var query) != 0) return;
            _query = query;
            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) != 0)
            {
                Dispose();
                return;
            }
            _totals = new EngineTotals(luid);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { Dispose(); }
    }

    internal static ulong AdapterLuid(string deviceId)
    {
        if (CM_Locate_DevNodeW(out uint node, deviceId, 0) != 0) return 0;
        ulong luid = ReadLuid(node, new Guid("60b193cb-5276-4d0f-96fc-f173abad3ec6"), 2);
        return luid != 0 ? luid : ReadLuid(node, new Guid("c50a3f10-aa5c-4247-b830-d6a6f8eaa310"), 3);
    }

    private static ulong ReadLuid(uint node, Guid category, uint id)
    {
        uint bytes = sizeof(ulong);
        return CM_Get_DevNode_PropertyW(node, new PropertyKey(category, id), out uint type, out ulong value, ref bytes, 0) == 0 &&
            bytes == sizeof(ulong) && type is 8 or 9 or 0x1003 ? value : 0; // INT64, UINT64 or BINARY
    }

    internal float? Read()
    {
        if (_query == 0 || _totals == null || PdhCollectQueryData(_query) != 0) return null;
        const uint Double = 0x200, MoreData = 0x800007D2;
        const int RowSize = 24; // PDH_FMT_COUNTERVALUE_ITEM_W on Windows x64
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint bytes = (uint)_buffer.Length;
            nint address = bytes == 0 ? 0 : Marshal.UnsafeAddrOfPinnedArrayElement(_buffer, 0);
            uint status = PdhGetFormattedCounterArrayW(_counter, Double, ref bytes, out uint count, address);
            if (status == MoreData && bytes > _buffer.Length && bytes <= 8 * 1024 * 1024)
            {
                _buffer = GC.AllocateArray<byte>((int)bytes + 16 * 1024, pinned: true);
                continue;
            }
            if (status != 0 || bytes > _buffer.Length || count > bytes / RowSize) return null;

            // PDH puts the UTF-16 names after the row array. Check their bounds
            // and parse in place, avoiding hundreds of string allocations per tick.
            _totals.Clear();
            var data = _buffer.AsSpan(0, (int)bytes);
            for (int i = 0; i < count; i++)
            {
                var row = data.Slice(i * RowSize, RowSize);
                if (BitConverter.ToUInt32(row[8..]) > 1) continue; // VALID_DATA or NEW_DATA
                nint offset = MemoryMarshal.Read<nint>(row) - address;
                if (offset < count * RowSize || offset >= bytes || (offset & 1) != 0) continue;
                var text = MemoryMarshal.Cast<byte, char>(data[(int)offset..]);
                int end = text.IndexOf('\0');
                if (end > 0) _totals.Add(text[..end], BitConverter.ToDouble(row[16..]));
            }
            return _totals.Busiest;
        }
        return null;
    }

    internal sealed class EngineTotals(ulong luid)
    {
        private readonly string _adapter = $"_luid_0x{luid >> 32:X8}_0x{(uint)luid:X8}_phys_";
        private readonly Dictionary<(uint Pid, uint Physical, uint Node), double> _processes = [];
        private readonly Dictionary<(uint Physical, uint Node), double> _engines = [];
        internal float? Busiest { get; private set; }

        internal void Clear()
        {
            _processes.Clear();
            _engines.Clear();
            Busiest = null;
        }

        internal void Add(ReadOnlySpan<char> instance, double percent)
        {
            if (!(percent is >= 0 and <= 100) || !instance.StartsWith("pid_")) return;
            var rest = instance[4..];
            if (!Take(ref rest, _adapter, out var pid) || !Take(ref rest, "_eng_", out var physical) ||
                !Take(ref rest, "_engtype_", out var node) || rest.IsEmpty) return;
            Busiest ??= 0;
            if (percent == 0) return;

            // Duplicate rows for one process count once. Different processes
            // share a node; separate nodes can execute concurrently.
            var processKey = (pid, physical, node);
            double previous = _processes.GetValueOrDefault(processKey);
            if (previous >= percent) return;
            _processes[processKey] = percent;
            var engineKey = (physical, node);
            double total = _engines.GetValueOrDefault(engineKey) + (percent - previous);
            _engines[engineKey] = total;
            Busiest = Math.Max(Busiest.Value, (float)Math.Min(100, total));
        }

        private static bool Take(ref ReadOnlySpan<char> text, string delimiter, out uint value)
        {
            value = 0;
            int pos = text.IndexOf('_');
            if (pos <= 0 || !text[pos..].StartsWith(delimiter, StringComparison.OrdinalIgnoreCase) ||
                !uint.TryParse(text[..pos], NumberStyles.None, CultureInfo.InvariantCulture, out value)) return false;
            text = text[(pos + delimiter.Length)..];
            return true;
        }
    }

    public void Dispose()
    {
        if (_query != 0) PdhCloseQuery(_query);
        _query = 0;
        _buffer = [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Category, uint Id);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, out ulong value, ref uint size, uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in PropertyKey key, out uint type, out PowerInfo value, ref uint size, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(nint source, nuint user, out nint query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint user, out nint counter);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, out uint count, nint buffer);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}
