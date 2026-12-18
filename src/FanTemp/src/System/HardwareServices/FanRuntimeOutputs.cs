// SPDX-License-Identifier: GPL-3.0-only
using LibreHardwareMonitor.Hardware;
using FanTemp.FanControl;

namespace FanTemp.src.SystemServices;

// Output state is scoped to a physical handle. The owner serializes all calls
// with hardware enumeration and Close(). No per-channel callbacks outlive it.
internal sealed class FanOutputs
{
    internal sealed record Applied(int Percent, string? SourceId);
    private sealed record Pending(int Percent, long Deadline);
    private sealed class State(IControl control)
    {
        public readonly IControl Control = control;
        public bool Owned;
        public Applied? Current;
        public Pending? Waiting;
    }

    private readonly Dictionary<string, State> _channels = new(StringComparer.Ordinal);
    private bool _restoreFailed;

    public long? NextDeadline
    {
        get
        {
            long? result = null;
            foreach (var item in _channels.Values)
                if (item.Waiting is { } pending && (result is null || pending.Deadline < result))
                    result = pending.Deadline;
            return result;
        }
    }

    public static (int Minimum, int Maximum) Limits(IControl control)
    {
        float min = control.MinSoftwareValue;
        float max = control.MaxSoftwareValue;
        if (!float.IsFinite(min) || !float.IsFinite(max) || min < 0 || max > 100 || max < min)
            return (1, 0); // invalid bounds are never writable
        return ((int)Math.Ceiling(min), (int)Math.Floor(max));
    }

    public Applied? Apply(string id, IControl control, FanDecision decision, long now)
    {
        _channels.TryGetValue(id, out var state);
        if (decision.MissingInput || decision.Percent is null)
        {
            Release(id);
            return null;
        }

        if (state is null || !ReferenceEquals(state.Control, control))
        {
            Release(id);
            state = _channels[id] = new State(control);
        }
        var (min, max) = Limits(control);
        int percent = Math.Clamp(decision.Percent.Value, min, max);
        if (state.Current?.Percent != percent)
        {
            if (decision.DelayMs > 0)
            {
                if (state.Waiting?.Percent != percent)
                    state.Waiting = new Pending(percent, now + decision.DelayMs);
                if (now < state.Waiting.Deadline) return state.Current;
            }

            // A vendor callback can throw *after* switching to software mode.
            // In that case the caller must still attempt to restore the channel.
            state.Owned = true;
            control.SetSoftware(percent);
        }
        state.Waiting = null;
        return state.Current = new Applied(percent, decision.SensorId);
    }

    public void Release(string id)
    {
        if (!_channels.TryGetValue(id, out var state)) return;
        if (state.Owned)
        {
            try { state.Control.SetDefault(); }
            catch
            {
                // LHM may already cache Default even if its driver callback
                // threw. A later SetDefault no-op cannot confirm recovery.
                _restoreFailed = true;
                throw;
            }
        }
        _channels.Remove(id);
    }

    public bool ReleaseAll()
    {
        foreach (var key in _channels.Keys.ToArray())
        {
            try { Release(key); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Fans] Failed to release {key}: {ex.Message}");
            }
        }
        return !_restoreFailed;
    }
}
