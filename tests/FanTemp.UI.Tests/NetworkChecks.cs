// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using FanTemp.src.SystemServices;

internal static class NetworkChecks
{
    public static void Run(Action<bool, string> check)
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var vpn = Guid.NewGuid();
        check(NetworkManager.AdapterId($"/nic/%7B{first}%7D") == first &&
              NetworkManager.AdapterId($"/nic/{second:B}") == second &&
              NetworkManager.AdapterId("missing") == null, "manual LHM adapter identifiers");

        var rates = new NetworkRates();
        void Add(ulong index, Guid id, ulong up, ulong down, byte flags = 1, uint status = 1,
            uint type = 6, Guid? selected = null) =>
            rates.Add(new NetworkRates.Row { Luid = index, Id = id, Sent = up, Received = down,
                Flags = flags, Status = status, Type = type }, selected);
        NetworkRates.Sample? Tick(int second) => rates.Complete(second * Stopwatch.Frequency);
        void PhysicalAndVirtual(ulong up, ulong down)
        {
            Add(1, first, up, down, type: 71);
            Add(2, second, up * 2, down * 2);
            Add(3, vpn, up, down, flags: 0);
            Add(4, vpn, up, down, flags: 3);
            Add(5, vpn, up, down, status: 2);
            Add(6, vpn, up, down, type: 24);
        }

        PhysicalAndVirtual(100, 200);
        check(Tick(1) == null, "the first sample only establishes a baseline");
        PhysicalAndVirtual(110, 220);
        var result = Tick(3);
        check(result is { Sent: 30, Received: 60, Upload: 15, Download: 30 },
            "sum physical Wi-Fi and Ethernet, excluding VPN, filter duplicates, offline and loopback");
        Add(2, second, 220, 440);
        Add(2, second, 220, 440);
        check(Tick(4) is { Upload: 0, Download: 0 }, "removed interfaces cannot subtract traffic and idle is zero");
        Add(2, second, 12, 450);
        Add(1, first, 1_000_000, 2_000_000);
        check(Tick(5) is { Sent: 0, Received: 10 }, "independent counter resets and reconnected adapters");
        Add(2, first, 22222, 33333);
        check(Tick(6) == null, "a reused LUID with a different interface GUID needs a baseline");
        Add(2, first, 22223, 33334);
        check(Tick(42) == null, "a long pause does not produce a speed spike");
        Add(2, first, 22223 + (15UL << 30), 34358);
        check(Tick(44) is { Sent: 15L * 1024 * 1024 * 1024, Download: 512 },
            "64-bit deltas use time between successful samples");
        check(Tick(45) == null, "no connected interface is missing, not measured idle");

        rates.Clear();
        Add(1, first, 10, 10, selected: vpn);
        Add(3, vpn, 10, 10, flags: 0, selected: vpn);
        check(Tick(46) == null, "new source always starts fresh");
        Add(1, first, 999, 999, selected: vpn);
        Add(3, vpn, 30, 20, flags: 0, selected: vpn);
        check(Tick(47) is { Upload: 20, Download: 10 }, "explicit virtual adapter excludes its physical carrier");
        Add(1, first, 1000, 1000, selected: vpn);
        check(Tick(48) == null, "no fallback to a different adapter on disconnect");
    }
}
