// SPDX-License-Identifier: GPL-3.0-only
// Tests use only fake output channels and a caller-supplied monotonic clock.
using LibreHardwareMonitor.Hardware;
using FanTemp.FanControl;
using FanTemp.src.SystemServices;

static void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
    Console.WriteLine($"PASS  {description}");
}

const string id = "LHM/Control/lpc/fake/0/control/1";
const string id2 = "LHM/Control/lpc/fake/0/control/2";
var controls = new FanOutputs();
var first = new FakeControl();
var second = new FakeControl();
FanDecision auto = new(null, null, 0, false);
FanDecision duty = new(55, "GPU", 0, false);
FanDecision delayed = new(75, "CPU", 350, false);

controls.Apply(id, first, auto, 0);
controls.Apply(id, first, delayed, 10);
Check(first.Log.Count == 0 && controls.NextDeadline == 360, "discovery and delayed first demand do not write");
controls.Apply(id, first, auto, 20);
Check(first.Log.Count == 0 && controls.NextDeadline is null, "cancel pending before ownership");
controls.Apply(id, first, duty, 100);
controls.Apply(id, first, duty, 101);
Check(first.Log.SequenceEqual([55]), "no repetitive writes");
controls.Apply(id, first, delayed, 110);
var pending = controls.Apply(id, first, delayed, 459);
Check(first.Log.Count == 1 && pending?.Percent == 55 && pending.SourceId == "GPU", "keep old result while waiting");
var applied = controls.Apply(id, first, delayed, 460);
Check(first.Log.SequenceEqual([55, 75]) && applied?.SourceId == "CPU", "apply exactly at deadline");
controls.Apply(id, first, duty with { Percent = 5 }, 500);
controls.Apply(id, first, duty with { Percent = 99 }, 510);
Check(first.Log.SequenceEqual([55, 75, 21, 94]), "respect fractional device limits");
controls.Apply(id, first, delayed, 520);
controls.Apply(id, first, duty with { MissingInput = true }, 530);
Check(first.Log.Last() == -1 && controls.NextDeadline is null, "invalid source immediately relinquishes control");
controls.Apply(id, first, auto, 531);
Check(first.Log.Count(v => v == -1) == 1, "never restore untouched channels");
controls.Apply(id, first, duty, 540);
controls.Apply(id, first, delayed, 550);
controls.Apply(id, first, delayed with { Percent = 85 }, 600);
Check(controls.NextDeadline == 950, "changing target replaces timer");
controls.Apply(id, first, duty, 610);
Check(controls.NextDeadline is null && first.Log.Last() == 55, "returning to previous output cancels timer");
controls.Apply(id, second, duty, 650);
Check(first.Log.Last() == -1 && second.Log.SequenceEqual([55]), "release replaced device handle before takeover");
controls.Apply(id2, first, duty, 660);
second.FailRestore = true;
Check(!controls.ReleaseAll() && first.Log.Last() == -1, "restore other channels even after a release fails");
second.FailRestore = false;
Check(!controls.ReleaseAll(), "a later no-op cannot mask a failed restore");

var broken = new FakeControl { FailWrite = true };
var outputs = new FanOutputs();
bool failed = false;
try { outputs.Apply(id, broken, duty, 700); }
catch (IOException) { failed = true; }
Check(failed && outputs.ReleaseAll() && broken.Log.SequenceEqual([55, -1]), "partial hardware write still requires a release");

var defaults = new FanRuntimeSettings();
Check(defaults.GetValue(id + "/control/value", "0") == "100" &&
      defaults.GetValue(id + "/control/mode", "0") == "0",
      "initialization does not enable software mode or prime the first write with zero");
var start = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
FanRuntime.SensorStatus Sample(int observedAt, int elapsed, int interval = 1000) =>
    FanRuntime.SampleStatus(start.AddMilliseconds(observedAt), start, start.AddMilliseconds(elapsed), elapsed, interval);
Check(Sample(-1, 1000) == FanRuntime.SensorStatus.Priming, "never use a stale value from a previous session");
Check(Sample(-1, 8000) == FanRuntime.SensorStatus.Stale, "absent timestamp expires");
Check(Sample(3500, 4000) == FanRuntime.SensorStatus.Fresh, "new timestamp permits evaluation");
Check(Sample(3500, 12000) == FanRuntime.SensorStatus.Stale, "frozen sensor times out");
Check(Sample(100, 21000, 5000) == FanRuntime.SensorStatus.Fresh, "slow polling allows four LHM samples");
Check(Sample(100, 30101, 5000) == FanRuntime.SensorStatus.Stale, "slow polling also expires");

sealed class FakeControl : IControl
{
    public readonly List<int> Log = [];
    public bool FailRestore { get; set; }
    public bool FailWrite { get; set; }
    public ControlMode ControlMode { get; private set; }
    public float SoftwareValue { get; private set; }
    public float MinSoftwareValue => 20.25f;
    public float MaxSoftwareValue => 94.75f;
    public Identifier Identifier => throw new NotSupportedException();
    public ISensor Sensor => throw new NotSupportedException();
    public void SetSoftware(float value)
    {
        ControlMode = ControlMode.Software;
        SoftwareValue = value;
        Log.Add((int)value);
        if (FailWrite) throw new IOException("Synthetic write failure");
    }
    public void SetDefault()
    {
        Log.Add(-1);
        if (FailRestore) throw new IOException("Synthetic restore failure");
        ControlMode = ControlMode.Default;
    }
}
