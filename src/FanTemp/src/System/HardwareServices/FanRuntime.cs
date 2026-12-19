// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Cpu;
using Microsoft.Win32;
using FanTemp.FanControl;

namespace FanTemp.src.SystemServices;

public sealed record FanDevice(string Id, string Name, int Minimum, int Maximum, int? Percent, string? SourceId)
{
    // Display metadata only. Device names and IDs used by control bindings stay intact.
    internal HardwareType? Kind { get; init; }
    internal string? BoardModel { get; init; }
}
public sealed record FanTemperature(string Id, string Name, double? Value);
public sealed record FanSnapshot(IReadOnlyList<FanDevice> Devices, IReadOnlyList<FanTemperature> Temperatures, string? Error)
{
    internal FanFault? Fault { get; init; }
    internal FanFault? Waiting { get; init; }
}

// Capture the approved labels before releasing the plan. A later preview may
// already show a recovered reading or a different device at the same address.
internal sealed record FanFault(string Code, string? ChannelId = null, string? ChannelName = null,
    string? SensorId = null, string? SensorName = null, double? Value = null, DateTime? SampleUtc = null)
{
    internal DateTimeOffset Time { get; } = DateTimeOffset.Now;
    public long? LockWaitMs { get; init; }
    public long? HardwareUpdateMs { get; init; }
    public long? SampleAgeMs { get; init; }
}

// LHM 0.9.6 raises its software-mode event *before* assigning the requested
// value. Its default initialization of 0 would briefly send a stop command.
// Keep mode Undefined and initialize only the inert software value. No device
// is switched to software until an explicit, range-checked SetSoftware call.
internal sealed class FanRuntimeSettings : ISettings
{
    public bool Contains(string name) => false;
    public void SetValue(string name, string value) { }
    public string GetValue(string name, string value) =>
        name.EndsWith("/control/value", StringComparison.Ordinal) ? "100" : value;
    public void Remove(string name) { }
}

public sealed class FanRuntime : IDisposable
{
    private readonly object _sync;
    private readonly IComputer _computer;
    private readonly Action _reload;
    private readonly System.Threading.Timer _timer;
    private readonly FanEngine _engine = new();
    private readonly FanOutputs _outputs = new();
    private readonly Dictionary<IHardware, long> _lastUpdate = new();
    private readonly Dictionary<ISensor, SampleWatch> _watch = new();
    private readonly Dictionary<string, FanDevice> _approved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
    private volatile FanSnapshot _snapshot = new([], [], null);
    private FanSettings _settings = new();
    private volatile FanChannel? _test;
    private volatile bool _running;
    private volatile bool _preview;
    private long _testExpiry;
    private long _nextConflictCheck;
    private Semaphore? _writer;
    private FanFault? _fault;
    private FanFault? _waiting;
    private long _lockWaitMs;
    internal Func<long> Milliseconds { get; init; } = static () => Environment.TickCount64;
    private bool RestoreFailed => _fault?.Code == "Fan.RestoreFailed";
    private bool _open, _suspended, _disposed;

    public FanSnapshot Snapshot => _snapshot;
    public bool IsTesting => _test is not null;
    public bool IsRunning => _running;

    internal FanRuntime(IComputer computer, object sync, Action reload)
    {
        _computer = computer;
        _sync = sync;
        _reload = reload;
        _timer = new System.Threading.Timer(Tick);
        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.SessionEnding += SessionEnding;
        AppDomain.CurrentDomain.ProcessExit += Exiting;
        AppDomain.CurrentDomain.UnhandledException += Unhandled;
    }

    // Reading the settings page never grants control. No lock on the UI thread
    // is needed to read the immutable snapshot or request a discovery pass.
    public void Refresh()
    {
        if (_running) return;
        _preview = true;
        Wake();
    }

    private void Wake()
    {
        try { _timer.Change(0, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    public void Apply(FanSettings settings, FanSnapshot? approved = null)
    {
        lock (_sync)
        {
            if (_disposed) return;
            StopLocked();
            if (RestoreFailed || !settings.Enabled) return;
            if (!settings.IsValid()) { Fail("Fan.Invalid"); return; }
            _settings = settings.DeepClone();
            approved ??= _snapshot;
            foreach (var device in approved.Devices) _approved.Add(device.Id, device);
            foreach (var sensor in approved.Temperatures) _sources.Add(sensor.Id, sensor.Name);
            _running = _settings.Profiles[_settings.Mode].Channels.Any(c => c.Mode != FanMode.Hardware);
            Wake();
        }
    }

    public void Stop()
    {
        lock (_sync)
            if (!_disposed) StopLocked();
    }

    public void Test(string id, int percent)
    {
        lock (_sync)
        {
            if (_disposed || _suspended || !_open || RestoreFailed || _waiting != null) return;
            var device = _snapshot.Devices.FirstOrDefault(d => d.Id == id);
            if (device is null || percent < device.Minimum || percent > device.Maximum)
            {
                Fail("Fan.Invalid");
                return;
            }
            if (_test is not null) EndTestLocked();
            if (RestoreFailed) return;
            if (_settings.Enabled && _approved.TryGetValue(id, out var previous) &&
                (previous.Name != device.Name || previous.Minimum != device.Minimum || previous.Maximum != device.Maximum))
            {
                Fail("Fan.ChannelChanged", id);
                return;
            }
            _fault = null;
            _approved[id] = device;
            _test = new FanChannel { Id = id, Mode = FanMode.Fixed, FixedPercent = percent };
            _running = true;
            _testExpiry = Milliseconds() + 5000;
            _nextConflictCheck = 0;
            Wake();
        }
    }

    public void EndTest()
    {
        lock (_sync)
        {
            if (_disposed || _test is null) return;
            EndTestLocked();
            Wake();
        }
    }

    private void EndTestLocked()
    {
        if (_test is not { } test) return;
        _test = null;
        try { _outputs.Release(test.Id); }
        catch (Exception) { Fail("Fan.RestoreFailed"); }
        if (!_settings.Enabled || !_settings.Profiles[_settings.Mode].Channels.Any(c => c.Mode != FanMode.Hardware))
            StopLocked();
    }

    // Called under HardwareMonitor.SyncLock. Consecutive display and control
    // cycles can consume a single recent hardware update, never display values.
    internal void UpdateHardware(IHardware hardware)
    {
        long start = Milliseconds();
        if (_lastUpdate.TryGetValue(hardware, out var previous) && start - previous < 50) return;
        hardware.Update();
        _lastUpdate[hardware] = start;
        // Observe actual updates on both polling paths. A cache hit above cannot renew a sample.
        foreach (var (sensor, watch) in _watch)
            if (ReferenceEquals(sensor.Hardware, hardware))
                watch.Observe(start, sensor.Values.LastOrDefault().Time, SensorTemperature.Read(sensor));
    }

    internal bool Tracks(ISensor sensor) => _watch.ContainsKey(sensor);

    internal void Opened()
    {
        if (_disposed) return;
        _open = true;
        Wake();
    }

    internal void OpenFailed()
    {
        lock (_sync)
            if (!_disposed && !_open) Fail("Fan.WriteFailed");
    }

    internal void Closing()
    {
        if (_disposed) return;
        _open = false;
        _test = null;
        _running = _settings.Enabled;
        Release();
        _lastUpdate.Clear();
        _snapshot = CurrentSnapshot([], []);
    }

    private FanSnapshot CurrentSnapshot(IReadOnlyList<FanDevice> devices, IReadOnlyList<FanTemperature> temperatures)
        => new(devices, temperatures, _fault?.Code) { Fault = _fault, Waiting = _waiting };

    private void Release()
    {
        _waiting = null;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _engine.Reset();
        if (!_outputs.ReleaseAll() && !RestoreFailed) _fault = new("Fan.RestoreFailed");
        foreach (var sensor in _watch.Keys) sensor.ValuesTimeWindow = TimeSpan.Zero;
        _watch.Clear();
        if (RestoreFailed) _running = _settings.Enabled = false;
        else
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void StopLocked(FanFault? failure = null)
    {
        _running = false;
        _settings.Enabled = false;
        _test = null;
        _approved.Clear();
        _sources.Clear();
        if (!RestoreFailed) _fault = failure;
        Release();
        _snapshot = CurrentSnapshot(InactiveDevices(), _snapshot.Temperatures);
    }

    private IReadOnlyList<FanDevice> InactiveDevices() =>
        _snapshot.Devices.Select(d => d with { Percent = null, SourceId = null }).ToList().AsReadOnly();

    private void Fail(string error, string? channelId = null, string? sensorId = null,
        double? value = null, DateTime? sampleUtc = null)
    {
        StopLocked(new FanFault(error, channelId, channelId == null ? null : _approved.GetValueOrDefault(channelId)?.Name,
            sensorId, sensorId == null ? null : _sources.GetValueOrDefault(sensorId), value, sampleUtc));
    }

    private bool CanWrite(long now)
    {
        if (_writer is null)
        {
            // The semaphore name is shared with pre-rename releases to exclude concurrent writers.
            var guard = new Semaphore(0, 1, @"Global\TempFanControl_HardwareWriter", out bool created);
            if (!created) { guard.Dispose(); return false; }
            _writer = guard;
            _nextConflictCheck = 0;
        }
        if (now < _nextConflictCheck) return true;
        _nextConflictCheck = now + 1500;
        foreach (string name in new[] { "FanCtrl", "FanControl" })
        {
            var matches = Process.GetProcessesByName(name);
            foreach (var process in matches) process.Dispose();
            if (matches.Length != 0) return false;
        }
        return true;
    }

    private void Tick(object? state)
    {
        long requested = Milliseconds();
        lock (_sync)
        {
            if (_disposed || _suspended || !_open) return;
            try
            {
                long now = Milliseconds();
                _lockWaitMs = now - requested;
                if (_test is not null && now >= _testExpiry) EndTestLocked();
                var channels = new List<FanChannel>();
                if (_settings.Enabled)
                    foreach (var channel in _settings.Profiles[_settings.Mode].Channels)
                        if (channel.Mode != FanMode.Hardware && channel.Id != _test?.Id) channels.Add(channel);
                if (_test is not null) channels.Add(_test);
                if (channels.Count != 0 && !CanWrite(now)) { Fail("Fan.Busy"); return; }

                bool priming = ReadAndControl(channels);
                if (_fault is not null || channels.Count == 0) return;
                long due = now + _settings.IntervalMs;
                if (priming) due = Math.Min(due, now + 350);
                if (_test is not null) due = Math.Min(due, _testExpiry);
                if (_outputs.NextDeadline is long pending) due = Math.Min(due, pending);
                _timer.Change(Math.Max(10, due - Milliseconds()), Timeout.Infinite);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Fans] {ex.Message}");
                Fail("Fan.WriteFailed");
            }
        }
    }

    private static string Label(ISensor sensor) => $"{sensor.Hardware.Name} · {sensor.Name}";

    private static void Discover(IHardware hw, Dictionary<string, ISensor> sensors, HashSet<string> duplicates)
    {
        foreach (var sensor in hw.Sensors)
        {
            string id;
            if (sensor.SensorType == SensorType.Temperature)
                id = "LHM/Temp" + sensor.Identifier;
            else if (sensor.SensorType == SensorType.Control && sensor.Control is { } control &&
                     hw.HardwareType is HardwareType.SuperIO or HardwareType.GpuNvidia or HardwareType.GpuAmd)
            {
                // USB coolers can implement SetDefault as another fixed output.
                // Only advertise backends with an actual automatic mode.
                var (min, max) = FanOutputs.Limits(control);
                if (!ReferenceEquals(control.Sensor, sensor) || min > max || !float.IsFinite(control.SoftwareValue) ||
                    control.SoftwareValue < min || control.SoftwareValue > max) continue;
                id = "LHM/Control" + sensor.Identifier;
            }
            else continue;
            // Equal IDs cannot safely be resolved by enumeration order.
            if (!sensors.TryAdd(id, sensor)) duplicates.Add(id);
        }
        foreach (var child in hw.SubHardware) Discover(child, sensors, duplicates);
    }

    internal static int SampleTimeout(int intervalMs) => Math.Max(8000, 6 * intervalMs);
    internal enum SensorStatus { Priming, Fresh, Stale }

    // LHM assigns Intel package temperature or null on every update. Other sources
    // may keep a cached Value. For those, use a new history entry as evidence only,
    // never subtract a wall-clock timestamp from the current time.
    internal sealed class SampleWatch(long started, DateTime initialStamp, bool direct)
    {
        internal long LastTick { get; private set; } = started;
        internal DateTime Stamp { get; private set; } = initialStamp;
        private bool _seen;

        internal void Observe(long tick, DateTime stamp, float? value)
        {
            if (value is not > 0 || (!direct && (stamp == default || stamp == Stamp))) return;
            Stamp = stamp;
            LastTick = tick;
            _seen = true;
        }

        internal SensorStatus Status(long now, int intervalMs)
        {
            long age = now - LastTick;
            int ttl = SampleTimeout(intervalMs);
            if (!_seen) return age < ttl ? SensorStatus.Priming : SensorStatus.Stale;
            return age > ttl ? SensorStatus.Stale : SensorStatus.Fresh;
        }
    }

    private bool ReadAndControl(List<FanChannel> channels)
    {
        var sensors = new Dictionary<string, ISensor>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hw in _computer.Hardware) Discover(hw, sensors, ambiguous);
        foreach (string id in ambiguous) sensors.Remove(id);

        var required = new HashSet<ISensor>();
        var needUpdate = new HashSet<IHardware>();
        foreach (var channel in channels)
        {
            if (!sensors.TryGetValue(channel.Id, out var target) || target.SensorType != SensorType.Control)
            {
                Fail("Fan.ChannelChanged", channel.Id);
                return false;
            }
            needUpdate.Add(target.Hardware);
            if (channel.Mode != FanMode.Curve) continue;
            foreach (var rule in channel.Rules)
            {
                if (!sensors.TryGetValue(rule.SensorId, out var sensor) || sensor.SensorType != SensorType.Temperature)
                {
                    Fail("Fan.SourceMissing", channel.Id, rule.SensorId);
                    return false;
                }
                required.Add(sensor);
                needUpdate.Add(sensor.Hardware);
            }
        }

        if (_preview && channels.Count == 0)
        {
            foreach (var sensor in sensors.Values)
                if (sensor.Hardware.HardwareType is HardwareType.Cpu or HardwareType.SuperIO
                    or HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel)
                    needUpdate.Add(sensor.Hardware);
        }
        _preview = false;
        foreach (var retired in _watch.Keys.Where(s => !required.Contains(s)).ToList())
        {
            retired.ValuesTimeWindow = TimeSpan.Zero;
            _watch.Remove(retired);
        }
        foreach (var sensor in required)
        {
            if (_watch.ContainsKey(sensor)) continue;
            bool direct = sensor.Name == "CPU Package" &&
                sensor.Hardware is GenericCpu { CpuId: [[{ Vendor: Vendor.Intel }, ..], ..] };
            _watch.Add(sensor, new SampleWatch(Milliseconds(), sensor.Values.LastOrDefault().Time, direct));
            sensor.ValuesTimeWindow = TimeSpan.FromMinutes(1);
        }
        long updateStart = Milliseconds();
        foreach (var hardware in needUpdate) UpdateHardware(hardware);
        long now = Milliseconds();

        // Update can remove a sensor. Check the entire plan before writing the first channel.
        foreach (var channel in channels)
        {
            var target = sensors[channel.Id];
            if (!target.Hardware.Sensors.Contains(target) || target.Control is not { } control ||
                !_approved.TryGetValue(channel.Id, out var approved) || approved.Name != Label(target) ||
                FanOutputs.Limits(control) != (approved.Minimum, approved.Maximum))
            {
                Fail("Fan.ChannelChanged", channel.Id);
                return false;
            }
        }

        var temperatures = new List<FanTemperature>();
        var readings = new Dictionary<string, double>(StringComparer.Ordinal);
        var priming = new HashSet<string>(StringComparer.Ordinal);
        string? stale = null;
        string ChannelFor(string sourceId) =>
            channels.First(c => c.Mode == FanMode.Curve && c.Rules.Any(r => r.SensorId == sourceId)).Id;
        foreach (var (id, sensor) in sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            double? value = SensorTemperature.Read(sensor);
            if (required.Contains(sensor))
            {
                if (!sensor.Hardware.Sensors.Contains(sensor) ||
                    !_sources.TryGetValue(id, out var name) || name != Label(sensor))
                {
                    Fail("Fan.SourceMissing", ChannelFor(id), id);
                    return false;
                }
                var watch = _watch[sensor];
                var status = watch.Status(now, _settings.IntervalMs);
                if (status == SensorStatus.Priming)
                {
                    priming.Add(id);
                    value = null;
                }
                else if (value is null or <= 0)
                {
                    Fail("Fan.ReadingInvalid", ChannelFor(id), id, value, watch.Stamp == default ? null : watch.Stamp);
                    return false;
                }
                else if (status == SensorStatus.Stale)
                {
                    stale ??= id;
                    value = null;
                }
                else readings.Add(id, value.Value);
            }
            temperatures.Add(new FanTemperature(id, Label(sensor), value));
        }

        // A timeout relinquishes the whole plan without revoking the user's approval.
        // Keep sampling at the normal cadence. Never replay a pending output or a test.
        if (stale != null || (_waiting != null && priming.Count != 0))
        {
            var inactive = _snapshot.Devices;
            if (_waiting == null && stale != null)
            {
                var watch = _watch[sensors[stale]];
                string target = ChannelFor(stale);
                _waiting = new FanFault("Fan.SampleStale", target, _approved[target].Name, stale,
                    _sources[stale], SensorTemperature.Read(sensors[stale]), watch.Stamp == default ? null : watch.Stamp)
                {
                    LockWaitMs = _lockWaitMs, HardwareUpdateMs = now - updateStart, SampleAgeMs = now - watch.LastTick
                };
                _test = null;
                _engine.Reset();
                if (!_outputs.ReleaseAll()) { Fail("Fan.RestoreFailed"); return false; }
                inactive = InactiveDevices();
            }
            _snapshot = CurrentSnapshot(inactive, temperatures.AsReadOnly());
            return false;
        }

        if (_waiting != null)
        {
            _nextConflictCheck = 0;
            if (_writer != null && !CanWrite(now)) { Fail("Fan.Busy"); return false; }
            _waiting = null;
        }
        var results = new Dictionary<string, FanOutputs.Applied?>(StringComparer.Ordinal);
        foreach (var channel in channels)
        {
            if (channel.Mode == FanMode.Curve && channel.Rules.Any(r => priming.Contains(r.SensorId)))
            {
                _outputs.Release(channel.Id);
                continue;
            }
            var decision = _engine.Evaluate(channel, readings);
            if (decision.MissingInput) { Fail("Fan.SourceMissing", channel.Id, decision.SensorId); return false; }
            long writeAt = Milliseconds();
            if (channel == _test && writeAt >= _testExpiry) continue;
            results.Add(channel.Id, _outputs.Apply(channel.Id, sensors[channel.Id].Control, decision, writeAt));
        }

        var devices = new List<FanDevice>();
        foreach (var (id, sensor) in sensors)
        {
            if (sensor.SensorType != SensorType.Control) continue;
            var (min, max) = FanOutputs.Limits(sensor.Control);
            results.TryGetValue(id, out var current);
            var hardware = sensor.Hardware;
            devices.Add(new FanDevice(id, Label(sensor), min, max, current?.Percent, current?.SourceId)
            {
                Kind = hardware.HardwareType,
                BoardModel = hardware.HardwareType == HardwareType.SuperIO
                    ? hardware.Parent?.Name ?? _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard)?.Name
                    : null
            });
        }
        _snapshot = CurrentSnapshot(devices.AsReadOnly(), temperatures.AsReadOnly());
        return priming.Count != 0;
    }

    private void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (args.Mode == PowerModes.Suspend)
            {
                _suspended = true;
                Closing();
            }
            else if (args.Mode == PowerModes.Resume)
            {
                _suspended = false;
                _ = Task.Run(_reload);
            }
        }
    }

    private void Exiting(object? sender, EventArgs args) => Stop();
    private void Unhandled(object sender, UnhandledExceptionEventArgs args) => Stop();
    private void SessionEnding(object sender, SessionEndingEventArgs args) => Stop();

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
            _timer.Dispose();
            _writer?.Dispose();
        }
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.SessionEnding -= SessionEnding;
        AppDomain.CurrentDomain.ProcessExit -= Exiting;
        AppDomain.CurrentDomain.UnhandledException -= Unhandled;
    }
}
