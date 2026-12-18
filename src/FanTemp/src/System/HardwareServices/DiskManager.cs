using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Storage;

namespace FanTemp.src.SystemServices
{
    public class DiskManager
    {
        private sealed record Sample(long Due, float? Default, string Source, float? Display,
            (long Read, long Write)? Bytes, bool Unavailable = false, bool Verify = false);
        private readonly Dictionary<IHardware, Sample> _samples = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, DriveInfo> _driveInfoCache = new();
        private (long Read, long Write, long Time)? _previous;
        private IHardware? _target;
        private string _preferred = "";
        private float? _temperature, _read, _write;

        internal bool TemperatureSampled { get; private set; }
        internal float? AlertTemperature { get; private set; }
        internal bool TargetChanged { get; private set; }
        internal static int AlertThreshold(Settings cfg) => Math.Min(cfg.AlertTempThreshold - 20, 60);

        public void ClearCache()
        {
            _samples.Clear();
            _driveInfoCache.Clear();
            TargetChanged = _target != null;
            _target = null;
            _previous = null;
            AlertTemperature = _temperature = _read = _write = null;
            TemperatureSampled = false;
        }

        // Called once per monitor tick under the hardware lock. The independent
        // fan controller still refreshes its own temperature sources as needed.
        internal void ProcessUpdate(IComputer computer, Settings cfg, bool needDisk, bool needDiskSpeed, long now)
        {
            TargetChanged = TemperatureSampled = false;
            AlertTemperature = _temperature = _read = _write = null;
            if (!needDisk)
            {
                if (_target != null || _samples.Count != 0) ClearCache();
                return;
            }

            var devices = computer.Hardware;
            if (_target == null || _preferred != cfg.PreferredDisk || !devices.Contains(_target))
            {
                _preferred = cfg.PreferredDisk;
                var next = SelectDisk(devices, _preferred, cfg.LastAutoDisk, needDiskSpeed);
                if (next != null && string.IsNullOrEmpty(_preferred)) cfg.LastAutoDisk = next.Name;
                TargetChanged = !ReferenceEquals(_target, next);
                if (TargetChanged) _previous = null;
                if (_target != null && !devices.Contains(_target)) _samples.Remove(_target);
                _target = next;
            }
            if (_target == null) return;
            if (!needDiskSpeed) _previous = null;

            try
            {
                bool needTemp = !needDiskSpeed || cfg.WebServerEnabled || cfg.IsAnyEnabled("DISK.Temp");
                _samples.TryGetValue(_target, out var cached);
                if (needTemp && cached is { Unavailable: false })
                {
                    // A change of display source reuses the last sensor snapshot, without a SMART read.
                    if (cached.Source != cfg.PreferredDiskTemp)
                        _samples[_target] = cached = cached with
                        {
                            Source = cfg.PreferredDiskTemp,
                            Display = DisplayTemperature(_target, cfg.PreferredDiskTemp, cached.Default)
                        };
                    AlertTemperature = cached.Default;
                    _temperature = cached.Display;
                }
                bool due = needTemp && (cached == null || now >= cached.Due);
                if (!needDiskSpeed && !due) return;

                var disk = _target as StorageDevice;
                var bytes = ReadBytes(disk);
                if (needDiskSpeed && bytes is { } current)
                {
                    if (_previous is { } previous && now > previous.Time)
                    {
                        _read = Rate(previous.Read, current.Read, now - previous.Time);
                        _write = Rate(previous.Write, current.Write, now - previous.Time);
                    }
                    _previous = (current.Read, current.Write, now);
                }
                else _previous = null;

                // The selected physical disk counters don't require an LHM update or SMART probe.
                bool directSpeed = needDiskSpeed && bytes == null;
                if (!due && (!directSpeed || (cached?.Unavailable == true && now < cached.Due))) return;
                if (disk?.Storage.IsDevicePowerOn == false)
                {
                    _samples[_target] = new(now + 30_000, null, "", null, null, Unavailable: true);
                    _temperature = AlertTemperature = null;
                    TemperatureSampled = true;
                    return;
                }
                if (cached is { Verify: false } && disk?.Storage.Nvme == null && IsIdle(cached.Bytes, bytes))
                {
                    _samples[_target] = cached with { Due = now + 30_000 };
                    return;
                }

                var before = disk?.Storage.LastUpdatedUtc;
                _target.Update();
                if (directSpeed)
                {
                    foreach (var s in _target.Sensors)
                    {
                        if (s.SensorType != SensorType.Throughput || s.Value is not float v || !float.IsFinite(v) || v < 0) continue;
                        if (SensorMap.Has(s.Name, "read")) _read ??= v;
                        if (SensorMap.Has(s.Name, "write")) _write ??= v;
                    }
                    // A throughput refresh isn't a new temperature measurement.
                    if (!due) return;
                }

                // LHM can throttle an update or reject an unavailable device. A cached hot
                // sample must never serve as the second independent measurement for an alarm.
                if (before != null && before == disk?.Storage.LastUpdatedUtc)
                {
                    _samples[_target] = new(now + 30_000, null, "", null, null, Unavailable: true);
                    _temperature = AlertTemperature = null;
                    TemperatureSampled = true;
                    return;
                }
                AlertTemperature = SensorTemperature.Read(FindBestTempSensor(_target));
                _temperature = DisplayTemperature(_target, cfg.PreferredDiskTemp, AlertTemperature);
                TemperatureSampled = true;
                bool verifyHot = cfg.AlertTempEnabled && AlertTemperature >= AlertThreshold(cfg) && cached?.Verify != true;
                _samples[_target] = new(now + (verifyHot ? 5_000 : 30_000), AlertTemperature,
                    cfg.PreferredDiskTemp, _temperature, bytes, Verify: verifyHot);
            }
            catch (Exception ex)
            {
                // A disconnected drive must not suppress other devices' updates or confirm a stale alert.
                System.Diagnostics.Debug.WriteLine($"[Disk] Update failed: {ex.Message}");
                // Valid byte deltas from this tick are independent of the temperature probe.
                AlertTemperature = _temperature = null;
                TemperatureSampled = true;
                _samples[_target] = new(now + 30_000, null, cfg.PreferredDiskTemp, null, null,
                    Unavailable: !_read.HasValue && !_write.HasValue);
            }
        }

        private static float? DisplayTemperature(IHardware disk, string source, float? automatic) =>
            string.IsNullOrEmpty(source) ? automatic : SensorTemperature.Selected(SensorTemperature.Select(disk, source));

        // Drop the first interval after a long pause, a reset or a missing counter.
        internal static float? Rate(long? previous, long? current, long elapsedMs) =>
            elapsedMs is > 0 and <= 35_000 && previous is long start && start >= 0 && current is long end && end >= start
                ? (float)((end - start) * 1000d / elapsedMs) : null;

        internal static bool IsIdle((long Read, long Write)? previous, (long Read, long Write)? current) =>
            previous.HasValue && previous == current;

        // Use cumulative byte counts from the partition manager. Match the disk number
        // exactly, never _Total, a same-model drive or a volume letter inferred from its name.
        private static (long Read, long Write)? ReadBytes(StorageDevice? disk)
        {
            if (disk?.Storage.StorageDeviceNumber is not uint number) return null;
            var (read, write) = ReadCounters(number.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return read.HasValue && write.HasValue ? (read.Value, write.Value) : null;
        }

        internal static (long? Read, long? Write) ReadCounters(string index)
        {
            try
            {
                var counters = new PerformanceCounterCategory("PhysicalDisk").ReadCategory();
                return SelectCounters(index, counters["Disk Read Bytes/sec"], counters["Disk Write Bytes/sec"]);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or UnauthorizedAccessException or ArgumentException) { return default; }
        }

        internal static (long? Read, long? Write) SelectCounters(string index,
            InstanceDataCollection? read, InstanceDataCollection? write)
        {
            if (index == "_Total") return (read?[index]?.RawValue, write?[index]?.RawValue);
            if (read == null || write == null) return default;
            foreach (string instance in read.Keys)
                if ((instance == index || instance.StartsWith(index + " ", StringComparison.Ordinal)) &&
                    write[instance] is { } written && read[instance] is { } received)
                    return (received.RawValue, written.RawValue);
            return default;
        }

        internal IHardware? TemperatureDevice(IComputer computer, string preference, string lastAuto) =>
            _target != null && _preferred == preference && computer.Hardware.Contains(_target)
                ? _target : SelectDisk(computer.Hardware, preference, lastAuto, false);

        // Inspect enumerated sensors without updating or waking other disks.
        private static IHardware? SelectDisk(IList<IHardware> devices, string preference, string lastAuto, bool needDiskSpeed)
        {
            if (!string.IsNullOrEmpty(preference))
                return HardwareScanner.DiskOptions(devices)
                    .FirstOrDefault(x => x.Label.Equals(preference, StringComparison.OrdinalIgnoreCase)).Disk;

            var systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\');
            IHardware? best = null;
            double bestScore = double.MinValue;
            foreach (var hw in devices)
            {
                if (hw.HardwareType != HardwareType.Storage) continue;
                if (!needDiskSpeed && FindBestTempSensor(hw) == null) continue;
                if (hw.Name == lastAuto) return hw;

                bool system = !string.IsNullOrEmpty(systemDrive) && (SensorMap.Has(hw.Name, systemDrive) ||
                    hw.Sensors.Any(s => SensorMap.Has(s.Name, systemDrive)));
                double score = system ? 1e9 : 0;
                foreach (var s in hw.Sensors)
                    if (s.SensorType == SensorType.Throughput && s.Value is float rate && float.IsFinite(rate))
                        score += rate;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = hw;
                }
            }
            return best;
        }

        internal float? GetValue(string key)
        {
            if (key == "DISK.Temp") return _temperature;
            if (key == "DISK.Read") return _read;
            if (key == "DISK.Write") return _write;

            // Logical volume usage is independent of the selected physical disk.
            var parts = key.Split('.');
            if (parts.Length != 3 || parts[1].Length != 1 || !char.IsLetter(parts[1][0]) || parts[2] != "Used")
                return null;

            string root = parts[1] + ":\\";
            try
            {
                if (!_driveInfoCache.TryGetValue(root, out var drive))
                    _driveInfoCache[root] = drive = new DriveInfo(root);
                if (drive.IsReady) return 100f - (float)((double)drive.TotalFreeSpace / drive.TotalSize * 100.0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            return null;
        }

        public static ISensor? FindBestTempSensor(IHardware hw)
        {
            ISensor? best = null;
            foreach (var s in hw.Sensors)
            {
                if (SensorTemperature.IsMeasurement(s))
                {
                    if (s.Name is "Temperature" or "Composite Temperature") return s;
                    if (best == null) best = s;
                }
            }
            return best;
        }
    }
}
