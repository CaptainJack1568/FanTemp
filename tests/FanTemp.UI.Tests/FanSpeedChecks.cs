// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.SystemServices;

static class FanSpeedChecks
{
    public class ReadOnlyProxy : DispatchProxy
    {
        public Dictionary<string, object?> Values = new();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Values[method!.Name];
    }

    internal static T Stub<T>(Dictionary<string, object?> values) where T : class
    {
        var instance = DispatchProxy.Create<T, ReadOnlyProxy>();
        ((ReadOnlyProxy)(object)instance).Values = values;
        return instance;
    }

    static ISensor Fan(string name, float? rpm) => Stub<ISensor>(new()
    {
        ["get_Name"] = name, ["get_SensorType"] = SensorType.Fan, ["get_Value"] = rpm
    });

    static ISensor Output(string name, string device, string index, float? percent = null) => Stub<ISensor>(new()
    {
        ["get_Name"] = name, ["get_SensorType"] = SensorType.Control,
        ["get_Value"] = percent,
        ["get_Identifier"] = new Identifier(new[] { device, "control", index })
    });

    static IHardware Device(string name, HardwareType type, ISensor[] sensors, params IHardware[] children)
        => Stub<IHardware>(new()
        {
            ["get_Name"] = name, ["get_HardwareType"] = type,
            ["get_Sensors"] = sensors, ["get_SubHardware"] = children
        });

    public static void Run(Action<bool, string> check)
    {
        check(FanSpeed.ToRpm(null) == null && FanSpeed.ToRpm(0) == 0, "unavailable vs stopped fan");
        check(FanSpeed.ToRpm(714.2f) == 714 && FanSpeed.ToRpm(714.8f) == 715, "rounded RPM");
        foreach (float value in new[] { -1f, 65535f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MaxValue })
            check(FanSpeed.ToRpm(value) == null, $"invalid RPM {value}");

        var chip = Device("Chip", HardwareType.SuperIO, [
            Fan("Fan #1", 998.6f), Output("Fan #1", "chip", "0"),
            Fan("Fan #2", 0), Output("Fan #2", "chip", "1"), Output("Fan #2", "chip", "2"),
            Fan("Fan #3", 700), Fan("Fan #3", 800), Output("Fan #3", "chip", "3")
        ]);
        var board = Device("Board", HardwareType.Motherboard, [Fan("Fan #1", null), Output("Other", "board", "0")], chip);
        var gpu = Device("GPU", HardwareType.GpuNvidia, [Output("Fan #1", "gpu", "0"), Fan("Fan #1", 600)]);
        var sample = new FanReadings();
        sample.Collect(board);
        sample.Collect(gpu);
        var speeds = sample.Channels;
        check(speeds.Count == 6, "one reading per fan including child hardware");
        check(speeds.Contains(new("Board · Fan #1", null, null, true)), "no cross-device or differently named match");
        check(speeds.Contains(new("Chip · Fan #1", 999, "LHM/Control/chip/control/0", true)), "unique SuperIO pair");
        check(speeds.Contains(new("Chip · Fan #2", 0, null, true)), "duplicate controls stay unpaired");
        check(speeds.Count(s => s.Name == "Chip · Fan #3" && s.ControlId == null) == 2, "duplicate fans stay unpaired");
        check(speeds.Contains(new("GPU · Fan #1", 600, "LHM/Control/gpu/control/0", false)), "independent GPU fan");
        sample = new FanReadings();
        speeds = sample.Channels;
        sample.Collect(Device("Chip", HardwareType.SuperIO, [
            Fan("Fan #1", 1012), Output("Fan #1", "chip", "0", 53.7f),
            Output("Fan #2", "chip", "1", 0), Output("Fan #3", "chip", "2", 100),
            Output("Fan #4", "chip", "3", float.NaN), Output("Fan #5", "chip", "4", -1),
            Output("Fan #6", "chip", "5", 101), Output("Fan #7", "chip", "6", float.PositiveInfinity)
        ]));
        check(speeds.Count == 3, "ignore invalid control values");
        check(speeds[0] is { Rpm: 1012, ControlPercent: 54 }, "independent tachometer and reported duty");
        check(speeds[1] is { Rpm: null, ControlPercent: 0 } && speeds[2].ControlPercent == 100, "duty without a tachometer including zero");

        var tach = Fan("Fan #2", 1031.1f);
        var pwm = Output("Fan #2", "nct", "1", 43);
        var stopped = Fan("Fan #1", 0);
        var nct = Device("Nuvoton", HardwareType.SuperIO, [stopped, tach, pwm]);
        var asus = Device("ASUS B760M-D3H D4", HardwareType.Motherboard, [], nct);
        var machine = Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { asus, gpu } });
        var cfg = new FanTemp.Settings();
        var map = new Dictionary<string, ISensor>();
        var inputs = FanMapper.ScanAndMapFans(machine, cfg, map);
        check(!HardwareMonitor.NeedsBoardRetry(machine.Hardware) &&
            HardwareMonitor.NeedsBoardRetry([Device("Board", HardwareType.Motherboard, []), gpu]) &&
            !HardwareMonitor.NeedsBoardRetry([gpu]), "only retry a missing motherboard Super I/O chip");
        var first = new FanReadings();
        first.Collect(asus);
        ((ReadOnlyProxy)tach).Values["get_Value"] = 1290.9f;
        first.ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map.Count == 1 && map["CPU.Fan"] == tach, "sole spinning motherboard header is CPU display candidate");
        first.Bind("CPU.Fan", map["CPU.Fan"]);
        first.Bind("GPU.Fan", pwm);
        first.AddInputs(inputs, map);
        check(first.Sources.Count == 2 && first.Sources[0] is { Name: "Fan #1", Rpm: 0, Role: null } &&
            first.Sources[1] is { Name: "Fan #2", Rpm: 1031, Role: "CPU.Fan" } &&
            first.Sources[1].Value == "Fan #2 [ASUS B760M-D3H D4]",
            "selector uses the panel sample including idle ports, excluding GPU and PWM");
        check(first.Get("CPU.Fan") == 1031 && first.Get(tach) == 1031 &&
            first.Channels.Single(x => x.ControlId != null).Rpm == 1031, "one sample for panel, hardware details and control");
        check(first.Get("GPU.Fan") == null, "a control percentage can never become RPM");
        var next = new FanReadings();
        next.Bind("CPU.Fan", tach);
        next.Collect(asus);
        check(next.Get("CPU.Fan") == 1291 && next.Channels.Single(x => x.ControlId != null).Rpm == 1291,
            "a new RPM sample advances all displays together");
        cfg.PreferredCpuFan = "Fan #1 [ASUS B760M-D3H D4]";
        map.Clear();
        FanMapper.ScanAndMapFans(machine, cfg, map);
        check(map["CPU.Fan"] == stopped, "honour a manually selected stopped Super I/O header");
        ((ReadOnlyProxy)stopped).Values["get_Value"] = 3550f;
        cfg.PreferredCpuFan = "";
        map.Clear();
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map.Count == 0, "multiple generic fan headers cannot identify CPU or pump by RPM");
        cfg.PreferredCaseFan = "Fan #1 [ASUS B760M-D3H D4]";
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map["CASE.Fan"] == stopped && map["CPU.Fan"] == tach, "manual case selection reserves the channel");
        cfg.PreferredCaseFan = "Fan #3 [missing]";
        map.Clear();
        FanMapper.ScanAndMapFans(machine, cfg, map);
        check(!map.ContainsKey("CASE.Fan"), "an unavailable case input never falls back to another channel");

        var twin = Fan("Fan #1", 755);
        ((ReadOnlyProxy)stopped).Values["get_Identifier"] = new Identifier("nct", "fan", "1");
        ((ReadOnlyProxy)twin).Values["get_Identifier"] = new Identifier("other", "fan", "1");
        ((ReadOnlyProxy)asus).Values["get_SubHardware"] =
            new[] { nct, Device("Second", HardwareType.SuperIO, [twin]) };
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map);
        check(inputs.Select(f => f.Value).Distinct().Count() == 3, "same-name headers on different chips remain distinct");
        cfg.PreferredCaseFan = inputs.Single(f => f.Sensor == twin).Value;
        map.Clear();
        FanMapper.ScanAndMapFans(machine, cfg, map);
        check(map["CASE.Fan"] == twin, "duplicate label still binds the selected header");

        var late = Fan("Fan #2", null);
        var idle = Fan("Fan #1", 0);
        var headers = Device("Board", HardwareType.SuperIO, [idle, late, Fan("Chipset Fan", 1000)]);
        var cooler = Device("USB", HardwareType.Cooler, [Fan("Fan #1", 1500)]);
        machine = Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { headers, cooler } });
        cfg = new FanTemp.Settings();
        map.Clear();
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(!map.ContainsKey("CPU.Fan"), "no CPU assignment from USB or chipset fans");
        ((ReadOnlyProxy)late).Values["get_Value"] = 937f;
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map["CPU.Fan"] == late, "resolve a header that began reporting after startup");
        ((ReadOnlyProxy)idle).Values["get_Value"] = 1250f;
        ((ReadOnlyProxy)late).Values["get_Value"] = 0f;
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map["CPU.Fan"] == late, "a stopped automatic candidate never moves to another port");
        map.Clear();
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map, late);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map["CPU.Fan"] == late, "same board binding survives an unrelated sensor remap");
        map.Clear();
        cfg.PreferredCpuFan = "Fan #3 [offline]";
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map, late);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(!map.ContainsKey("CPU.Fan"), "never replace an unavailable manual CPU header");
        var named = Fan("CPU_FAN", 0);
        ((ReadOnlyProxy)headers).Values["get_Sensors"] = new[] { idle, late, named };
        cfg.PreferredCpuFan = "";
        inputs = FanMapper.ScanAndMapFans(machine, cfg, map, late);
        new FanReadings().ResolveCpuFan(inputs, map, cfg.PreferredCpuFan);
        check(map["CPU.Fan"] == named, "firmware CPU label takes priority over RPM");
    }
}
