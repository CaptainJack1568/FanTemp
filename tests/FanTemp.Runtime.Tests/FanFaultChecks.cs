// SPDX-License-Identifier: GPL-3.0-only
using System.Reflection;
using LibreHardwareMonitor.Hardware;
using FanTemp.FanControl;
using FanTemp.src.SystemServices;

static class FanFaultChecks
{
    public class Probe : DispatchProxy
    {
        public readonly Dictionary<string, object?> Values = new();
        public Action? OnUpdate;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "Update") { OnUpdate?.Invoke(); return null; }
            return method.Name == "set_ValuesTimeWindow" ? null : Values[method.Name];
        }
    }

    static T Stub<T>(out Dictionary<string, object?> values) where T : class
    {
        var stub = DispatchProxy.Create<T, Probe>();
        values = ((Probe)(object)stub).Values;
        return stub;
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (string error in new[] { "Fan.ReadingInvalid", "Fan.SampleStale", "Fan.SourceMissing",
                                         "Fan.ChannelChanged", "Fan.RestoreFailed", "removed during recovery" })
        {
            var computer = Stub<IComputer>(out var machine);
            var gpu = Stub<IHardware>(out var device);
            var input = Stub<ISensor>(out var source);
            ISensor Output(string index, out FakeControl driver)
            {
                var sensor = Stub<ISensor>(out var port);
                port["get_Hardware"] = gpu;
                port["get_Name"] = "Fan " + index;
                port["get_SensorType"] = SensorType.Control;
                port["get_Control"] = driver = new FakeControl(sensor, 50);
                port["get_Identifier"] = new Identifier(new[] { "gpu-amd", "0", "control", index });
                return sensor;
            }
            var output = Output("0", out var control);
            var fixedOutput = Output("1", out var fixedControl);
            machine["get_Hardware"] = new List<IHardware> { gpu };
            device["get_Name"] = "Mock GPU";
            device["get_HardwareType"] = HardwareType.GpuAmd;
            device["get_SubHardware"] = Array.Empty<IHardware>();
            device["get_Sensors"] = new[] { output, fixedOutput, input };
            source["get_Hardware"] = gpu;
            source["get_Name"] = "GPU Core";
            source["get_SensorType"] = SensorType.Temperature;
            source["get_Identifier"] = new Identifier(new[] { "gpu-amd", "0", "temperature", "0" });
            source["get_Value"] = 28f;
            source["get_Values"] = Array.Empty<SensorValue>();

            // Never call Opened. Only the synchronous sample below can touch these mock objects.
            long ticks = 1000;
            using var runtime = new FanRuntime(computer, new object(), () => { }) { Milliseconds = () => ticks };
            var sample = typeof(FanRuntime).GetMethod("ReadAndControl", BindingFlags.NonPublic | BindingFlags.Instance)!
                .CreateDelegate<Func<List<FanChannel>, bool>>(runtime);
            sample([]);
            var fan = runtime.Snapshot.Devices.Single(d => d.Id.EndsWith("/0"));
            var other = runtime.Snapshot.Devices.Single(d => d.Id.EndsWith("/1"));
            var temperature = runtime.Snapshot.Temperatures.Single();
            var plan = new FanSettings { Enabled = true };
            var channels = plan.Profiles[0].Channels;
            channels.Add(new() { Id = fan.Id, Mode = FanMode.Curve, Rules = [new() { SensorId = temperature.Id }] });
            channels.Add(new() { Id = other.Id, Mode = FanMode.Fixed, FixedPercent = 65 });
            runtime.Apply(plan);
            ticks += 1000;
            check(sample(channels) && control.Log.Count == 0, $"{error}: wait for a timestamp before control");
            var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            void Publish()
            {
                stamp = stamp.AddSeconds(1);
                source["get_Values"] = new[] { new SensorValue((float)source["get_Value"]!, stamp) };
                ticks += 1000;
            }
            Publish();
            sample(channels);
            check(runtime.IsRunning && control.Log.SequenceEqual([50]) && fixedControl.Log.SequenceEqual([65]),
                  $"{error}: healthy baseline");

            if (error is "Fan.SampleStale" or "Fan.ChannelChanged" or "Fan.SourceMissing" or "removed during recovery")
            {
                ticks += 8510;
                sample(channels);
                var waiting = runtime.Snapshot.Waiting;
                check(runtime.IsRunning && runtime.Snapshot is { Fault: null, Error: null } &&
                      waiting is { Code: "Fan.SampleStale", Value: 28 } && waiting.SampleUtc == stamp &&
                      waiting.ChannelId == fan.Id && waiting.SensorId == temperature.Id && waiting.SampleAgeMs == 8510 &&
                      runtime.Snapshot.Devices.All(d => d.Percent == null && d.SourceId == null) &&
                      control.Log.SequenceEqual([50, -1]) && fixedControl.Log.SequenceEqual([65, -1]),
                      $"{error}: timeout releases the whole plan but keeps the approved session");
                if (error == "removed during recovery")
                {
                    ((Probe)gpu).OnUpdate = () => device["get_Sensors"] = new[] { output, input };
                    Publish();
                    sample(channels);
                    check(!runtime.IsRunning && runtime.Snapshot.Fault?.ChannelId == other.Id &&
                          runtime.Snapshot.Error == "Fan.ChannelChanged" && runtime.Snapshot.Waiting == null &&
                          control.Log.SequenceEqual([50, -1]) && fixedControl.Log.SequenceEqual([65, -1]),
                          "losing the last channel during recovery prevents writes to every channel");
                    continue;
                }
                if (error == "Fan.SampleStale")
                {
                    ticks += 60_000;
                    source["get_Value"] = 33f;
                    sample(channels);
                    check(ReferenceEquals(runtime.Snapshot.Waiting, waiting) && runtime.IsRunning &&
                          control.Log.Count == 2 && fixedControl.Log.Count == 2,
                          "a changing value alone cannot resume, duplicate a warning or repeat a release");
                    Publish();
                    sample(channels);
                    check(runtime.Snapshot.Waiting == null && runtime.IsRunning &&
                          control.Log.SequenceEqual([50, -1, 50]) && fixedControl.Log.SequenceEqual([65, -1, 65]),
                          "a fresh timestamp resumes both channels even when the temperature is unchanged");
                    ticks += 11037;
                    sample(channels);
                    check(runtime.Snapshot.Waiting is { } again && !ReferenceEquals(again, waiting),
                          "a second timeout starts a separate incident");
                    runtime.Stop();
                    Publish();
                    runtime.Refresh();
                    sample([]);
                    check(!runtime.IsRunning && runtime.Snapshot.Waiting == null &&
                          control.Log.SequenceEqual([50, -1, 50, -1]) && fixedControl.Log.SequenceEqual([65, -1, 65, -1]),
                          "user stop during a pause prevents automatic restart");
                    runtime.Apply(plan);
                    ticks += 1000;
                    check(sample(channels) && control.Log.Count == 4, "a new session ignores the previous reading");
                    Publish();
                    sample(channels);
                    check(runtime.IsRunning && control.Log.Last() == 50 && fixedControl.Log.Last() == 65,
                          "an explicit new approval can control again");
                    continue;
                }
            }

            switch (error)
            {
                case "Fan.ChannelChanged": ((Probe)output).Values["get_Name"] = "Other fan"; break;
                case "Fan.SourceMissing": device["get_Sensors"] = new[] { output, fixedOutput }; break;
                case "Fan.RestoreFailed":
                    control.FailRestore = true;
                    break;
                default:
                    source["get_Value"] = null;
                    break;
            }
            ticks += error == "Fan.RestoreFailed" ? 8510 : 1000;
            sample(channels);
            var fault = runtime.Snapshot.Fault ?? throw new InvalidOperationException($"Missing fault for {error}");
            check(!runtime.IsRunning && runtime.Snapshot.Waiting == null && runtime.Snapshot.Error == error && fault.Code == error,
                  $"{error}: stop with the specific failure");
            if (error == "Fan.RestoreFailed")
            {
                runtime.Stop();
                check(runtime.Snapshot.Error == error && fixedControl.Log.SequenceEqual([65, -1]),
                      "failed release prevents restart and still releases the other channel");
                continue;
            }
            check(control.Log.SequenceEqual([50, -1]) && fault.ChannelId == fan.Id && fault.ChannelName == fan.Name,
                  $"{error}: release once and retain the approved channel");
            if (error != "Fan.ChannelChanged")
                check(fault.SensorId == temperature.Id && fault.SensorName == temperature.Name,
                      $"{error}: retain the approved temperature source");
            if (error == "Fan.ReadingInvalid")
                check(fault.SampleUtc == stamp && fault.Value == null,
                      $"{error}: capture the sample time and actual reading");

            source["get_Value"] = 33f;
            runtime.Refresh();
            ticks += 1000;
            sample([]);
            check(runtime.Snapshot.Fault == fault && runtime.Snapshot.Error == error && !runtime.IsRunning,
                  $"{error}: preview cannot erase the fault or restart control");
            runtime.Stop();
            check(runtime.Snapshot.Fault == null && runtime.Snapshot.Error == null, $"{error}: explicit reset");
        }
    }
}
