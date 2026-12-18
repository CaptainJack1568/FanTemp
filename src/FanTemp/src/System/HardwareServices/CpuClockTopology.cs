// SPDX-License-Identifier: GPL-3.0-only
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace FanTemp.src.SystemServices;

// Processor Information names logical CPUs by "NUMA node,ordinal", whereas
// the Windows core and cache masks use processor-group-local bit numbers.
internal sealed class CpuClockTopology
{
    internal readonly Dictionary<string, int> Instances = new(StringComparer.Ordinal) { ["_Total"] = 0 };
    internal readonly Dictionary<string, int[]> Groups = new(StringComparer.Ordinal);

    internal string[] Available(WindowsCpuCounters.ClockPoint?[] first)
    {
        var found = Groups.Where(g => g.Value.Any(i => first[i] is { Value: > 0 })).Select(g => g.Key).ToArray();
        return found.Length >= 2 && found.Contains("P") ? found : [];
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? data, ref uint length);

    internal static CpuClockTopology Read()
    {
        const int relationAll = 0xffff;
        uint size = 0;
        GetLogicalProcessorInformationEx(relationAll, null, ref size);
        if (size == 0 || size > 4 * 1024 * 1024 || !Environment.Is64BitProcess) return new();
        var data = new byte[size];
        if (!GetLogicalProcessorInformationEx(relationAll, data, ref size) || size > data.Length) return new();
        var vendor = X86Base.IsSupported ? X86Base.CpuId(0, 0) : default;
        return Parse(data.AsSpan(0, (int)size), vendor is (_, 0x756e6547, 0x6c65746e, 0x49656e69)); // GenuineIntel
    }

    internal static CpuClockTopology Parse(ReadOnlySpan<byte> data, bool intel)
    {
        const int core = 0, numa = 1, cache = 2, numaEx = 6;
        var cores = new List<(ushort Group, ulong Mask, byte Class)>();
        var nodes = new SortedDictionary<(uint Node, ushort Group), ulong>();
        var l3 = new Dictionary<ushort, ulong>();
        while (!data.IsEmpty)
        {
            if (data.Length < 8) return new();
            int relation = BitConverter.ToInt32(data), length = BitConverter.ToInt32(data[4..]);
            if (length < 8 || length > data.Length) return new();
            var row = data[..length];
            data = data[length..];
            if (relation is not (core or numa or numaEx or cache)) continue;
            // x64 SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX with GROUP_AFFINITY masks.
            int offset = relation == cache ? 40 : 32;
            if (length < offset + 16) return new();
            if (relation == cache && row[8] != 3) continue;
            int count = BitConverter.ToUInt16(row[(offset - 2)..]);
            if (count == 0 && relation != core) count = 1; // Legacy single-mask layout.
            if (count > (length - offset) / 16 || (relation == core && count != 1)) return new();
            for (int i = 0; i < count; i++, offset += 16)
            {
                ulong mask = BitConverter.ToUInt64(row[offset..]);
                ushort group = BitConverter.ToUInt16(row[(offset + 8)..]);
                if (relation == core)
                {
                    if (mask == 0) return new();
                    cores.Add((group, mask, row[9]));
                }
                else if (relation == cache) l3[group] = l3.GetValueOrDefault(group) | mask;
                else
                {
                    var key = (BitConverter.ToUInt32(row[8..]), group);
                    nodes[key] = nodes.GetValueOrDefault(key) | mask;
                }
            }
        }

        if (cores.Count == 0) return new();
        byte top = cores.Max(c => c.Class);
        var result = new CpuClockTopology();
        if (cores.All(c => c.Class == top)) return result;
        // Intel LP E-cores can share the E efficiency class but sit outside the shared L3.
        bool splitLowPower = intel && cores.Any(c => c.Class == top && (c.Mask & l3.GetValueOrDefault(c.Group)) != 0);
        var types = new Dictionary<(ushort Group, int Bit), string>();
        foreach (var (group, mask, efficiency) in cores)
        {
            string kind = efficiency == top ? "P" : splitLowPower && (mask & l3.GetValueOrDefault(group)) == 0 ? "LP" : "E";
            for (ulong bits = mask; bits != 0; bits &= bits - 1)
                if (!types.TryAdd((group, BitOperations.TrailingZeroCount(bits)), kind)) return new();
        }
        var groups = new Dictionary<string, List<int>> { ["P"] = [], ["E"] = [], ["LP"] = [] };
        foreach (var node in nodes.GroupBy(n => n.Key.Node))
        {
            int ordinal = 0;
            foreach (var (key, mask) in node)
                for (ulong bits = mask; bits != 0; bits &= bits - 1)
                {
                    if (!types.Remove((key.Group, BitOperations.TrailingZeroCount(bits)), out string? kind)) return new();
                    int slot = result.Instances.Count;
                    groups[kind].Add(slot);
                    result.Instances.Add($"{node.Key},{ordinal++}", slot);
                }
        }
        if (types.Count != 0) return new();
        foreach (var (name, slots) in groups)
            if (slots.Count != 0) result.Groups.Add(name, slots.ToArray());
        return result;
    }
}
