using FanTemp.src.SystemServices.InfoService;

static class UptimeChecks
{
    public static void Run(Action<bool, string> check)
    {
        var now = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc);
        TimeSpan Min(int n) => TimeSpan.FromMinutes(n);
        (uint, DateTime) Boot(uint type, int ago) => (type, now - Min(ago));
        long Shown(int elapsed, params (uint, DateTime)[] events) =>
            SystemUptime.ElapsedMinutes(Min(elapsed), SystemUptime.CalculateOffset(Min(elapsed), now, events));

        const int previous = 3 * 24 * 60;
        check(Shown(420, Boot(0, 420), Boot(1, 600)) == 420, "restart includes time before login");
        check(Shown(240, Boot(0, 240)) == 240, "cold boot includes sleep");
        check(Shown(previous + 5, Boot(1, 5)) == 5, "quick shutdown and fast startup");
        check(Shown(previous + 12, Boot(1, 12)) == 12, "launch later than ten minutes");
        check(Shown(previous + 720, Boot(1, 720), Boot(1, 1000)) == 720, "use latest fast startup");
        check(Shown(previous + 240, Boot(2, 60), Boot(1, 240)) == 240, "four hours includes hibernation");
        check(Shown(240, Boot(2, 60), Boot(2, 120), Boot(0, 240)) == 240, "multiple resumes count from cold boot");
        check(Shown(71) == 71 && Shown(71, Boot(2, 10)) == 71, "missing log uses kernel elapsed time");
        check(Shown(71, Boot(9, 5), Boot(1, 60)) == 71, "unknown boot type stops lookup");
        check(Shown(71, Boot(1, -10)) == 71 && Shown(71, Boot(1, 120)) == 71, "invalid boot clock bounds");

        var offset = SystemUptime.CalculateOffset(Min(previous + 60), now, [Boot(1, 60)]);
        check(SystemUptime.ElapsedMinutes(Min(previous + 240), offset) == 240, "sleep counts without re-calibration");
        check(Shown(previous + 240, Boot(1, 240)) == 240, "reopen after sleep gives the same time");
        check(SystemUptime.ElapsedMinutes(Min(1), Min(2)) == 0, "never show negative time");
        check(SystemUptime.ElapsedMinutes(TimeSpan.FromSeconds(59), TimeSpan.Zero) == 0 &&
              SystemUptime.ElapsedMinutes(TimeSpan.FromSeconds(60), TimeSpan.Zero) == 1, "minute boundary");
        check(SystemUptime.Format(59, true) == "0时 59分" && SystemUptime.Format(60, true) == "1时 0分", "hours");
        check(SystemUptime.Format(1440, true) == "1天 0时 0分" &&
              SystemUptime.Format(1501, false) == "1d 1h 1m", "days and languages");
    }
}
