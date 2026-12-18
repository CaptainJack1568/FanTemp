// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FanTemp.src.SystemServices;

// The worker reads a single Windows interface table. IP addresses are display metadata only.
internal sealed class NetworkRates
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetIfTable2(out nint table);
    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(nint table);

    // netioapi.h, MIB_IF_TABLE2 / MIB_IF_ROW2 on Windows x64. Skip the two
    // WCHAR[257] fields and both physical addresses without marshalling strings.
    [StructLayout(LayoutKind.Explicit, Size = 1352)]
    internal struct Row
    {
        [FieldOffset(0)] internal ulong Luid;
        [FieldOffset(12)] internal Guid Id;
        [FieldOffset(1128)] internal uint Type;
        [FieldOffset(1152)] internal byte Flags;
        [FieldOffset(1156)] internal uint Status;
        [FieldOffset(1208)] internal ulong Received;
        [FieldOffset(1280)] internal ulong Sent;

        internal readonly bool Include(Guid? selected)
        {
            const int Hardware = 1, Filter = 2, Loopback = 24, Up = 1;
            if (Status != Up || Type == Loopback || (Flags & Filter) != 0) return false;
            return selected.HasValue ? Id == selected.Value : (Flags & Hardware) != 0;
        }
    }

    internal readonly record struct Sample(long Sent, long Received, double Seconds)
    {
        internal float Upload => (float)(Sent / Seconds);
        internal float Download => (float)(Received / Seconds);
    }

    private Dictionary<ulong, (Guid Id, ulong Sent, ulong Received)> _previous = new(), _current = new();
    private long _last;

    internal void Clear()
    {
        _previous.Clear();
        _current.Clear();
        _last = 0;
    }

    internal Sample? Read(Guid? selected)
    {
        if (GetIfTable2(out var table) != 0 || table == 0) return null;
        try
        {
            int count = Marshal.ReadInt32(table);
            // The count is followed by padding to an eight-byte boundary.
            nint cursor = table + 8;
            for (int i = 0; i < count; i++, cursor += Marshal.SizeOf<Row>())
                Add(Marshal.PtrToStructure<Row>(cursor), selected);
            return Complete(Stopwatch.GetTimestamp());
        }
        finally { FreeMibTable(table); }
    }

    internal void Add(in Row row, Guid? selected)
    {
        if (row.Include(selected))
            _current[row.Luid] = (row.Id, row.Sent, row.Received);
    }

    internal Sample? Complete(long now)
    {
        // Match both identity and interval before subtraction. A newly connected
        // device contributes no historic traffic. An inaccessible table never advances time.
        double seconds = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        long up = 0, down = 0;
        bool comparable = false;
        if (seconds is > 0 and <= 35)
        {
            foreach (var (luid, next) in _current)
            {
                if (!_previous.TryGetValue(luid, out var old) || next.Id != old.Id) continue;
                comparable = true;
                if (next.Sent >= old.Sent) up += (long)(next.Sent - old.Sent);
                if (next.Received >= old.Received) down += (long)(next.Received - old.Received);
            }
        }
        (_previous, _current) = (_current, _previous);
        _current.Clear();
        _last = now;
        return comparable ? new Sample(up, down, seconds) : null;
    }
}
