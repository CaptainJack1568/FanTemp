// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using FanTemp;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.SystemServices;

internal static class GpuChecks
{
    static T Stub<T>(Dictionary<string, object?> values) where T : class
    {
        var instance = DispatchProxy.Create<T, FanSpeedChecks.ReadOnlyProxy>();
        ((FanSpeedChecks.ReadOnlyProxy)(object)instance).Values = values;
        return instance;
    }

    static ISensor Sensor(string name, float? value, SensorType type = SensorType.Load) => Stub<ISensor>(new()
    {
        ["get_Name"] = name, ["get_SensorType"] = type, ["get_Value"] = value
    });

    static IHardware Gpu(string name, HardwareType type, string id, params ISensor[] sensors) => Stub<IHardware>(new()
    {
        ["get_Name"] = name, ["get_HardwareType"] = type,
        ["get_Identifier"] = new Identifier([id, "0"]), ["get_Sensors"] = sensors
    });

    static void CheckSample(Action<bool, string> check)
    {
        var cfg = new Settings
        {
            PreferSystemCounters = false, ManualCalibration = new() { ["GPU.Clock"] = 1000 },
            MonitorItems = [
                new() { Key = "CPU.Clock", VisibleInPanel = true },
                new() { Key = "CPU.Load", VisibleInPanel = true },
                new() { Key = "GPU.Load", VisibleInPanel = true },
                new() { Key = "GPU.Clock", VisibleInPanel = false, VisibleInTaskbar = true },
                new() { Key = "GPU.Power", VisibleInPanel = false, VisibleInTaskbar = false }
            ]
        };
        var map = new SensorMap();
        var core = Sensor("GPU Core", 25);
        map.SetGpu(Gpu("Test", HardwareType.GpuNvidia, "gpu-nvidia", core, Sensor("GPU Core", 1500, SensorType.Clock)));
        object gate = new();
        using var provider = new HardwareValueProvider(new Computer(), cfg, map, null!, null!, null!, null!, gate);
        Dictionary<string, float?> Capture(bool all)
        {
            lock (gate)
            {
                provider.OnUpdateTickStarted();
                var frame = new Dictionary<string, float?>();
                provider.CaptureMetrics(frame, all);
                return frame;
            }
        }
        var first = Task.Run(() => Capture(false)).GetAwaiter().GetResult();
        ((FanSpeedChecks.ReadOnlyProxy)core).Values["get_Value"] = 0f;
        check(first["GPU.Load"] == 25 && provider.GetValue("GPU.Load") == 25 &&
            first["GPU.Clock"] == 1500 && cfg.ManualCalibration["GPU.Clock"] == 1000,
            "same tick reuses the captured reading without saving calibration on the worker");
        check(first["CPU.Clock"] == null && first["CPU.Load"] == null && !first.ContainsKey("GPU.Power"),
            "missing CPU values captured once and disabled metrics skipped");
        cfg.ShowTaskbar = true;
        cfg.HideMainForm = true;
        var taskbar = Capture(false);
        check(taskbar["GPU.Clock"] == 1500 && taskbar["GPU.Load"] == 0, "taskbar alone receives current samples");
        cfg.ShowTaskbar = false;
        cfg.HideMainForm = false;
        ((FanSpeedChecks.ReadOnlyProxy)core).Values["get_Value"] = 11f;
        check(Capture(false)["GPU.Load"] == 11, "panel alone receives current samples");
        cfg.HideMainForm = true;
        ((FanSpeedChecks.ReadOnlyProxy)core).Values["get_Value"] = 0f;
        var second = Capture(true);
        check(first["GPU.Load"] == 25 && second["GPU.Load"] == 0 && second.ContainsKey("GPU.Power"),
            "next tick accepts zero without changing the previous sample");
        map.Clear();
    }

    public static void Run(Action<bool, string> check)
    {
        CheckSample(check);
        using var unknown = new WindowsGpuEngines(null);
        check(unknown.Read() == null, "an unidentified adapter cannot use another GPU's activity");
        var nodes = new WindowsGpuEngines.EngineTotals(0x000000010000D1F3);
        const string adapter = "_luid_0x00000001_0x0000d1f3_phys_";
        string row = "pid_42" + adapter + "0_eng_3_engtype_VideoDecode";
        nodes.Add("pid_42_luid_0x00000000_0x0000D1F3_phys_0_eng_3_engtype_3D", 97);
        nodes.Add("pid_42_luid_0x00000001_0x0000D1F4_phys_0_eng_3_engtype_3D", 99);
        nodes.Add("pid_42" + adapter + "0_eng_bad_engtype_Copy", 81);
        nodes.Add(row, double.NaN);
        check(nodes.Busiest == null, "reject invalid readings and other adapter LUIDs");
        nodes.Add(row, 0);
        check(nodes.Busiest == 0, "idle process counters are valid");
        nodes.Add(row, 35);
        nodes.Add(row, 30);
        nodes.Add("pid_43" + adapter + "0_eng_3_engtype_VideoDecode", 42);
        nodes.Add("pid_43" + adapter + "0_eng_2_engtype_Compute_1", 50);
        nodes.Add("pid_43" + adapter + "1_eng_3_engtype_VideoDecode", 55);
        check(nodes.Busiest == 77, "sum unique processes on the same physical node only");
        nodes.Add(row, 80);
        check(nodes.Busiest == 100, "replacing a duplicate process reading cannot exceed 100 percent");
        nodes.Clear();
        check(nodes.Busiest == null, "no old node activity in a new sample");

        check(NvidiaPowerSamples.FormatPciBusId(1, 0) == "01:00.0" &&
              NvidiaPowerSamples.FormatPciBusId(38, (26u << 16) | 3u) == "26:1A.3",
            "NVIDIA PCI address distinguishes identical models by bus, device and function");
        check(NvidiaPowerSamples.FormatPciBusId(256, 0) == null &&
              NvidiaPowerSamples.FormatPciBusId(1, 32u << 16) == null &&
              NvidiaPowerSamples.FormatPciBusId(1, 8) == null &&
              NvidiaPowerSamples.FormatPciBusId(1, uint.MaxValue) == null,
            "NVIDIA rejects invalid PCI addresses instead of truncating fields");
        NvidiaPowerSamples.Sample[] watts =
        [
            new() { Timestamp = 99, Milliwatts = 90000 },
            new() { Timestamp = 101, Milliwatts = 46000 },
            new() { Timestamp = 102, Milliwatts = 47500 },
            new() { Timestamp = 103, Milliwatts = 0 },
            new() { Timestamp = 104, Milliwatts = uint.MaxValue }
        ];
        check(NvidiaPowerSamples.AverageWatts(watts, 100) == 46.75f &&
              NvidiaPowerSamples.AverageWatts(watts, 102) == null, "NVIDIA averages recent valid milliwatts only");
        var igpu = Gpu("AMD Radeon 780M Graphics", HardwareType.GpuAmd, "gpu-amd",
            Sensor("GPU Core", 0), Sensor("GPU Core", 42, SensorType.Temperature));
        var dgpu = Gpu("NVIDIA GeForce", HardwareType.GpuNvidia, "gpu-nvidia");
        var devices = new List<IHardware> { igpu };
        var computer = Stub<IComputer>(new() { ["get_Hardware"] = devices });
        check(HardwareScanner.ListAllGpuOptions(computer).Count == 1, "GPU initial adapter list");
        devices.Add(dgpu);
        check(HardwareScanner.ListAllGpuOptions(computer).Count == 2, "GPU list includes a late adapter");
        check(HardwareScanner.SelectGpu(computer, "") == dgpu, "GPU automatic selection prefers discrete");
        check(HardwareScanner.SelectGpu(computer, "/gpu-amd/0") == igpu, "GPU explicit selection wins");
        check(HardwareScanner.SelectGpu(computer, "missing") == dgpu, "GPU removed preference falls back to auto");

        var arc = Gpu("Intel Arc Graphics", HardwareType.GpuIntel, "gpu-intel-integrated");
        var rx = Gpu("AMD Radeon RX 7600", HardwareType.GpuAmd, "gpu-amd");
        check(HardwareRules.GetHwPriority(arc) > HardwareRules.GetHwPriority(rx) &&
            HardwareRules.ShouldUseSharedMemory(arc), "GPU integrated Arc below Radeon RX");
        check(!HardwareRules.IsDiscreteArc("Intel Arc 140V") && HardwareRules.IsDiscreteArc("Intel Arc B580"),
            "GPU Arc integrated and discrete names");

        var map = new SensorMap();
        map.SetGpu(igpu);
        map.SetGpu(dgpu);
        check(!map.TryGetSensor("GPU.Temp", out _) && !map.TryGetSensor("GPU.Load", out _),
            "GPU change clears missing metrics from previous adapter");
        var core = Sensor("GPU Core", null);
        var d3d = Sensor("D3D 3D", 78);
        ((FanSpeedChecks.ReadOnlyProxy)dgpu).Values["get_Sensors"] = new[] { d3d, core };
        check(!map.RefreshGpuSensors(igpu) && map.RefreshGpuSensors(dgpu), "GPU maps delayed sensors on first update");
        check(map.GpuReadings.Load == 78, "same adapter D3D load");
        var coreValues = ((FanSpeedChecks.ReadOnlyProxy)core).Values;
        coreValues["get_Value"] = 0f;
        check(map.GpuReadings.Load == 78 && !map.RefreshGpuSensors(dgpu),
            "zero core utilization does not hide a busy Windows engine");
        coreValues["get_Value"] = 87f;
        check(map.GpuReadings.Load == 87, "higher driver core load counts without summing");
        coreValues["get_Value"] = float.NaN;
        check(map.GpuReadings.Load == 78, "invalid driver load falls back to Windows");
        ((FanSpeedChecks.ReadOnlyProxy)d3d).Values["get_Value"] = 101f;
        check(map.GpuReadings.Load == null, "invalid loads are missing");
        var clock = Sensor("GPU Core", 210, SensorType.Clock);
        var engine = Sensor("D3D Video Decode", 71);
        using var sample = new GpuTelemetry([Sensor("GPU Memory", 405, SensorType.Clock),
            Sensor("GPU Shader", 1500, SensorType.Clock), Sensor("GPU Memory Controller", 94),
            Sensor("D3D 3D", 5), Sensor("GPU Core", 6), engine, clock]);
        check(sample.Load == 71 && sample.Clock == 210 && sample.ReadMemory(false) == (null, 0f),
            "busiest engine and low-power clock, no memory controller as VRAM usage");
        ((FanSpeedChecks.ReadOnlyProxy)clock).Values["get_Value"] = 1777f;
        check(sample.Clock == 1777, "active core clock without a remap");
        ((FanSpeedChecks.ReadOnlyProxy)clock).Values["get_Value"] = float.NaN;
        check(sample.Clock == null, "shader and memory clocks never stand in for missing graphics clock");
        using var idle = new GpuTelemetry([Sensor("GPU Core", 0), Sensor("GPU Memory", 44)]);
        check(idle.Load == 0 && idle.ReadMemory(false) == (null, 0f), "memory activity is not capacity");
        foreach (var name in new[] { "GPU Render/Compute", "GPU Media", "GPU Video Engine" })
        {
            using var busy = new GpuTelemetry([Sensor(name, 62), Sensor("GPU Core", 7), Sensor("GPU Bus", 98)]);
            check(busy.Load == 62, $"include {name}, exclude bus activity");
        }
        using var vram = new GpuTelemetry([Sensor("D3D Dedicated Memory Used", 1024, SensorType.SmallData),
            Sensor("GPU Memory Used", 2048, SensorType.SmallData), Sensor("GPU Memory Total", 8192, SensorType.SmallData),
            Sensor("D3D Shared Memory Used", 512, SensorType.SmallData), Sensor("D3D Shared Memory Total", 4096, SensorType.SmallData)]);
        check(vram.ReadMemory(false) == (12.5f, 8f) && vram.ReadMemory(true) == (12.5f, 4f),
            "dedicated WDDM residency uses local capacity, shared memory uses its own capacity");
        using var vendor = new GpuTelemetry([Sensor("GPU Memory Used", 2048, SensorType.SmallData),
            Sensor("GPU Memory Total", 8192, SensorType.SmallData), Sensor("D3D Shared Memory Used", 128, SensorType.SmallData)]);
        check(vendor.ReadMemory(false) == (25f, 8f), "vendor fallback excludes shared memory");
        check(HardwareValueProvider.ReadRam(new()
        {
            ["MEM.Used"] = Sensor("Memory Used", 768, SensorType.Data),
            ["MEM.Available"] = Sensor("Memory Available", 262144, SensorType.SmallData)
        }) == (75f, 1024f), "memory units follow the hardware type even on a 1 TiB machine");
        check(PerformanceCounterManager.PhysicalMemory(16UL << 30, 4UL << 30) == (75f, 16f) &&
              PerformanceCounterManager.PhysicalMemory(0, 0).Percent == null &&
              PerformanceCounterManager.PhysicalMemory(10, 11).Percent == null, "Windows memory uses measured physical totals");

        var package = Sensor("GPU Package", 61, SensorType.Power);
        var coreVoltage = Sensor("GPU Core Voltage", 0.975f, SensorType.Voltage);
        map.SetGpu(Gpu("GeForce", HardwareType.GpuNvidia, "gpu-nvidia",
            Sensor("GPU Board Power", 99), Sensor("GPU Power", 84),
            Sensor("GPU Power Limit", 250, SensorType.Power), Sensor("GPU Board Power Target", 200, SensorType.Power),
            Sensor("GPU Memory", 1.35f, SensorType.Voltage), Sensor("GPU SoC", 1.1f, SensorType.Voltage),
            Sensor("GPU Core", 0), package, coreVoltage));
        check(map.GpuReadings.Power == 61 && map.GpuReadings.Voltage == 0.975f,
            "GPU package watts and core volts exclude load percentages, limits and memory rails");
        ((FanSpeedChecks.ReadOnlyProxy)package).Values["get_Value"] = 0f;
        ((FanSpeedChecks.ReadOnlyProxy)coreVoltage).Values["get_Value"] = 0f;
        check(map.GpuReadings.Power == null && map.GpuReadings.Voltage == null,
            "GPU zero-only readings are unavailable even when idle");

        var total = Sensor("GPU Total", 59, SensorType.Power);
        map.SetGpu(Gpu("Arc", HardwareType.GpuIntel, "gpu-intel",
            Sensor("GPU Package", 41, SensorType.Power), total, Sensor("GPU Core", 0.85f, SensorType.Voltage)));
        check(map.GpuReadings.Power == 59 && map.GpuReadings.Voltage == 0.85f,
            "GPU total precedes package independently of enumeration order");
        foreach (float? bad in new float?[] { null, 0, -1, float.NaN, float.PositiveInfinity, 1201 })
        {
            ((FanSpeedChecks.ReadOnlyProxy)total).Values["get_Value"] = bad;
            check(map.GpuReadings.Power == 41, "GPU invalid total falls back to valid package watts");
        }
        check(GpuTelemetry.UnverifiedAmdPower(@"PCI\VEN_1002&DEV_13c0&REV_C1") &&
            GpuTelemetry.UnverifiedAmdPower(@"PCI\VEN_1002&DEV_164E") &&
            !GpuTelemetry.UnverifiedAmdPower("PCI_VEN_1002&DEV_13C1\0&DEV_164E"),
            "match only exact, unverified AMD device IDs");
        map.SetGpu(Gpu("AMD Radeon 780M Graphics", HardwareType.GpuAmd, "gpu-amd",
            Sensor("GPU Core", 4, SensorType.Power), Sensor("GPU Package", 54, SensorType.Power)));
        check(map.GpuReadings.Power == 4, "integrated graphics must exclude CPU package power");
        map.SetGpu(Gpu("Radeon", HardwareType.GpuAmd, "gpu-amd", Sensor("GPU PPT", 42, SensorType.Power)));
        check(map.GpuReadings.Power == null, "unknown Radeon package power scope");
        map.SetGpu(Gpu("AMD Radeon RX 7600", HardwareType.GpuAmd, "gpu-amd",
            Sensor("GPU Core", 0, SensorType.Power), Sensor("GPU SoC", 8, SensorType.Power),
            Sensor("GPU PPT Limit", 230, SensorType.Power), Sensor("GPU PPT", 42, SensorType.Power),
            Sensor("GPU Package", 54, SensorType.Power), Sensor("GPU Core", float.NaN, SensorType.Voltage)));
        check(map.GpuReadings.Power == 54 && map.GpuReadings.Voltage == null,
            "GPU package precedes PPT and core, no voltage carried over from another adapter");
        var ppt = Sensor("GPU PPT", 47, SensorType.Power);
        map.SetGpu(Gpu("AMD Radeon RX 7600", HardwareType.GpuAmd, "gpu-amd",
            Sensor("GPU SoC", 9, SensorType.Power), Sensor("GPU Core", 36, SensorType.Power), ppt,
            Sensor("GPU SoC", 1.12f, SensorType.Voltage), Sensor("GPU Core", 0.93f, SensorType.Voltage)));
        check(map.GpuReadings.Power == 47 && map.GpuReadings.Voltage == 0.93f,
            "Radeon reports current PPT and core voltage independently of the SoC rail");
        ((FanSpeedChecks.ReadOnlyProxy)ppt).Values["get_Value"] = null;
        check(map.GpuReadings.Power == 36, "Radeon falls back to core power when PPT is missing");
        map.SetGpu(arc);
        check(map.GpuReadings.Power == null && map.GpuReadings.Voltage == null, "GPU missing measurements stay unavailable");
        ((FanSpeedChecks.ReadOnlyProxy)arc).Values["get_Sensors"] = new[]
        {
            Sensor("GPU Power", 0.25f, SensorType.Power), Sensor("GPU Core", 0.7f, SensorType.Voltage)
        };
        check(map.RefreshGpuSensors(arc) && map.GpuReadings.Power == 0.25f && map.GpuReadings.Voltage == 0.7f,
            "Intel integrated GPU maps delayed low-power and core voltage samples");
        map.GpuReadings.RefreshEngines(arc, monitorLoad: false, sleeping: true);
        check(map.GpuReadings.Sleeping && map.GpuReadings.Power == null && map.GpuReadings.Voltage == null &&
              map.GpuReadings.ReadMemory(true) == (null, 0f), "sleeping adapter cannot replay old readings");
        map.GpuReadings.RefreshEngines(arc, monitorLoad: false, sleeping: false);
        check(map.GpuReadings.Power == 0.25f && map.GpuReadings.Voltage == 0.7f,
            "adapter resumes with the current telemetry");
    }
}
