// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32.SafeHandles;

namespace FanTemp.src.SystemServices;

// Native counters are optional. Incomplete intervals fall through to the normal
// Windows counters or hardware library when the automatic source is selected.
internal sealed class WindowsCpuCounters : IDisposable
{
    private readonly ulong[] _idle = new ulong[64];
    private readonly double _tscHz = InvariantTscRate();
    private long _at;
    private uint _threads;
    private ulong _idleTotal;
    private readonly SafeFileHandle? _clock;
    private readonly CpuClockTopology _topology = CpuClockTopology.Read();
    private readonly byte[] _data;
    private ClockPoint?[] _current, _previous;
    private long _clockAt;
    private string[]? _options;
    internal IReadOnlyList<string> ClockOptions => _options ?? [];

    internal WindowsCpuCounters()
    {
        int slots = _topology.Instances.Count;
        _clock = OpenClock(slots > 1 ? "*" : "_Total");
        _current = new ClockPoint?[slots];
        _previous = new ClockPoint?[slots];
        // At most one extra NUMA subtotal for each logical CPU.
        _data = new byte[slots == 1 ? 512 : slots * 160 + 128];
    }

    // CPUID.15 gives the TSC/crystal ratio, independent of P/E core turbo clocks.
    // Never infer this denominator from a core's nominal or current MHz.
    private static double InvariantTscRate()
    {
        if (!X86Base.IsSupported || X86Base.CpuId(0, 0).Eax < 0x15 ||
            (uint)X86Base.CpuId(unchecked((int)0x80000000), 0).Eax < 0x80000007 ||
            (X86Base.CpuId(unchecked((int)0x80000007), 0).Edx & (1 << 8)) == 0)
            return 0;
        var (denominator, numerator, crystalHz, _) = X86Base.CpuId(0x15, 0);
        return denominator > 0 && numerator > 0 && crystalHz > 0
            ? (double)crystalHz * numerator / denominator : 0;
    }

    internal static float? BusyPercent(ulong idleDelta, uint threads, double hz, double seconds)
    {
        if (threads == 0 || hz <= 0 || !(seconds is >= 0.05 and <= 60)) return null;
        double idle = idleDelta / (threads * hz * seconds);
        // Idle counters and the monotonic clock aren't read atomically.
        return idle is >= 0 and <= 1.01 ? (float)Math.Max(0, (1 - idle) * 100) : null;
    }

    internal float? ReadLoad(float? processorTime)
    {
        if (_tscHz == 0) return processorTime;

        ulong total = 0;
        uint threads = 0;
        ushort groups = GetActiveProcessorGroupCount();
        for (ushort group = 0; group < groups; group++)
        {
            uint bytes = (uint)_idle.Length * sizeof(ulong);
            if (!QueryIdleProcessorCycleTimeEx(group, ref bytes, _idle) ||
                bytes == 0 || bytes > _idle.Length * sizeof(ulong) || bytes % sizeof(ulong) != 0)
            {
                _at = 0;
                return processorTime;
            }
            uint count = bytes / sizeof(ulong);
            threads += count;
            for (int i = 0; i < count; i++) total = unchecked(total + _idle[i]);
        }
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_at, now).TotalSeconds;
        float? load = _at != 0 && threads == _threads
            ? BusyPercent(unchecked(total - _idleTotal), threads, _tscHz, seconds) : null;
        (_idleTotal, _threads, _at) = (total, threads, now);

        // Some virtual machines expose an unrelated cycle timebase. Compare the
        // two intervals, allowing for time-counter granularity at fast refresh.
        if (load is not float measured) return processorTime;
        return processorTime is float timed && Math.Abs(measured - timed) > Math.Clamp(3.125 / seconds, 3, 25)
            ? timed : measured;
    }

    // Processor Information exposes Actual Frequency as ID 33 and base 34,
    // even on some builds where the named performance counter is absent.
    private static SafeFileHandle? OpenClock(string instance)
    {
        SafeFileHandle? clock = null;
        try
        {
            if (PcwCreateQuery(out clock, 0) >= 0 && !clock.IsInvalid &&
                PcwAddQueryItem(out _, clock, 1, new CounterName("Processor Information"),
                    new CounterName(instance), uint.MaxValue, (1UL << 33) | (1UL << 34), 0) >= 0)
                return clock;
        }
        catch (EntryPointNotFoundException) { }
        clock?.Dispose();
        return null;
    }

    internal readonly record struct ClockPoint(uint Instance, ulong Value, uint Base)
    {
        internal float? Since(ClockPoint earlier)
        {
            uint ticks = unchecked(Base - earlier.Base); // A 32-bit base can roll over in normal operation.
            return ticks == 0 || Instance != earlier.Instance || Value <= earlier.Value ? null :
                ComponentProcessor.ValidClock((float)((Value - earlier.Value) / (double)ticks));
        }
    }

    // One PCW query per interval. Match by name, never by record order.
    // Node subtotals ("0,_Total" etc.) are not logical CPU readings.
    internal static bool DecodeClocks(ReadOnlySpan<byte> bytes, CpuClockTopology topology, Span<ClockPoint?> points)
    {
        if (bytes.Length < 48 || points.Length != topology.Instances.Count) return false;
        var words = MemoryMarshal.Cast<byte, uint>(bytes);
        if (words[0] != bytes.Length || words[1] != 16 || words[2] != 1 ||
            words[4] != bytes.Length - 16 || words[5] != 32 || words[6] == 0) return false;
        var instances = topology.Instances.GetAlternateLookup<ReadOnlySpan<char>>();
        var rows = bytes[48..];
        for (uint i = 0; i < words[6]; i++)
        {
            if (rows.Length < 16) return false;
            int length = BitConverter.ToInt32(rows), offset = BitConverter.ToInt32(rows[8..]);
            if (length < 50 || length > rows.Length || offset != length - 32 ||
                offset % 2 != 0 || BitConverter.ToInt32(rows[12..]) != 2) return false;
            var name = MemoryMarshal.Cast<byte, char>(rows[16..offset]);
            int end = name.IndexOf('\0');
            var fields = MemoryMarshal.Cast<byte, uint>(rows[offset..length]);
            if (end <= 0 || fields[0] != 16 || fields[1] != (8u << 16 | 33) ||
                fields[4] != 16 || fields[5] != (4u << 16 | 34)) return false;
            if (instances.TryGetValue(name[..end], out int slot))
            {
                if (points[slot].HasValue) return false;
                points[slot] = new ClockPoint(BitConverter.ToUInt32(rows[4..]),
                    BitConverter.ToUInt64(rows[(offset + 8)..]), fields[6]);
            }
            rows = rows[length..];
        }
        return rows.IsEmpty;
    }

    internal static float? ClockValue(CpuClockTopology topology, string? source,
        ReadOnlySpan<ClockPoint?> current, ReadOnlySpan<ClockPoint?> previous)
    {
        if (string.IsNullOrEmpty(source))
            return previous[0] is ClockPoint total ? current[0]?.Since(total) : null;
        if (!topology.Groups.TryGetValue(source, out var slots)) return null;
        double sum = 0;
        int count = 0;
        foreach (int slot in slots)
            if (previous[slot] is ClockPoint before && current[slot]?.Since(before) is float mhz)
            {
                sum += mhz;
                count++;
            }
        return count > 0 ? (float)(sum / count) : null;
    }

    internal float? ReadClock(string? source = null)
    {
        if (_clock == null || _clock.IsClosed) return null;
        (_previous, _current) = (_current, _previous);
        Array.Clear(_current);
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(_clockAt, now).TotalSeconds;
        _clockAt = now;
        try
        {
            if (PcwCollectData(_clock, _data, (uint)_data.Length, out uint bytes) < 0 || bytes > _data.Length ||
                !DecodeClocks(_data.AsSpan(0, (int)bytes), _topology, _current))
            {
                Array.Clear(_current);
                return null;
            }
        }
        catch (EntryPointNotFoundException) { _clock.Dispose(); return null; }
        _options ??= _topology.Available(_current);
        return seconds is >= 0.05 and <= 60 ? ClockValue(_topology, source, _current, _previous) : null;
    }

    public void Dispose() => _clock?.Dispose();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private readonly struct CounterName(string text)
    {
        public readonly ushort Length = (ushort)(text.Length * 2);
        public readonly ushort MaximumLength = (ushort)(text.Length * 2 + 2);
        [MarshalAs(UnmanagedType.LPWStr)] public readonly string Text = text;
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();
    [DllImport("kernel32.dll")]
    private static extern bool QueryIdleProcessorCycleTimeEx(ushort group, ref uint bytes, [Out] ulong[] cycles);

    [DllImport("kernelbase.dll", ExactSpelling = true)]
    private static extern int PcwCreateQuery(out SafeFileHandle query, nint reserved);
    [DllImport("kernelbase.dll", ExactSpelling = true)]
    private static extern int PcwAddQueryItem(out uint id, SafeFileHandle query, byte kind, in CounterName set,
        in CounterName instance, uint counterId, ulong mask, nint reserved);
    [DllImport("kernelbase.dll", ExactSpelling = true)]
    private static extern int PcwCollectData(SafeFileHandle query, [Out] byte[] data, uint capacity, out uint used);
}
