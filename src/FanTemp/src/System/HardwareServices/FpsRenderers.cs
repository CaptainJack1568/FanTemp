// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace FanTemp.src.SystemServices;

// A browser's rendering process can be a direct child of the window owner.
// Only inspect parentage when the focused window has no Presents of its own.
internal sealed class FpsRenderers
{
    private readonly HashSet<int> _children = [];
    private int _parent;
    private long _nextCheck;

    internal HashSet<int> ForWindow(int parent, long now)
    {
        if (_parent == parent && now < _nextCheck) return _children;
        _parent = parent;
        _nextCheck = now + 5000;
        _children.Clear();
        using var snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        if (snapshot.IsInvalid) return _children;
        var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
        if (!Process32FirstW(snapshot, ref entry)) return _children;
        string? owner = null;
        List<(int Pid, string Name)> candidates = [];
        do
        {
            if (entry.Pid == parent) owner = entry.Name;
            else if (entry.Parent == parent) candidates.Add((entry.Pid, entry.Name));
        } while (Process32NextW(snapshot, ref entry));
        // Being launched by Explorer, Steam or a terminal is not a rendering relationship.
        foreach (var child in candidates)
            if (string.Equals(child.Name, owner, StringComparison.OrdinalIgnoreCase))
                _children.Add(child.Pid);
        return _children;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size, Usage, Pid;
        public nint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
}
