using System;
using System.Collections.Generic;
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices
{
    public static class BatteryService
    {
        public static float? GetBatteryValue(string key, Dictionary<string, ISensor> sensorCache)
        {
            if (!sensorCache.TryGetValue(key, out var sensor) ||
                sensor.Value is not float value || !float.IsFinite(value)) return null;

            // LHM reports the magnitude and updates the sensor name with the actual direction.
            // A plugged-in laptop can still be discharging.
            return (key, sensor.SensorType, sensor.Name) switch
            {
                ("BAT.Percent", SensorType.Level, "Charge Level") when value is >= 0 and <= 100 => value,
                ("BAT.Voltage", SensorType.Voltage, _) when value > 0 => value,
                ("BAT.Power", SensorType.Power, "Charge Rate") or
                ("BAT.Current", SensorType.Current, "Charge Current") => Math.Abs(value),
                ("BAT.Power", SensorType.Power, "Discharge Rate") or
                ("BAT.Current", SensorType.Current, "Discharge Current") => value == 0 ? 0f : -Math.Abs(value),
                ("BAT.Power", SensorType.Power, _) or
                ("BAT.Current", SensorType.Current, _) when value == 0 => 0f,
                _ => null
            };
        }
    }
}
