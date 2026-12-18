// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.SystemServices;

internal static class BatteryChecks
{
    public static void Run(Action<bool, string> check)
    {
        var sensor = DispatchProxy.Create<ISensor, FanSpeedChecks.ReadOnlyProxy>();
        var fields = ((FanSpeedChecks.ReadOnlyProxy)sensor).Values;
        float? Read(string key, SensorType type, string name, float? value)
        {
            fields["get_SensorType"] = type;
            fields["get_Name"] = name;
            fields["get_Value"] = value;
            return BatteryService.GetBatteryValue(key, new() { [key] = sensor });
        }

        check(BatteryService.GetBatteryValue("BAT.Power", new()) == null, "missing battery remains unavailable");
        foreach (float? value in new float?[] { null, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            check(Read("BAT.Power", SensorType.Power, "Charge Rate", value) == null, "reject invalid battery rates");

        foreach (var (key, type, suffix) in new[] { ("BAT.Power", SensorType.Power, "Rate"), ("BAT.Current", SensorType.Current, "Current") })
        {
            check(Read(key, type, "Charge " + suffix, 4.5f) == 4.5f &&
                  Read(key, type, "Discharge " + suffix, 4.5f) == -4.5f, "direction follows the updated sensor name");
            check(Read(key, type, "Charge/Discharge " + suffix, 0) == 0 &&
                  Read(key, type, "Charge/Discharge " + suffix, 3) == null, "idle zero is valid, unknown direction is not guessed");
        }

        check(Read("BAT.Percent", SensorType.Level, "Charge Level", 0) == 0 &&
              Read("BAT.Percent", SensorType.Level, "Charge Level", 100) == 100 &&
              Read("BAT.Percent", SensorType.Level, "Charge Level", 101) == null &&
              Read("BAT.Percent", SensorType.Level, "Degradation Level", 15) == null, "battery level is bounded and excludes wear");
        check(Read("BAT.Voltage", SensorType.Voltage, "Voltage", 12.8f) == 12.8f &&
              Read("BAT.Voltage", SensorType.Voltage, "Voltage", 0) == null &&
              Read("BAT.Voltage", SensorType.Current, "Charge Current", 3) == null, "positive voltage from its own channel only");
    }
}
