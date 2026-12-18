// SPDX-License-Identifier: GPL-3.0-only
// Single-curve .preset format compatible with FanCtrl v1.8.0.
using System.Text.Json;

namespace FanTemp.FanControl;

public static class FanPreset
{
    private static readonly JsonSerializerOptions PresetFormat = new() { WriteIndented = true };

    public static void Write(string path, FanRule rule)
    {
        if (!rule.IsValid()) throw new InvalidDataException("Invalid .preset curve.");
        var data = new
        {
            step = rule.Step, hysteresis = rule.Hysteresis,
            unit = rule.Unit switch { 1 => 0, 5 => 1, _ => 2 },
            auto = rule.Auto, delay = rule.DelayMs, value = rule.Values
        };
        File.WriteAllText(path, JsonSerializer.Serialize(data, PresetFormat));
    }

    public static FanRule Read(string path)
    {
        // ReadAllText handles the optional UTF-8 BOM used in older files.
        var data = JsonElement.Parse(File.ReadAllText(path), new JsonDocumentOptions
        {
            AllowDuplicateProperties = false
        });
        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Invalid .preset curve.");

        var curve = new FanRule
        {
            Unit = Number(data, "unit", 1) switch
            {
                0 => 1, 1 => 5, 2 => 10,
                _ => throw new InvalidDataException("unit")
            },
            Step = !data.TryGetProperty("step", out var step) || step.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new InvalidDataException("step")
            },
            Auto = Number(data, "auto"),
            Hysteresis = Number(data, "hysteresis"),
            DelayMs = Number(data, "delay"),
            Values = []
        };
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int percent))
                throw new InvalidDataException("value");
            curve.Values.Add(percent);
        }
        if (!curve.IsValid()) throw new InvalidDataException("Invalid .preset curve.");
        return curve;
    }

    private static int Number(JsonElement data, string key, int fallback = 0)
    {
        if (!data.TryGetProperty(key, out var element)) return fallback;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number)) return number;
        throw new InvalidDataException(key);
    }
}
