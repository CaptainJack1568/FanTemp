// SPDX-License-Identifier: GPL-3.0-only
// FanTemp, 2026-12-17. Curve and hysteresis logic adapted from
// lich426/FanCtrl v1.8.0, FanData.cs and HardwareManager.cs.
namespace FanTemp.FanControl;

// Null Percent means return control to hardware. MissingInput distinguishes a
// failed evaluation from intentional automatic control at low temperatures.
public sealed record FanDecision(int? Percent, string? SensorId, int DelayMs, bool MissingInput);

// Each runtime or preview owns an engine. Use a stable settings snapshot across
// samples and Reset when changing profiles or replacing the active configuration.
public sealed class FanEngine
{
    private readonly record struct Hold(int Percent, int Start, int AutoEdge);
    private readonly Dictionary<FanRule, Hold> _holds = new();
    private static readonly FanDecision Hardware = new(null, null, 0, false);

    public void Reset() => _holds.Clear();

    public FanDecision Evaluate(FanChannel channel, IReadOnlyDictionary<string, double> temperatures)
    {
        if (channel.Mode != FanMode.Curve)
        {
            ClearHistory(channel);
            return channel.Mode switch
            {
                FanMode.Hardware => Hardware,
                FanMode.Fixed when channel.FixedPercent is >= 0 and <= 100 =>
                    new(channel.FixedPercent, null, 0, false),
                _ => new(null, null, 0, true)
            };
        }
        if (channel.Rules is not { Count: > 0 }) return new(null, null, 0, true);

        int highest = -1;
        int delayMs = 0;
        FanRule? winner = null;
        foreach (var rule in channel.Rules)
        {
            if (rule is null || !rule.IsValid() || string.IsNullOrWhiteSpace(rule.SensorId) ||
                !temperatures.TryGetValue(rule.SensorId, out double raw) ||
                !double.IsFinite(raw) || raw < 0)
            {
                ClearHistory(channel);
                return new(null, rule?.SensorId, 0, true);
            }

            int temperature = (int)Math.Round(Math.Min(raw, 100));
            if (EvaluateRule(rule, temperature) is not int percent) continue;
            // FanCtrl v1.8 uses the highest request, but the delay from the last
            // non-automatic rule in source order (HardwareManager.cs:1147-1148).
            delayMs = rule.DelayMs;
            if (percent > highest)
            {
                highest = percent;
                winner = rule;
            }
        }
        return winner is null ? Hardware : new(highest, winner.SensorId, delayMs, false);
    }

    private void ClearHistory(FanChannel channel)
    {
        if (_holds.Count == 0 || channel.Rules is null) return;
        foreach (var rule in channel.Rules)
            if (rule is not null) _holds.Remove(rule);
    }

    private int? EvaluateRule(FanRule rule, int temperature)
    {
        _holds.TryGetValue(rule, out var hold);
        if (temperature < rule.Auto)
        {
            if (rule.Auto < 100 && rule.Step && rule.Hysteresis > 0 &&
                hold.AutoEdge > 0 && hold.AutoEdge - temperature <= rule.Hysteresis)
                return hold.Percent;

            _holds.Remove(rule);
            return null;
        }

        int lower = temperature / rule.Unit;
        int upper = (temperature + rule.Unit - 1) / rule.Unit;
        int output = rule.Values[lower];
        if (!rule.Step)
        {
            _holds.Remove(rule);
            double slope = (rule.Values[upper] - output) / (double)rule.Unit;
            return (int)Math.Round(output + slope * (temperature % rule.Unit));
        }

        if (temperature < 100 && output < hold.Percent && hold.Start - temperature <= rule.Hysteresis)
            return hold.Percent;

        // On a plateau FanCtrl measures a drop from the first equal point.
        // The automatic hand-off has its own reference edge.
        if (temperature < 100)
            while (lower > 0 && rule.Values[lower - 1] == output) lower--;
        _holds[rule] = new(output, lower * rule.Unit, upper * rule.Unit);
        return output;
    }
}
