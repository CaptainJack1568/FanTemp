// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json;
using FanTemp.FanControl;

int checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
    checks++;
}

void Reject(Action operation, string message)
{
    try { operation(); }
    catch (InvalidDataException) { checks++; return; }
    catch (JsonException) { checks++; return; }
    throw new InvalidOperationException(message);
}

var settings = new FanSettings();
Check(!settings.Enabled && settings.IsValid() && settings.Profiles.Count == 4, "safe initial state");
var cpu = new FanRule { SensorId = "cpu", Hysteresis = 3, DelayMs = 800 };
cpu.ChangeUnit(10);
cpu.Values = [20, 20, 20, 20, 30, 50, 70, 70, 80, 90, 100];
var channel = new FanChannel { Id = "front", Rules = [cpu] };
settings.Profiles[0].Channels.Add(channel);
var engine = new FanEngine();
var sensors = new Dictionary<string, double> { ["cpu"] = 60, ["gpu"] = 55 };
FanDecision At(double degrees)
{
    sensors["cpu"] = degrees;
    return engine.Evaluate(channel, sensors);
}

Check(At(60) == new FanDecision(null, null, 0, false), "hardware by default");
channel.Mode = FanMode.Fixed;
channel.FixedPercent = 0;
Check(At(60).Percent == 0, "zero is distinct from hardware");
channel.FixedPercent = 106;
Check(At(60).MissingInput, "invalid fixed speed");
channel.FixedPercent = 50;
channel.Mode = FanMode.Curve;
Check(At(76).Percent == 70 && At(57).Percent == 70 && At(56).Percent == 50,
    "step hysteresis measured from plateau's first point");
Check(At(120).Percent == 100 && At(97).Percent == 100 && At(96).Percent == 90,
    "top endpoint hysteresis");
cpu.Auto = 40;
Check(At(40).Percent == 30 && At(37).Percent == 30 && At(36) == new FanDecision(null, null, 0, false),
    "low-temperature hand-off hysteresis");
Check(At(40).Percent == 30, "edge belongs to software");
engine.Reset();
Check(At(39).Percent is null, "profile reset clears held output");
cpu.Auto = 100;
Check(At(100).Percent == 100 && At(99).Percent is null, "maximum automatic threshold");
cpu.Step = false;
cpu.Auto = 0;
Check(At(40).Percent == 30 && At(55).Percent == 60 && At(48).Percent == 46,
    "linear interpolation ignores step hysteresis");
Check(At(45.5).Percent == 42 && At(44.5).Percent == 38, "LHM rounds to the nearest even temperature");
Check(At(0).Percent == 20 && At(115).Percent == 100, "curve endpoints");

var gpu = new FanRule { SensorId = "gpu", DelayMs = 1400 };
gpu.SetPoint(0, 75);
channel.Rules.Add(gpu);
Check(At(90) == new FanDecision(90, "cpu", 1400, false), "last software delay with highest CPU request");
Check(At(40) == new FanDecision(75, "gpu", 1400, false), "highest GPU request");
channel.Rules.Reverse();
Check(At(40) == new FanDecision(75, "gpu", 800, false), "source order affects delay only");
cpu.Auto = 60;
Check(At(40) == new FanDecision(75, "gpu", 1400, false), "hardware rule cannot override software delay");
gpu.Auto = 60;
Check(At(40) == new FanDecision(null, null, 0, false), "multiple automatic requests");
sensors.Remove("gpu");
Check(At(90) == new FanDecision(null, "gpu", 0, true), "missing bound sensor suppresses partial output");
sensors["gpu"] = 55;
foreach (double missing in new[] { -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
    Check(At(missing).MissingInput, "invalid temperature");

var draft = settings.DeepClone();
var copy = draft.Profiles[0].Channels[0].Rules[0];
copy.ChangeUnit(1);
copy.SetPoint(53, 57);
Check(copy.Values.Count == 101 && copy.Values[0] == 57 && copy.Values[54] == 75, "lower adjacent points");
copy.SetPoint(55, 93);
Check(copy.Values[^1] == 93 && gpu.Values[0] == 75 && gpu.Values.Count == 21, "raise without changing live rule");
copy.ChangeUnit(10);
Check(copy.Values.Count == 11 && copy.Values[5] == 50 && copy.Values[6] == 90, "coarse quantization");
copy.ChangeUnit(5);
Check(copy.Values.Count == 21 && copy.Values[11] == 50 && copy.Values[12] == 90, "fine sampling");
copy.SetPoint(10, 78);
Check(copy.Values[10] == 80 && copy.Values[11] == 80, "snap to nearest unit");
Check(draft.IsValid() && settings.Profiles[1].Channels.Count == 0, "independent profile drafts");
copy.Values.RemoveAt(0);
Check(!draft.IsValid() && settings.IsValid(), "invalid curve size");
Check(JsonSerializer.Deserialize<FanSettings>(JsonSerializer.Serialize(settings))!.IsValid(),
    "portable settings round trip");

// Files live exclusively under the test build output. No hardware or application startup.
string directory = Path.Combine(AppContext.BaseDirectory, "fixtures");
Directory.CreateDirectory(directory);
string preset = Path.Combine(directory, "curve.preset");
var source = settings.DeepClone();
source.Enabled = true;
source.Mode = 3;
source.IntervalMs = 400;
source.SensorNames["gpu"] = "GPU 核心";
var front = source.Profiles[0].Channels[0];
front.Name = "前风扇";
var sample = front.Rules[0];
sample.Step = false;
sample.DelayMs = 250;
sample.SetPoint(0, 10);
source.Profiles[1].Channels.Add(new FanChannel { Id = "silent", Name = "静音", Mode = FanMode.Fixed, FixedPercent = 47 });
source.Profiles[2].Channels.Add(new FanChannel { Id = "pump", Mode = FanMode.Hardware });
source.Profiles[3] = source.Profiles[0].DeepClone();
source.Profiles[3].Channels[0].Rules[0].ChangeUnit(1);

foreach (int unit in new[] { 1, 5, 10 })
{
    var curve = sample.DeepClone();
    curve.ChangeUnit(unit);
    FanPreset.Write(preset, curve);
    var restored = FanPreset.Read(preset);
    Check(restored.SensorId == "" && restored.Unit == unit && !restored.Step &&
          restored.DelayMs == 250 && restored.Auto == curve.Auto && restored.Values.SequenceEqual(curve.Values),
          "portable curve preset");
}
File.WriteAllText(preset, """{"unit":1,"value":[20,30]}""");
Reject(() => FanPreset.Read(preset), "truncated preset");
File.WriteAllText(preset, """{"unit":2,"value":[0,0,0,0,0,40,60,70,80,90,101]}""");
Reject(() => FanPreset.Read(preset), "invalid percentage");
File.WriteAllText(preset, """{"value":[],"value":[]}""");
Reject(() => FanPreset.Read(preset), "duplicate keys");
File.WriteAllText(preset, """{"unit":7,"value":[]}""");
Reject(() => FanPreset.Read(preset), "unknown precision");

string backup = Path.Combine(directory, "profiles.tfc");
FanBackup.Write(backup, source);
string saved = File.ReadAllText(backup);
Check(saved.Contains("FanTemp") && saved.Contains("前风扇") && saved.Contains("GPU 核心") &&
      !saved.Contains("Enabled") && source.Enabled, "readable backup does not export or change ownership");
var expected = source.DeepClone();
expected.Enabled = false;
var recovered = FanBackup.Read(backup);
Check(JsonSerializer.Serialize(recovered) == JsonSerializer.Serialize(expected), "full four-profile round trip");
recovered.Profiles[0].Channels[0].Rules[0].SetPoint(0, 100);
recovered.SensorNames["gpu"] = "changed";
Check(source.Profiles[0].Channels[0].Rules[0].Values[0] == 10 && source.SensorNames["gpu"] == "GPU 核心",
    "restored rules and aliases are independent");
Reject(() => FanBackup.Write(backup, draft), "prevent saving corrupt curves");
Check(File.ReadAllText(backup) == saved, "failed export preserves previous backup");
Reject(() => FanBackup.Write(preset, source), "reject curve preset destination");
Reject(() => FanBackup.Write(Path.Combine(directory, "settings.json"), source), "reject app settings destination");

string candidate = Path.Combine(directory, "input.tfc");
var document = System.Text.Json.Nodes.JsonNode.Parse(saved)!;
var payload = document["Settings"]!;
payload["Enabled"] = true;
File.WriteAllText(candidate, document.ToJsonString(), new System.Text.UTF8Encoding(true));
Check(!FanBackup.Read(candidate).Enabled, "manually inserted enable flag is ignored");
document["Product"] = "TempFanControl";
File.WriteAllText(candidate, document.ToJsonString());
Check(JsonSerializer.Serialize(FanBackup.Read(candidate)) == JsonSerializer.Serialize(expected),
    "pre-rename v1 backup keeps curves and cannot enable control");
foreach (var invalid in new[]
{
    saved.Replace("FanTemp", "OtherProduct"),
    saved.Replace("\"FormatVersion\": 1", "\"FormatVersion\": 99"),
    saved.Replace("\"FormatVersion\": 1", "\"FormatVersion\": 1, \"FormatVersion\": 1"),
    saved.Replace("\"IntervalMs\": 400", "\"IntervalMs\": 10"),
    saved.Replace("\"DelayMs\": 250", "\"DelayMs\": 10000"),
    saved.Replace("\"FixedPercent\": 47", "\"FixedPercent\": 150"),
    saved.Replace("\"GPU 核心\"", "null"),
    saved.Replace("\"Product\"", "\"Plugin\": \"unknown\", \"Product\""),
    saved[..^2],
    "null",
    "{}",
    new string('[', 30) + new string(']', 30)
})
{
    File.WriteAllText(candidate, invalid);
    Reject(() => FanBackup.Read(candidate), "reject malformed or incompatible backup");
}
payload["Profiles"]![0]!["Channels"]![0]!["Rules"]![0]!.AsObject().Remove("Values");
File.WriteAllText(candidate, document.ToJsonString());
Reject(() => FanBackup.Read(candidate), "missing curve must not be silently replaced");
using (var oversized = File.Create(candidate)) oversized.SetLength(4 * 1024 * 1024 + 1);
Reject(() => FanBackup.Read(candidate), "reject oversized input before parsing");
source.Mode = 1;
FanBackup.Write(backup, source);
Check(FanBackup.Read(backup).Mode == 1, "replace an existing backup atomically");

foreach (var path in args)
    Check(FanPreset.Read(path).IsValid(), Path.GetFileName(path));
Console.WriteLine($"{checks} checks passed. No hardware access.");
