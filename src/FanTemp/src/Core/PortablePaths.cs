using System;
using System.IO;

namespace FanTemp;

internal static class PortablePaths
{
    // Resolve from the executable even when launched from a shortcut or a different working directory.
    internal static readonly string DataDirectory = Path.Combine(AppContext.BaseDirectory, "data");
    internal static readonly string Settings = Path.Combine(DataDirectory, "settings.json");
    internal static readonly string HardwareHistory = Path.Combine(DataDirectory, "HardwareHistory.json");
    internal static readonly string TrafficHistory = Path.Combine(DataDirectory, "TrafficHistory.json");
    internal static readonly string ErrorLog = Path.Combine(DataDirectory, "FanTemp_Error.log");
}
