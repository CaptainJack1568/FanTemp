// SPDX-License-Identifier: GPL-3.0-only
using FanTemp.src.SystemServices;
using FanTemp;
using FanTemp.src.Core;
using LibreHardwareMonitor.Hardware;
using static FanSpeedChecks;
using ClockPoint = FanTemp.src.SystemServices.WindowsCpuCounters.ClockPoint;

internal static class CpuReadingChecks
{
    private static ISensor Signal(string name, SensorType type, float? value, int index = 0) => Stub<ISensor>(new()
    {
        ["get_Name"] = name, ["get_SensorType"] = type, ["get_Value"] = value, ["get_Index"] = index
    });

    private static void VoltageSources(Action<bool, string> check)
    {
        var map = new SensorMap();
        var volts = map.Voltages;
        var vcore = Signal("CPU Vcore", SensorType.Voltage, 0.78f);
        volts.Add(HardwareType.SuperIO, "Board", vcore);
        volts.Add(HardwareType.SuperIO, "Board", Signal("CPU VR VOUT", SensorType.Voltage, 0.82f));
        var fallback = Signal("CPU Core", SensorType.Voltage, 1.44f);
        volts.Add(HardwareType.Cpu, "Intel", fallback);
        var p = Signal("P-Core #1", SensorType.Voltage, 1.31f, 1);
        var e = Signal("E-Core #1", SensorType.Voltage, 0.96f, 2);
        var live = new Dictionary<string, object?> {
            ["get_Name"] = "Intel Core", ["get_HardwareType"] = HardwareType.Cpu,
            ["get_Sensors"] = new[] { p, e, fallback, Signal("Core #2", SensorType.Clock, 4200, 2),
                Signal("System Agent", SensorType.Voltage, 1.59f, 3), Signal("P-Core #4", SensorType.Voltage, 2.1f, 4) }
        };
        volts.TrackCpu(Stub<IHardware>(live));
        check(volts.Read() == (CpuVoltage.Source.Vid, 1.31f) && volts.Read("VID") == volts.Read(),
            "the current physical core maximum wins over the unpinned VID and the supply rails");
        check(volts.Read("Vcore") == (CpuVoltage.Source.Vcore, 0.78f) &&
              volts.Read("VOUT") == (CpuVoltage.Source.VrOut, 0.82f) && volts.Read("Core").Value == null,
            "manual voltage sources never borrow another reading");

        var item = new MonitorItemConfig { Key = "CPU.Voltage", VisibleInPanel = false, VisibleInTaskbar = true };
        var cfg = new Settings { PreferSystemCounters = false, MonitorItems = [item] };
        using var provider = new HardwareValueProvider(new Computer(), cfg, map, null!, null!, null!, null!, new());
        float? Capture()
        {
            provider.OnUpdateTickStarted();
            var frame = new Dictionary<string, float?>();
            provider.CaptureMetrics(frame, false);
            return frame["CPU.Voltage"];
        }
        check(Capture() == 1.31f && MetricLabelResolver.ResolveLabel(item) == "CPU VID" &&
              MetricLabelResolver.ResolveShortLabel(item) == "VID", "automatic VID uses the right panel and taskbar labels");
        live["get_Sensors"] = new[] { e, fallback };
        check(provider.GetValue("CPU.Voltage") == 1.31f && Capture() == 0.96f,
            "one shared voltage per tick, inactive core cannot leave a stale maximum");
        live["get_Sensors"] = new[] { fallback };
        check(Capture() == 1.44f, "use the CPU-wide VID only without per-core readings");
        ((ReadOnlyProxy)fallback).Values["get_Value"] = 0.01f;
        check(Capture() == 0.82f && MetricLabelResolver.ResolveShortLabel(item) == "VOUT",
            "automatic fallback shows its actual source");
        cfg.PreferredCpuVoltage = "VID";
        check(Capture() == null && MetricLabelResolver.ResolveLabel(item) == "CPU VID",
            "manual VID stays selected if all VID values are invalid");
        live["get_Sensors"] = new[] { Signal("CPU Core #1", SensorType.Voltage, 1.14f, 1) };
        check(Capture() == 1.14f, "uniform Intel cores are recognized after recovery");
        cfg.PreferredCpuVoltage = "Vcore";
        check(Capture() == 0.78f && MetricLabelResolver.ResolveLabel(item) == "CPU Vcore",
            "changing the preference takes effect with the next sample");
        item.UserLabel = "Custom";
        check(MetricLabelResolver.ResolveLabel(item) == "Custom", "keep a custom voltage caption");
        check(CpuVoltage.SupportsAmdCoreVid(0x17, 1) && CpuVoltage.SupportsAmdCoreVid(0x19, 0x5f) &&
              !CpuVoltage.SupportsAmdCoreVid(0x19, 0x60) && !CpuVoltage.SupportsAmdCoreVid(0x1a, 1),
            "do not apply the legacy AMD conversion to newer CPU families");
        var amd = new CpuVoltage();
        amd.TrackCpu(Stub<IHardware>(new() {
            ["get_Name"] = "AMD", ["get_HardwareType"] = HardwareType.Cpu,
            ["get_Sensors"] = new[] { Signal("Core #1 VID", SensorType.Voltage, 1.19f),
                Signal("Core #2 VID", SensorType.Voltage, 1.28f), Signal("Core #3 VID", SensorType.Voltage, 1.62f),
                Signal("SoC VID", SensorType.Voltage, 1.46f), Signal("Core #4", SensorType.Voltage, 1.42f, 4) }
        }));
        check(amd.Read() == (CpuVoltage.Source.Vid, 1.28f), "only valid AMD core VIDs enter the maximum");
    }

    private static ComponentProcessor Cpu(params ISensor[] sensors)
    {
        var cpu = Stub<IHardware>(new() { ["get_HardwareType"] = HardwareType.Cpu, ["get_Sensors"] = sensors });
        return new ComponentProcessor(Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { cpu } }));
    }

    private static byte[] TopologyRow(int relation, ulong mask, byte efficiency = 0, ushort group = 0, byte node = 0)
    {
        int offset = relation == 2 ? 40 : 32;
        var row = new byte[offset + 16];
        row[0] = (byte)relation;
        row[4] = (byte)row.Length;
        row[8] = relation == 2 ? (byte)3 : node;
        row[9] = efficiency;
        if (relation == 0) row[30] = 1;
        BitConverter.TryWriteBytes(row.AsSpan(offset), mask);
        BitConverter.TryWriteBytes(row.AsSpan(offset + 8), group);
        return row;
    }

    private static void ClockSources(Action<bool, string> check)
    {
        byte[] data = [
            .. TopologyRow(0, 0b0011, 1), .. TopologyRow(0, 0b0100), .. TopologyRow(0, 0b1000),
            .. TopologyRow(1, 0b1111, node: 7), .. TopologyRow(2, 0b0111)
        ];
        var hybrid = CpuClockTopology.Parse(data, true);
        var other = CpuClockTopology.Parse(data, false);
        check(!other.Groups.ContainsKey("LP") && other.Groups["E"].SequenceEqual([3, 4]),
            "L3 absence cannot identify LP E-cores on a different vendor");
        ClockPoint?[] previous = [new(8, 10, 10), new(0, 10, 10), new(1, 10, 10), new(2, 10, 10), new(3, 10, 10)];
        ClockPoint?[] current = [new(8, 2610, 11), new(0, 3110, 11), new(1, 3710, 11), new(2, 2110, 11), new(3, 1510, 11)];
        float? Read(string source) => WindowsCpuCounters.ClockValue(hybrid, source, current, previous);
        var choices = hybrid.Available(current);
        check(choices.SequenceEqual(["P", "E", "LP"]) && hybrid.Instances["7,3"] == 4 &&
            hybrid.Groups["P"].SequenceEqual([1, 2]), "offer only groups, including SMT siblings and Intel LP E-cores");
        check(Read("") == 2600 && Read("P") == 3400 && Read("E") == 2100 && Read("LP") == 1500 && Read("missing") == null,
            "automatic speed uses _Total, group speed averages the matching logical CPU readings");
        current[1] = null;
        current[3] = previous[3];
        check(Read("P") == 3700 && Read("E") == null && Read("") == 2600 && choices.Contains("E"),
            "ignore missing intervals without substituting another group or total");
        var single = CpuClockTopology.Parse([
            .. TopologyRow(0, 4), .. TopologyRow(0, 2, group: 1),
            .. TopologyRow(1, 4, node: 7), .. TopologyRow(6, 2, group: 1, node: 7)
        ], true);
        check(single.Groups.Count == 0 && single.Instances.Count == 1 &&
            CpuClockTopology.Parse(data.AsSpan(0, data.Length - 1), true).Groups.Count == 0,
            "single architecture and incomplete topology use only the system speed");
        current[2] = null;
        check(hybrid.Available(current).Length == 0, "do not offer an isolated efficiency group");
        current[3] = current[4] = null;
        check(hybrid.Available(current).Length == 0 && Read("") == 2600 && Read("P") == null &&
            WindowsCpuCounters.ClockValue(new CpuClockTopology(), null, current, previous) == 2600,
            "total-only counters and unknown topology preserve automatic speed");
        var nodes = CpuClockTopology.Parse([
            .. TopologyRow(0, 3, 1), .. TopologyRow(0, 12), .. TopologyRow(0, 1, 1, group: 1),
            .. TopologyRow(1, 3, node: 0), .. TopologyRow(1, 12, node: 4), .. TopologyRow(6, 1, group: 1, node: 4)
        ], false);
        check(nodes.Groups["E"].SequenceEqual([nodes.Instances["4,0"], nodes.Instances["4,1"]]) &&
            nodes.Groups["P"].Contains(nodes.Instances["4,2"]), "counter ordinals span groups and restart at NUMA boundaries");
    }

    public static void Run(Action<bool, string> check)
    {
        check(WindowsCpuCounters.BusyPercent(12_000_000_000, 8, 3_000_000_000, 1) == 50 &&
            WindowsCpuCounters.BusyPercent(6_000_000_000, 8, 3_000_000_000, 0.5) == 50,
            "idle cycle delta uses all logical processors and the real sampling interval");
        check(WindowsCpuCounters.BusyPercent(0, 1, 1e9, 1) == 100 &&
            WindowsCpuCounters.BusyPercent(1_000_000_000, 1, 1e9, 1) == 0 &&
            WindowsCpuCounters.BusyPercent(ulong.MaxValue, 8, 3e9, 1) == null &&
            WindowsCpuCounters.BusyPercent(0, 1, 0, 1) == null &&
            WindowsCpuCounters.BusyPercent(0, 1, 1e9, 120) == null,
            "true zero, busy, counter reset, missing TSC and suspended interval");
        var previous = new WindowsCpuCounters.ClockPoint(21, 400_000, uint.MaxValue - 4);
        var current = new WindowsCpuCounters.ClockPoint(21, 447_000, 5);
        check(current.Since(previous) == 4700 && current.Since(current) == null &&
            previous.Since(current) == null && (current with { Instance = 20 }).Since(previous) == null,
            "frequency numerator/base delta, 32-bit rollover, reset and instance change");
        byte[] layout = Convert.FromHexString(
            "7000000010000000010000000000000060000000200000000100000000000000" +
            "0000000006000000000000000000000040000000150000002000000002000000" +
            "5F0054006F00740061006C0000000000100000002100080018D2060000000000" +
            "10000000220004000500000000000000");
        var topology = new CpuClockTopology();
        var sample = new ClockPoint?[1];
        check(WindowsCpuCounters.DecodeClocks(layout, topology, sample) && sample[0] == current &&
            !WindowsCpuCounters.DecodeClocks(layout.AsSpan(0, 100), topology, sample), "read _Total only from the expected layout");
        topology.Instances.Add("0,1", 1);
        byte[] multi = [.. layout, .. layout.AsSpan(48)];
        multi[0] += 64;
        multi[16] += 64;
        multi[24] = 2;
        multi[52] = 1;
        System.Text.Encoding.Unicode.GetBytes("0,1\0").CopyTo(multi, 64);
        sample = new ClockPoint?[2];
        check(WindowsCpuCounters.DecodeClocks(multi, topology, sample) && sample[0] == current &&
            sample[1] == (current with { Instance = 1 }), "PCW instance names, not row numbers, determine each sample slot");
        layout[84] = 35;
        check(!WindowsCpuCounters.DecodeClocks(layout, topology, new ClockPoint?[2]), "reject unknown Windows counter IDs");
        ClockSources(check);
        VoltageSources(check);

        var package = Signal("CPU Package", SensorType.Power, 45);
        var cores = Signal("CPU Cores", SensorType.Power, 35);
        var power = Cpu(cores, Signal("CPU Package Power Limit", SensorType.Power, 150), package,
            Signal("CPU Package", SensorType.Temperature, 71));
        check(power.GetCpuPower() == 45, "package power precedes cores and excludes limits");
        foreach (float? invalid in new float?[] { null, 0, -1, float.NaN, float.PositiveInfinity, 601 })
        {
            ((ReadOnlyProxy)package).Values["get_Value"] = invalid;
            check(power.GetCpuPower() == 35, "invalid package power can use valid core power");
        }
        ((ReadOnlyProxy)cores).Values["get_Value"] = null;
        check(power.GetCpuPower() == null, "missing power cannot repeat the previous sample");
        check(Cpu(Signal("Package", SensorType.Power, 32)).GetCpuPower() == 32, "AMD package sensor");
        check(Cpu(Signal("CPU Package", SensorType.Power, 0)).GetCpuPower() == 0, "a zero energy delta is not missing");

        var load = Signal("CPU Total", SensorType.Load, 0);
        var utilization = Cpu(Signal("CPU Core #1 Thread #1", SensorType.Load, 20),
            Signal("CPU Core #1 Thread #2", SensorType.Load, 40), Signal("CPU Core #2", SensorType.Load, 0),
            Signal("CPU Core Max", SensorType.Load, 60), load);
        check(utilization.GetCpuLoad() == 0, "valid idle total wins over core samples");
        foreach (float? invalid in new float?[] { null, -1, float.NaN, float.NegativeInfinity, 101 })
        {
            ((ReadOnlyProxy)load).Values["get_Value"] = invalid;
            check(utilization.GetCpuLoad() == 20, "complete logical CPU load fallback");
        }
        check(Cpu(Signal("CPU Core #1", SensorType.Load, 10), Signal("CPU Core #2", SensorType.Load, 101))
            .GetCpuLoad() == null, "exclude incomplete logical CPU groups");

        var clocks = Cpu(Signal("Bus Speed", SensorType.Clock, 15), Signal("Core #1", SensorType.Clock, 350),
            Signal("Core #2", SensorType.Clock, 3850), Signal("Core #1 (Effective)", SensorType.Clock, 2),
            Signal("Cores (Average Effective)", SensorType.Clock, 18), Signal("Cores (Average)", SensorType.Clock, 3900));
        check(clocks.GetCpuClock() == 2100, "core mean keeps low MHz without scaling or mixed effective clocks");
        foreach (float? invalid in new float?[] { null, 0, float.NaN, 13000, float.PositiveInfinity })
            check(Cpu(Signal("P-Core #1", SensorType.Clock, 5100), Signal("E-Core #1", SensorType.Clock, invalid))
                .GetCpuClock() == null, "a single valid P-core cannot represent the whole processor");
        check(Cpu(Signal("P-Core #1", SensorType.Clock, 5100), Signal("E-Core #1", SensorType.Clock, 3200))
            .GetCpuClock() == 4150, "hybrid physical core MHz");
        check(Cpu(Signal("Cores (Average)", SensorType.Clock, 3700)).GetCpuClock() == 3700, "AMD average fallback");
        check(Cpu(Signal("Core #1", SensorType.Clock, 0), Signal("Core #2", SensorType.Clock, null))
            .GetCpuClock() == null, "no fabricated frequency");

        var v = new CpuVoltage();
        v.Add(HardwareType.Cpu, "AMD", Signal("SoC (SVI2 TFN)", SensorType.Voltage, 1.15f));
        check(v.Read().Value == null, "SoC voltage is not Vcore");
        v.Add(HardwareType.Cpu, "AMD", Signal("CPU Cores", SensorType.Voltage, 1.15f));
        check(v.Read() == (CpuVoltage.Source.Vid, 1.15f), "legacy AMD COFVID_STATUS is labelled as VID");
        v.Add(HardwareType.Cpu, "AMD", Signal("Core (SVI2 TFN)", SensorType.Voltage, 1.18f));
        check(v.Read() == (CpuVoltage.Source.Vid, 1.15f) && v.Read("Core") == (CpuVoltage.Source.Core, 1.18f),
            "AMD requested and measured core voltages remain separate");
    }
}
