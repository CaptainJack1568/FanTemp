// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using FanTemp.src.Core;
using FanTemp.src.SystemServices;

namespace FanTemp.src.UI;

// Display only. Keep the original names and IDs for matching, bindings and RPM.
internal static class FanLabels
{
    internal static string Port(string name) => name[(name.LastIndexOf('·') + 1)..].Trim();

    internal static string Model(string name)
    {
        int split = name.LastIndexOf('·');
        return split < 0 ? "" : name[..split].Trim();
    }

    internal static string DeviceGroup(FanDevice device)
    {
        if (!string.IsNullOrWhiteSpace(device.BoardModel)) return device.BoardModel.Trim();
        // Super I/O identifies a controller, not the motherboard model.
        if (device.Kind == HardwareType.SuperIO) return LanguageManager.T("Fan.Motherboard");
        string model = Model(device.Name);
        if (model.Length > 0) return model;
        return LanguageManager.T(device.Kind switch
        {
            HardwareType.Motherboard => "Fan.Motherboard",
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "Fan.Graphics",
            HardwareType.Cpu => "Fan.Processor",
            _ => "Fan.OtherDevice"
        });
    }

    internal static string Channel(FanDevice device) => $"{DeviceGroup(device)} · {Port(device.Name)}";

    internal static string Error(FanSnapshot snapshot) => Describe(snapshot.Error, snapshot.Fault);
    internal static string Waiting(FanSnapshot snapshot) => Describe(snapshot.Waiting?.Code, snapshot.Waiting);

    private static string Describe(string? code, FanFault? fault)
    {
        if (code == null) return "";
        string reason = LanguageManager.T(code);
        if (fault == null) return reason;

        string? source = fault.SensorName ?? fault.SensorId;
        if (source != null)
        {
            string sensor = Port(source);
            if (sensor.StartsWith("CPU ", StringComparison.OrdinalIgnoreCase) ||
                sensor.StartsWith("GPU ", StringComparison.OrdinalIgnoreCase)) source = sensor;
        }
        string? channel = fault.ChannelName ?? fault.ChannelId;
        if (source != null && channel != null) channel = Port(channel);
        if (source != null) reason += " · " + source;
        if (channel != null) reason += (source == null ? " · " : " → ") + channel;
        return reason;
    }

    internal static string TemperatureGroup(string model, FanSnapshot snapshot)
    {
        var board = snapshot.Devices.FirstOrDefault(d => (d.Kind == HardwareType.SuperIO || d.BoardModel != null)
            && Model(d.Name) == model);
        return board == null ? model : DeviceGroup(board);
    }

    internal static string Temperature(FanTemperature source, FanSnapshot snapshot)
    {
        string model = Model(source.Name);
        return model.Length == 0 ? source.Name : $"{TemperatureGroup(model, snapshot)} · {Port(source.Name)}";
    }
}
