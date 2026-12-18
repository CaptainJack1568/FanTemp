// SPDX-License-Identifier: GPL-3.0-only
// Adapted from lich426/FanCtrl v1.8.0 on 2026-12-17. FanTemp keeps editable
// settings independent of runtime state and groups rules by output channel.
namespace FanTemp.FanControl;

public enum FanMode { Hardware, Fixed, Curve }

public sealed class FanSettings
{
    public bool Enabled { get; set; }
    public int Mode { get; set; }
    public int IntervalMs { get; set; } = 1000;
    public List<FanProfile> Profiles { get; set; } = [new(), new(), new(), new()];
    public Dictionary<string, string> SensorNames { get; set; } = new(StringComparer.Ordinal);

    public FanSettings DeepClone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
        IntervalMs = IntervalMs,
        Profiles = Profiles.ConvertAll(p => p.DeepClone()),
        SensorNames = new(SensorNames, StringComparer.Ordinal)
    };

    // Hardware availability and ownership are checked separately by the runtime.
    public bool IsValid()
    {
        if (Profiles is not { Count: 4 } || Mode is < 0 or > 3 ||
            IntervalMs is < 100 or > 5000 || SensorNames is null)
            return false;

        foreach (var profile in Profiles)
        {
            if (profile?.Channels is null) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var channel in profile.Channels)
            {
                if (channel is null || string.IsNullOrWhiteSpace(channel.Id) ||
                    !seen.Add(channel.Id) || !Enum.IsDefined(channel.Mode) ||
                    channel.FixedPercent is < 0 or > 100 || channel.Rules is null ||
                    (channel.Mode == FanMode.Curve && channel.Rules.Count == 0))
                    return false;

                var sensors = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rule in channel.Rules)
                    if (rule is null || string.IsNullOrWhiteSpace(rule.SensorId) ||
                        !sensors.Add(rule.SensorId) || !rule.IsValid())
                        return false;
            }
        }
        return true;
    }
}

public sealed class FanProfile
{
    public List<FanChannel> Channels { get; set; } = [];
    public FanProfile DeepClone() => new() { Channels = Channels.ConvertAll(c => c.DeepClone()) };
}

public sealed class FanChannel
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public FanMode Mode { get; set; } = FanMode.Hardware;
    public int FixedPercent { get; set; } = 50;
    public List<FanRule> Rules { get; set; } = [];

    public FanChannel DeepClone() => new()
    {
        Id = Id, Name = Name, Mode = Mode, FixedPercent = FixedPercent,
        Rules = Rules.ConvertAll(r => r.DeepClone())
    };
}

public sealed class FanRule
{
    public string SensorId { get; set; } = "";
    public bool Step { get; set; } = true;
    public int Unit { get; set; } = 5;
    public int Hysteresis { get; set; }
    public int Auto { get; set; }
    public int DelayMs { get; set; }
    public List<int> Values { get; set; } = Enumerable.Repeat(50, 21).ToList();

    public FanRule DeepClone() => new()
    {
        SensorId = SensorId, Step = Step, Unit = Unit, Hysteresis = Hysteresis,
        Auto = Auto, DelayMs = DelayMs, Values = [.. Values]
    };

    // Presets are valid without an associated sensor. A saved channel requires one.
    public bool IsValid()
    {
        if (Unit is not (1 or 5 or 10) || Values is null || Values.Count != 100 / Unit + 1 ||
            Hysteresis is < 0 or > 20 || Auto is < 0 or > 100 || DelayMs is < 0 or > 9999)
            return false;

        int previous = 0;
        foreach (int value in Values)
        {
            if (value < previous || value > 100) return false;
            previous = value;
        }
        return true;
    }

    public void ChangeUnit(int unit)
    {
        if (unit is not (1 or 5 or 10)) throw new ArgumentOutOfRangeException(nameof(unit));
        if (Unit == unit) return;

        // FanCtrl repeats the lower sample on expansion and rounds down on reduction.
        var samples = new List<int>(100 / unit + 1);
        for (int t = 0; t <= 100; t += unit)
        {
            int value = Values[t / Unit];
            samples.Add(unit > Unit ? value / unit * unit : value);
        }
        Values = samples;
        Unit = unit;
    }

    public void SetPoint(int index, int percent)
    {
        int value = (int)Math.Round(Math.Clamp(percent, 0, 100) / (double)Unit) * Unit;
        Values[index] = value;
        for (int i = index - 1; i >= 0 && Values[i] > value; i--) Values[i] = value;
        for (int i = index + 1; i < Values.Count && Values[i] < value; i++) Values[i] = value;
    }
}
