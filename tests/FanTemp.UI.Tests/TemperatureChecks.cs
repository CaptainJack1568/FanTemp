// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using LibreHardwareMonitor.Hardware;
using FanTemp;
using FanTemp.src.SystemServices;

internal static class TemperatureChecks
{
    private static T Stub<T>(Dictionary<string, object?> values) where T : class
    {
        var instance = DispatchProxy.Create<T, FanSpeedChecks.ReadOnlyProxy>();
        ((FanSpeedChecks.ReadOnlyProxy)(object)instance).Values = values;
        return instance;
    }

    private static ISensor Temp(string name, float? value, SensorType type = SensorType.Temperature,
        string device = "cpu", int index = 0) =>
        Stub<ISensor>(new() { ["get_Name"] = name, ["get_SensorType"] = type, ["get_Value"] = value,
            ["get_Index"] = index, ["get_Identifier"] = new Identifier(device, "0", "temperature", index.ToString()) });

    private static IHardware Device(HardwareType kind, params ISensor[] sensors) => Stub<IHardware>(new()
    {
        ["get_Name"] = kind.ToString(), ["get_HardwareType"] = kind, ["get_Sensors"] = sensors,
        ["get_SubHardware"] = Array.Empty<IHardware>()
    });

    private static float? Cpu(params ISensor[] sensors)
    {
        var hw = new List<IHardware> { Device(HardwareType.Cpu, sensors) };
        var computer = Stub<IComputer>(new() { ["get_Hardware"] = hw });
        return new ComponentProcessor(computer).GetCpuTemp();
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (float? bad in new float?[] { null, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            check(SensorTemperature.Read(Temp("Raw", bad)) == null, "missing or nonfinite raw temperature");
        foreach (float value in new[] { -1f, 0f, 42.75f, 105f })
            check(SensorTemperature.Read(Temp("Raw", value)) == value, "fan preview preserves finite raw Celsius");
        check(SensorTemperature.Read(Temp("CPU Package", 3400, SensorType.Clock)) == null, "temperature type guard");

        var package = Temp("CPU Package", 63.75f);
        check(Cpu(Temp("P-Core #1", 81), Temp("Core Max", 81), package) == SensorTemperature.Read(package),
            "Intel package priority and unrounded agreement with the same fan sensor");
        check(Cpu(Temp("CPU Package", float.NaN), Temp("P-Core #1", 57), Temp("E-Core #2", 62),
            Temp("CPU Core #3", 59), Temp("Core Average", 94), Temp("CPU Core #3 Distance to TjMax", 93),
            Temp("CPU VRM", 92), Temp("CPU Graphics", 90)) == 62, "highest valid core when package unavailable");
        check(Cpu(Temp("Core (Tctl/Tdie)", 70), Temp("CCD1 (Tdie)", 86), Temp("CCDs Max (Tdie)", 88)) == 70 &&
            Cpu(Temp("Core (Tctl)", 85), Temp("Core (Tdie)", 65)) == 65, "AMD die temperatures exclude CCD summaries");
        check(Cpu(Temp("CPU Core #1", 0), Temp("Core Average", 17), Temp("CPU SoC", 40)) == null,
            "no valid CPU temperature");

        var little = Temp("E-Core #2", 81, index: 2);
        var processor = Device(HardwareType.Cpu, package, Temp("P-Core #1", 58, index: 1), little,
            Temp("Core Max", 81, index: 3), Temp("Core Average", 69, index: 4),
            Temp("Core #1 Distance to TjMax", 42), Temp("CPU Package", 3000, SensorType.Clock));
        var cpuOptions = SensorTemperature.Options(processor);
        check(cpuOptions.Count == 5 && cpuOptions.Single(o => o.Value == SensorTemperature.MaxCore).Label == "Core Max · 81 °C" &&
            cpuOptions.All(o => !o.Label.Contains("TjMax")), "one max core option, exclude offsets and non-temperature sensors");
        var highest = SensorTemperature.Select(processor, SensorTemperature.MaxCore);
        var chosen = SensorTemperature.Select(processor, cpuOptions.Single(o => o.Label.StartsWith("E-Core")).Value);
        check(SensorTemperature.Selected(highest) == 81 && SensorTemperature.Selected(chosen) == 81 &&
            Cpu(processor.Sensors) == 63.75f, "manual core and default alert use distinct temperature sources");
        ((FanSpeedChecks.ReadOnlyProxy)little).Values["get_Value"] = 96f;
        check(SensorTemperature.Selected(highest) == 96 && SensorTemperature.Selected(chosen) == 96,
            "cached bindings follow the latest per-core sample");
        ((FanSpeedChecks.ReadOnlyProxy)little).Values["get_Value"] = null;
        check(SensorTemperature.Selected(chosen) == null &&
            SensorTemperature.Options(processor).Any(o => o.Label == "E-Core #2 · --"),
            "missing manual temperature never switches to a different core");

        var map = new SensorMap();
        var core = Temp("GPU Core", 57.5f);
        map.SetGpu(Device(HardwareType.GpuNvidia, Temp("GPU Memory Junction", 92), Temp("GPU VR VDDC", 81),
            Temp("GPU Hot Spot", 74), core));
        var sensors = map.GetInternalMap();
        check(SensorTemperature.Gpu(sensors) == SensorTemperature.Read(core), "GPU core precedes hotspot");
        ((FanSpeedChecks.ReadOnlyProxy)core).Values["get_Value"] = 255f;
        check(SensorTemperature.Gpu(sensors) == null && SensorTemperature.Gpu(sensors, alert: true) == 74 &&
            Cpu(Temp("CPU Package", 255), Temp("Core #1", 57)) == 57, "discard invalid temperature sentinels");
        ((FanSpeedChecks.ReadOnlyProxy)core).Values["get_Value"] = null;
        check(SensorTemperature.Gpu(sensors) == null && SensorTemperature.Gpu(sensors, alert: true) == 74,
            "hotspot substitutes for an unavailable core only for the existing temperature alarm");
        var nvidia = Device(HardwareType.GpuNvidia, Temp("GPU Core", 50, device: "gpu-nvidia"),
            Temp("GPU Hot Spot", 77, device: "gpu-nvidia", index: 1),
            Temp("GPU Memory Junction", 92, device: "gpu-nvidia", index: 2));
        var memory = SensorTemperature.Options(nvidia).Single(o => o.Label.StartsWith("GPU Memory")).Value;
        var amd = Device(HardwareType.GpuAmd, Temp("GPU Memory Junction", 65, device: "gpu-amd", index: 2));
        check(SensorTemperature.Selected(SensorTemperature.Select(nvidia, memory)) == 92 &&
            SensorTemperature.Selected(SensorTemperature.Select(amd, memory)) == null,
            "matching sensor name and index on another GPU cannot replace the chosen input");
        map.SetGpu(Device(HardwareType.GpuAmd, Temp("GPU VR SoC", 72), Temp("GPU SoC", 54), Temp("GPU Memory", 61)));
        check(SensorTemperature.Gpu(map.GetInternalMap()) == null, "no VRM, SoC or memory substitution after GPU switch");
        var board = Temp("Motherboard", 34);
        var unnamed = Temp("Temperature #1", 37);
        check(SensorTemperature.BoardReading(Temp("Motherboard", 95)) == 95 &&
            SensorTemperature.BoardReading(Temp("System", 125)) == 125 &&
            SensorTemperature.BoardReading(Temp("System", 127)) == null &&
            SensorTemperature.Board([Temp("Temperature #1", 100)]) == null,
            "known hot board readings survive, floating inputs excluded on selection");
        check(SensorTemperature.Board([Temp("CPU", 70), Temp("System VRM", 63), Temp("PCH", 43), board]) == board &&
            SensorTemperature.Board([Temp("DIMM #1", 51), Temp("VRM", 61), unnamed]) == unnamed &&
            SensorTemperature.Board([Temp("Memory", 51), Temp("CPU MOS", 64)]) == null, "board sources exclude unrelated rails");
        var io = Device(HardwareType.SuperIO, unnamed);
        var motherboard = Device(HardwareType.Motherboard, board);
        ((FanSpeedChecks.ReadOnlyProxy)motherboard).Values["get_SubHardware"] = new[] { io };
        var computer = Stub<IComputer>(new() { ["get_Hardware"] = new List<IHardware> { processor, nvidia, motherboard } });
        const string legacy = "Temperature #1 [Motherboard]";
        var existing = HardwareScanner.BoardSources(computer, legacy).ToArray();
        check(existing.Length == 2 && existing.Single(o => o.Value == legacy).Sensor == unnamed,
            "retain an unambiguous SuperIO selection saved under the board name");
        ((FanSpeedChecks.ReadOnlyProxy)io).Values["get_Sensors"] =
            new[] { unnamed, Temp("Temperature #1", 66, device: "board", index: 3) };
        var changed = HardwareScanner.BoardSources(computer, legacy).Where(o => o.Sensor.Name == unnamed.Name).ToArray();
        check(changed.Length == 2 && changed.All(o => o.Value != legacy) &&
            changed[0].Value != changed[1].Value && changed[0].Name != changed[1].Name,
            "duplicate board names must not silently rebind a legacy selection");
        var disk = Device(HardwareType.Storage, Temp("Warning Temperature", 85), Temp("Temperature", 38.5f));
        check(SensorTemperature.Read(DiskManager.FindBestTempSensor(disk)) == 38.5f, "disk uses the measured Celsius value");
    }
}
