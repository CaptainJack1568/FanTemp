// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using LibreHardwareMonitor.Hardware;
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
public sealed record FanSnapshot(IReadOnlyList<FanDevice> Devices, IReadOnlyList<FanTemperature> Temperatures, string? Error);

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
    private readonly Dictionary<ISensor, (long Tick, DateTime Utc)> _watch = new();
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
    private string? _fault;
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
            if (_fault == "Fan.RestoreFailed" || !settings.Enabled) return;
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
            if (_disposed || _suspended || !_open || _fault == "Fan.RestoreFailed") return;
            var device = _snapshot.Devices.FirstOrDefault(d => d.Id == id);
            if (device is null || percent < device.Minimum || percent > device.Maximum)
            {
                Fail("Fan.Invalid");
                return;
            }
            if (_test is not null) EndTestLocked();
            if (_fault == "Fan.RestoreFailed") return;
            if (_settings.Enabled && _approved.TryGetValue(id, out var previous) &&
                (previous.Name != device.Name || previous.Minimum != device.Minimum || previous.Maximum != device.Maximum))
            {
                Fail("Fan.SourceMissing");
                return;
            }
            _fault = null;
            _approved[id] = device;
            _test = new FanChannel { Id = id, Mode = FanMode.Fixed, FixedPercent = percent };
            _running = true;
            _testExpiry = Environment.TickCount64 + 5000;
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
        long start = Environment.TickCount64;
        if (_lastUpdate.TryGetValue(hardware, out var previous) && start - previous < 50) return;
        hardware.Update();
        _lastUpdate[hardware] = start;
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
        _snapshot = new([], [], _fault);
    }

    private void Release()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _engine.Reset();
        if (!_outputs.ReleaseAll()) _fault = "Fan.RestoreFailed";
        foreach (var sensor in _watch.Keys) sensor.ValuesTimeWindow = TimeSpan.Zero;
        _watch.Clear();
        if (_fault == "Fan.RestoreFailed") _running = _settings.Enabled = false;
        else
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void StopLocked()
    {
        _running = false;
        _settings.Enabled = false;
        _test = null;
        _approved.Clear();
        _sources.Clear();
        if (_fault != "Fan.RestoreFailed") _fault = null;
        Release();
        var inactive = _snapshot.Devices.Select(d => d with { Percent = null, SourceId = null }).ToList();
        _snapshot = new(inactive.AsReadOnly(), _snapshot.Temperatures, _fault);
    }

    private void Fail(string error)
    {
        StopLocked();
        _fault ??= error;
        _snapshot = _snapshot with { Error = _fault };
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
        lock (_sync)
        {
            if (_disposed || _suspended || !_open) return;
            try
            {
                long now = Environment.TickCount64;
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
                _timer.Change(Math.Max(10, due - Environment.TickCount64), Timeout.Infinite);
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

    internal static SensorStatus SampleStatus(DateTime sample, DateTime started, DateTime now, long elapsedMs, int intervalMs)
    {
        // LHM stores a timestamp every four valid samples, even when readings
        // stay constant. A driver can leave Value frozen without throwing.
        int ttl = Math.Max(8000, 6 * intervalMs);
        if (sample < started) return elapsedMs < ttl ? SensorStatus.Priming : SensorStatus.Stale;
        return Math.Abs((now - sample).TotalMilliseconds) > ttl ? SensorStatus.Stale : SensorStatus.Fresh;
    }

    internal enum SensorStatus { Priming, Fresh, Stale }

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
            if (!sensors.TryGetValue(channel.Id, out var target) || target.SensorType != SensorType.Control ||
                !_approved.TryGetValue(channel.Id, out var approved) || approved.Name != Label(target) ||
                FanOutputs.Limits(target.Control) != (approved.Minimum, approved.Maximum))
            {
                Fail("Fan.SourceMissing");
                return false;
            }
            needUpdate.Add(target.Hardware);
            if (channel.Mode != FanMode.Curve) continue;
            foreach (var rule in channel.Rules)
            {
                if (!sensors.TryGetValue(rule.SensorId, out var sensor) || sensor.SensorType != SensorType.Temperature ||
                    !_sources.TryGetValue(rule.SensorId, out var name) || name != Label(sensor))
                {
                    Fail("Fan.SourceMissing");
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
            if (_watch.TryAdd(sensor, (Environment.TickCount64, DateTime.UtcNow)))
                sensor.ValuesTimeWindow = TimeSpan.FromMinutes(1);
        foreach (var hardware in needUpdate) UpdateHardware(hardware);

        var temperatures = new List<FanTemperature>();
        var readings = new Dictionary<string, double>(StringComparer.Ordinal);
        var priming = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, sensor) in sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            double? value = SensorTemperature.Read(sensor);
            if (required.Contains(sensor))
            {
                var sample = sensor.Values.LastOrDefault();
                var since = _watch[sensor];
                var status = SampleStatus(sample.Time, since.Utc, DateTime.UtcNow,
                    Environment.TickCount64 - since.Tick, _settings.IntervalMs);
                if (status == SensorStatus.Priming)
                {
                    // Wait for the first timestamp that actually belongs to
                    // this control session. Never prime from a cached number.
                    priming.Add(id);
                    value = null;
                }
                else if (status == SensorStatus.Stale || value is null or <= 0)
                {
                    Fail("Fan.SourceMissing");
                    return false;
                }
                else readings.Add(id, value.Value);
            }
            temperatures.Add(new FanTemperature(id, Label(sensor), value));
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
            if (decision.MissingInput) { Fail("Fan.SourceMissing"); return false; }
            if (channel == _test && Environment.TickCount64 >= _testExpiry) continue;
            results.Add(channel.Id, _outputs.Apply(channel.Id, sensors[channel.Id].Control, decision, Environment.TickCount64));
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
        _snapshot = new(devices.AsReadOnly(), temperatures.AsReadOnly(), _fault);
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
