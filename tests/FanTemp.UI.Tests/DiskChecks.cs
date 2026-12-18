// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
using FanTemp;
using FanTemp.src.SystemServices;

internal static class DiskChecks
{
    public class Probe : DispatchProxy
    {
        public Dictionary<string, object?> Values = new();
        public int Updates;
        public bool Fail;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != "Update") return Values[method.Name];
            Updates++;
            if (Fail) throw new IOException("Drive offline");
            return null;
        }
    }

    static T Stub<T>(Dictionary<string, object?> values) where T : class
    {
        var instance = DispatchProxy.Create<T, Probe>();
        ((Probe)(object)instance).Values = values;
        return instance;
    }

    static ISensor Sensor(string name, SensorType kind, float value, int index = 0) => Stub<ISensor>(new()
    {
        ["get_Name"] = name, ["get_SensorType"] = kind, ["get_Value"] = value,
        ["get_Index"] = index, ["get_Identifier"] = new Identifier("nvme", "0", "temperature", index.ToString())
    });

    static IHardware Disk(string name, params ISensor[] sensors) => Stub<IHardware>(new()
    {
        ["get_Name"] = name, ["get_HardwareType"] = HardwareType.Storage, ["get_Sensors"] = sensors
    });

    public static void Run(Action<bool, string> check)
    {
        check(DiskManager.IsIdle((50, 120), (50, 120)) && !DiskManager.IsIdle((50, 120), (51, 120)) &&
            !DiskManager.IsIdle(null, (0, 0)) && !DiskManager.IsIdle(null, null),
            "only unchanged physical disk counters establish inactivity");
        check(DiskManager.Rate(200, 1400, 3000) == 400 && DiskManager.Rate(5, 5, 1200) == 0 &&
            DiskManager.Rate(99, 1, 100) == null && DiskManager.Rate(0, 10, 0) == null &&
            DiskManager.Rate(-1, 10, 100) == null && DiskManager.Rate(10, 20, 35_001) == null,
            "disk rate uses actual elapsed time, rejecting reset counters and invalid intervals");
        using var counters = new FanTemp.src.SystemServices.PerformanceCounterManager();
        static InstanceDataCollection Data(string counter, long a, long b)
        {
            var data = new InstanceDataCollection(counter);
            void Add(string key, long bytes) => ((System.Collections.IDictionary)data).Add(
                key.ToLowerInvariant(), new InstanceData(key, new CounterSample(bytes, 0, 0, 0, 0, 0, 0)));
            Add("10 F:", b);
            Add("1 C: D: E:", a);
            Add("_Total", a + b);
            return data;
        }
        var reads = Data("Disk Read Bytes/sec", 120, 600);
        var writes = Data("Disk Write Bytes/sec", 600, 500);
        check(DiskManager.SelectCounters("_Total", reads, writes) == (720L, 1100L) &&
              DiskManager.SelectCounters("1", reads, writes) == (120L, 600L) &&
              DiskManager.SelectCounters("10", reads, writes) == (600L, 500L),
            "multi-volume disks are counted once and disk 1 is distinct from disk 10");
        check(DiskManager.SelectCounters("_Total", reads, null) == (720L, null) &&
              DiskManager.SelectCounters("0", reads, writes) == (null, null),
            "a missing direction or device does not change the physical disk scope");
        check(counters.DiskRates(100, 200, 0) == (null, null) &&
              counters.DiskRates(500, null, 1000) == (400f, null) &&
              counters.DiskRates(500, 350, 2000) == (0f, null) &&
              counters.DiskRates(null, 450, 2500) == (null, 200f),
            "a missing total resets only that direction and never invents zero");
        check(counters.DiskRates(10, 500, 40_000) == (null, null) &&
              counters.DiskRates(30, 100, 41_000) == (20f, null) &&
              counters.DiskRates(40, 200, 42_000) == (10f, 100f),
            "total rates recover after suspension and counter reset without spanning the gap");
        var temp = Sensor("Temperature", SensorType.Temperature, 37);
        var first = Disk("First", Sensor("Read Rate", SensorType.Throughput, 500),
            Sensor("Write Rate", SensorType.Throughput, 1234), temp);
        var second = Disk("Second", Sensor("Warning Temperature", SensorType.Temperature, 90),
            Sensor("Composite Temperature", SensorType.Temperature, 41));
        var devices = new List<IHardware> { first, second };
        var computer = Stub<IComputer>(new() { ["get_Hardware"] = devices });
        var cfg = new Settings { AlertTempEnabled = true, AlertTempThreshold = 80 };
        var manager = new DiskManager();
        var a = (Probe)first;
        var b = (Probe)second;
        void Tick(long ms, bool speed = false) => manager.ProcessUpdate(computer, cfg, true, speed, ms);

        Tick(0);
        check(manager.GetValue("DISK.Temp") == 37 && manager.TemperatureSampled && manager.TargetChanged,
            "first disk temperature never uses write rate");
        check(cfg.LastAutoDisk == "First" && a.Updates == 1 && b.Updates == 0, "only update selected disk");
        for (int ms = 100; ms < 30_000; ms += 100) Tick(ms);
        check(!manager.TemperatureSampled && !manager.TargetChanged && a.Updates == 1 && b.Updates == 0 && manager.GetValue("DISK.Temp") == 37,
            "100ms polling uses cached temperature without a fresh sample");

        ((Probe)temp).Values["get_Value"] = 60f;
        Tick(30_000);
        check(a.Updates == 2 && manager.GetValue("DISK.Temp") == 60, "thirty second reading");
        Tick(34_999);
        check(a.Updates == 2 && !manager.TemperatureSampled, "a cached high reading cannot confirm an alert");
        Tick(35_000);
        check(a.Updates == 3 && manager.TemperatureSampled, "fresh high temperature check after five seconds");

        cfg.PreferredDisk = "Second";
        Tick(35_001);
        check(b.Updates == 1 && manager.GetValue("DISK.Temp") == 41 && manager.TargetChanged,
            "temperature-only disk, ignore warning limit and reset alert on switch");
        cfg.PreferredDisk = "";
        Tick(35_002);
        check(a.Updates == 3 && b.Updates == 1 && manager.GetValue("DISK.Temp") == 60 && manager.TargetChanged,
            "per-device cooldown on switching");
        cfg.PreferredDisk = "Absent";
        Tick(35_003);
        check(manager.GetValue("DISK.Temp") == null && b.Updates == 1 && a.Updates == 3, "missing preferred disk does not read another");
        cfg.PreferredDisk = "First";
        Tick(35_004, true);
        Tick(35_104, true);
        check(a.Updates == 5 && manager.GetValue("DISK.Read") == 500 && manager.GetValue("DISK.Write") == 1234,
            "preserve direct per-drive throughput");
        check(!manager.TemperatureSampled && manager.GetValue("DISK.Temp") == null, "speed alone does not consume a temperature");

        manager.ProcessUpdate(computer, cfg, false, false, 36_000);
        check(a.Updates == 5 && b.Updates == 1 && manager.GetValue("DISK.Temp") == null, "disabled storage requires no updates");
        cfg.PreferredDisk = "";
        devices.Remove(first);
        Tick(37_000);
        check(cfg.LastAutoDisk == "Second" && manager.GetValue("DISK.Temp") == 41 && b.Updates == 2, "disconnected automatic target");
        b.Fail = true;
        Tick(67_000);
        check(b.Updates == 3 && manager.TemperatureSampled && manager.GetValue("DISK.Temp") == null,
            "disk failure discards stale sample and leaves other devices running");
        b.Fail = false;
        Tick(96_999);
        check(b.Updates == 3 && !manager.TemperatureSampled && manager.GetValue("DISK.Temp") == null,
            "disk errors do not cause repeated probes");
        Tick(97_000);
        check(b.Updates == 4 && manager.GetValue("DISK.Temp") == 41, "recover disk after cooldown");

        var twin = Disk("Second", Sensor("Temperature", SensorType.Temperature, 52));
        b.Values["get_Identifier"] = new Identifier("hdd", "1");
        ((Probe)twin).Values["get_Identifier"] = new Identifier("hdd", "2");
        devices.Add(twin);
        var labels = HardwareScanner.ListAllDisks(computer);
        check(labels.Distinct().Count() == 2, "separate same-model drives");
        cfg.PreferredDisk = labels[1];
        Tick(98_000);
        check(manager.GetValue("DISK.Temp") == 52, "read the selected same-model disk");
        devices.Remove(twin);
        Tick(99_000);
        check(manager.GetValue("DISK.Temp") == null, "do not substitute a different same-model disk");

        var controller = Sensor("Temperature #2", SensorType.Temperature, 42, 1);
        var multi = Disk("Multi", Sensor("Critical Temperature", SensorType.Temperature, 89),
            Sensor("Composite Temperature", SensorType.Temperature, 66), controller);
        devices.Add(multi);
        var probe = (Probe)multi;
        var options = SensorTemperature.Options(manager.TemperatureDevice(computer, "Multi", ""));
        check(probe.Updates == 0 && options.Count == 2 && options.All(o => !o.Label.Contains("Critical")),
            "preview disk choices and exclude threshold fields without waking a drive");
        cfg.PreferredDisk = "Multi";
        cfg.PreferredDiskTemp = options.Single(o => o.Label.StartsWith("Temperature #2")).Value;
        Tick(100_000);
        check(manager.GetValue("DISK.Temp") == 42 && manager.AlertTemperature == 66 &&
            manager.TemperatureSampled && probe.Updates == 1, "manual disk temperature cannot suppress a hot composite alert");
        cfg.PreferredDiskTemp = "absent";
        Tick(100_100);
        check(manager.GetValue("DISK.Temp") == null && manager.AlertTemperature == 66 &&
            !manager.TemperatureSampled && probe.Updates == 1, "missing manual disk input leaves alarm cache intact");
        cfg.PreferredDiskTemp = "";
        Tick(100_200);
        check(manager.GetValue("DISK.Temp") == 66 && !manager.TemperatureSampled && probe.Updates == 1,
            "switch back to the automatic disk sensor using cached data");
        Tick(105_000);
        check(probe.Updates == 2 && manager.TemperatureSampled, "alarm recheck follows the default sensor");

        cfg.MonitorItems = [new() { Key = "DISK.Temp", VisibleInPanel = true }];
        Tick(105_100, true);
        check(manager.GetValue("DISK.Temp") == 66 && !manager.TemperatureSampled,
            "per-drive throughput updates do not count as new temperature measurements");
        devices.Add(first);
        cfg.PreferredDisk = "First";
        ((Probe)temp).Values.Remove("get_Value"); // Simulate a sensor failing after throughput was read.
        Tick(106_000, true);
        check(manager.GetValue("DISK.Temp") == null && manager.AlertTemperature == null &&
              manager.GetValue("DISK.Read") == 500 && manager.GetValue("DISK.Write") == 1234,
            "a failing temperature sensor does not erase this tick's valid disk rates");
        Tick(106_100, true);
        check(!manager.TemperatureSampled && manager.GetValue("DISK.Read") == 500 &&
              manager.GetValue("DISK.Write") == 1234, "temperature cooldown does not block throughput");
    }
}
