using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Security;

namespace FanTemp.src.SystemServices.InfoService;

// The Windows tick counter includes sleep and hibernation, and can span several
// Fast Startups. Subtract the portion before the latest power-on exactly once.
internal static class SystemUptime
{
    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();

    internal static TimeSpan Elapsed() => TimeSpan.FromMilliseconds((long)GetTickCount64());

    // System log, newest first. Kernel-Boot 27 has a typed BootType field
    // in every supported version, independent of the Windows display language.
    private static IEnumerable<(uint Type, DateTime StartUtc)> RecentBoots()
    {
        const string filter = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27]]";
        var query = new EventLogQuery("System", PathType.LogName, filter) { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        while (true)
        {
            using var entry = reader.ReadEvent();
            if (entry == null || entry.Properties.FirstOrDefault()?.Value is not uint type ||
                entry.TimeCreated is not DateTime boot) yield break;
            yield return (type, boot.ToUniversalTime());
        }
    }

    internal static TimeSpan ReadOffset()
    {
        try
        {
            return CalculateOffset(Elapsed(), DateTime.UtcNow, RecentBoots());
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or SecurityException)
        {
            return TimeSpan.Zero;
        }
    }

    internal static TimeSpan CalculateOffset(TimeSpan elapsed, DateTime utcNow,
        IEnumerable<(uint Type, DateTime StartUtc)> newestFirst)
    {
        foreach (var (type, start) in newestFirst)
        {
            if (type == 2) continue; // Resume preserves the original power-on.
            if (type != 1 || start > utcNow) break; // Full boot or unknown record.
            TimeSpan sinceBoot = utcNow - start;
            return elapsed > sinceBoot ? elapsed - sinceBoot : TimeSpan.Zero;
        }
        return TimeSpan.Zero;
    }

    internal static long ElapsedMinutes(TimeSpan elapsed, TimeSpan offset) =>
        Math.Max(0L, (elapsed - offset).Ticks / TimeSpan.TicksPerMinute);

    internal static string Format(long minutes, bool chinese)
    {
        var elapsed = TimeSpan.FromMinutes(minutes);
        string days = elapsed.Days == 0 ? "" : chinese ? $"{elapsed.Days}天 " : $"{elapsed.Days}d ";
        return days + (chinese ? $"{elapsed.Hours}时 {elapsed.Minutes}分" : $"{elapsed.Hours}h {elapsed.Minutes}m");
    }
}
