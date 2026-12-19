using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.Core;
using Debug = System.Diagnostics.Debug;

namespace FanTemp.src.SystemServices
{
    public class HardwareValueProvider : IDisposable
    {
        private readonly Computer _computer;
        private readonly Settings _cfg;
        private readonly SensorMap _sensorMap;
        private readonly NetworkManager _networkManager;
        private readonly DiskManager _diskManager;
        private readonly FpsCounter _fpsCounter;
        private readonly object _lock;
        // 子服务与处理器
        private readonly PerformanceCounterManager _perfManager;
        private readonly ComponentProcessor _componentProcessor;

        // Tick 级智能缓存 (防止同帧重复计算)
        private readonly Dictionary<string, float?> _tickCache = new();

        // 对象级缓存：(Sensor对象)
        private Dictionary<string, ISensor> _manualSensorCache = new();

        // 配置版本追踪，用于自动触发预热
        private string _lastPrefCpuFan = "";
        private string _lastPrefCpuPump = "";
        private string _lastPrefCaseFan = "";
        private string _lastPrefCpuTemp = "";
        private string _lastPrefGpuTemp = "";
        private ISensor[] _cpuTemperature = [], _gpuTemperature = [];
        private long _nextCpuTemperatureRetry;
        private string _lastPrefMoboTemp = "";
        private string _lastPrefGpu = "";
        private CpuVoltage.Source _voltageSource;
        private List<FanMapper.Input> _fanInputs = [];
        private readonly CalibrationSampler _calibration = new();
        
        public HardwareValueProvider(Computer c, Settings s, SensorMap map, NetworkManager net, DiskManager disk, FpsCounter fpsCounter, PerformanceCounterManager perfManager, object syncLock)
        {
            _computer = c;
            _cfg = s;
            _sensorMap = map;
            _networkManager = net;
            _diskManager = disk;
            _fpsCounter = fpsCounter;
            _perfManager = perfManager;
            _lock = syncLock;

            // 初始化子服务
            _componentProcessor = new ComponentProcessor(c);
        }

        private void SelectProcessorTemperatures(SensorMap map)
        {
            _lastPrefCpuTemp = _cfg.PreferredCpuTemp;
            _lastPrefGpuTemp = _cfg.PreferredGpuTemp;
            _cpuTemperature = SensorTemperature.Select(
                _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu), _lastPrefCpuTemp);
            _nextCpuTemperatureRetry = 0;
            _gpuTemperature = SensorTemperature.Select(map.CachedGpu, _lastPrefGpuTemp);
        }

        // ★★★ [新增] 清空缓存并重新预热（当硬件重载或配置变更时调用） ★★★
        public void PreCacheAllSensors(SensorMap map)
        {
            var newCache = map.GetInternalMap();

            // 记录当前预热的配置版本
            var previousCpu = string.IsNullOrEmpty(_lastPrefCpuFan) ? _manualSensorCache.GetValueOrDefault("CPU.Fan") : null;
            _lastPrefCpuFan = _cfg.PreferredCpuFan;
            _lastPrefCpuPump = _cfg.PreferredCpuPump;
            _lastPrefCaseFan = _cfg.PreferredCaseFan;
            SelectProcessorTemperatures(map);
            _lastPrefMoboTemp = _cfg.PreferredMoboTemp;
            _lastPrefGpu = _cfg.PreferredGpu ?? "";
            _fanInputs = FanMapper.ScanAndMapFans(_computer, _cfg, newCache, previousCpu);
            if (!string.IsNullOrEmpty(_lastPrefMoboTemp))
            {
                newCache.Remove("MOBO.Temp");
                if (HardwareScanner.BoardSources(_computer, _lastPrefMoboTemp)
                    .FirstOrDefault(s => s.Value == _lastPrefMoboTemp).Sensor is { } temp)
                    newCache["MOBO.Temp"] = temp;
            }

            lock (_lock)
            {
                _manualSensorCache = newCache;
                _componentProcessor.ClearCache();
            }
        }

        public void ClearCache()
        {
            lock (_lock)
            {
                _manualSensorCache.Clear();
                _cpuTemperature = _gpuTemperature = [];
                _fanInputs.Clear();
                _tickCache.Clear();
                _componentProcessor.ClearCache();
            }
        }

        // Called while the hardware lock is held. The task hands off a separate snapshot,
        // never the mutable tick cache. Preserve missing samples as well as real zeroes.
        internal void CaptureMetrics(Dictionary<string, float?> readings, bool forceAll, bool preview = false)
        {
            foreach (var item in _cfg.MonitorItems)
            {
                if (!forceAll && !item.VisibleInPanel && !item.VisibleInTaskbar) continue;
                if (preview && item.Key is "CPU.Load" or "CPU.Clock" or "CPU.Voltage" or "MEM.Load" or "MOBO.Temp") continue;
                // Sample rates before releasing the hardware lock. A second UI read may time out
                // while fan control is polling, even when this tick already has a valid rate.
                if ((!preview && item.Key is "NET.Up" or "NET.Down" or "DATA.DayUp" or "DATA.DayDown" or
                    "DISK.Read" or "DISK.Write" or "FPS") ||
                    item.Key is "CPU.Load" or "CPU.Clock" or "CPU.Power" or "CPU.Temp" or "CPU.Voltage" or
                    "GPU.Load" or "GPU.Clock" or "GPU.Power" or "GPU.Temp" or "GPU.Voltage" or
                    "GPU.VRAM" or "MEM.Load" or "MOBO.Temp")
                    readings[item.Key] = GetValue(item.Key);
            }
        }

        internal void CaptureFans(FanReadings sample, bool includeSources)
        {
            sample.ResolveCpuFan(_fanInputs, _manualSensorCache, _cfg.PreferredCpuFan);
            if (includeSources) sample.AddInputs(_fanInputs, _manualSensorCache);
            void Bind(string key)
            {
                sample.Bind(key, _manualSensorCache.GetValueOrDefault(key));
                if (sample.Get(key) is int rpm) _tickCache[key] = rpm;
            }
            Bind("CPU.Fan");
            Bind("CPU.Pump");
            Bind("CASE.Fan");
            if (!_sensorMap.GpuReadings.Sleeping) Bind("GPU.Fan");
        }

        internal CalibrationReadings ReadLimits(long now, bool cpuActive, bool gpuActive) =>
            _calibration.Read(now, _computer, _sensorMap, _componentProcessor, cpuActive, gpuActive,
                _fanInputs, _manualSensorCache);

        // A sensor can be registered on the first hardware update, after settings were bound.
        internal void RefreshCpuTemperature(IHardware cpu)
        {
            if (_cpuTemperature.Length != 0 || string.IsNullOrEmpty(_lastPrefCpuTemp) ||
                Environment.TickCount64 < _nextCpuTemperatureRetry) return;
            _nextCpuTemperatureRetry = Environment.TickCount64 + 3000;
            _cpuTemperature = SensorTemperature.Select(cpu, _lastPrefCpuTemp);
        }

        internal void RefreshGpuSensors(IHardware gpu)
        {
            if (_sensorMap.RefreshGpuSensors(gpu)) PreCacheAllSensors(_sensorMap);
        }

        internal static (float? Percent, float TotalGB) ReadRam(Dictionary<string, ISensor> sensors)
        {
            static float? Gib(ISensor? sensor)
            {
                if (sensor?.Value is not float value || !float.IsFinite(value) || value < 0) return null;
                return sensor.SensorType switch
                {
                    SensorType.Data => value,
                    SensorType.SmallData => value / 1024f,
                    _ => null
                };
            }
            if (Gib(sensors.GetValueOrDefault("MEM.Used")) is float used &&
                Gib(sensors.GetValueOrDefault("MEM.Available")) is float available && used + available > 0)
                return (used / (used + available) * 100f, used + available);
            return (sensors.GetValueOrDefault("MEM.Load")?.Value is float load and >= 0 and <= 100 ? load : null, 0f);
        }

        // Populate the same tick cache used by the UI, history and local web view.
        internal bool SampleSystemMemory()
        {
            if (!_cfg.PreferSystemCounters) return false;
            var (load, total) = PerformanceCounterManager.GetMemoryData();
            if (!load.HasValue) return false;
            Settings.DetectedRamTotalGB = total;
            _tickCache["MEM.Load"] = load;
            return true;
        }

        internal bool SampleSystemDisk()
        {
            if (!string.IsNullOrEmpty(_cfg.PreferredDisk)) return false;
            // Automatic rates cover all disks. A missing direction must never select a single drive.
            (_tickCache["DISK.Read"], _tickCache["DISK.Write"]) = _perfManager.GetDiskRates(_cfg.PreferSystemCounters);
            if (_cfg.PreferSystemCounters && _perfManager.IsInitialized && _perfManager.GetDiskActive() is float active)
                _tickCache["DISK.Activity"] = Math.Min(active, 100);
            return true;
        }

        /// <summary>
        /// 每一轮更新开始时的准备工作（清空帧缓存、检查配置变更、更新电源状态）
        /// </summary>
        public void OnUpdateTickStarted()
        {
            lock (_lock)
            {
                _tickCache.Clear();

                bool gpuChanged = _lastPrefGpu != (_cfg.PreferredGpu ?? "");
                if (gpuChanged)
                {
                    _sensorMap.SetGpu(HardwareScanner.SelectGpu(_computer, _cfg.PreferredGpu ?? ""));
                }

                // 自动检测配置变更：如果用户更改了首选风扇/显卡，立即自动预热
                if (gpuChanged ||
                    _lastPrefCpuFan != _cfg.PreferredCpuFan ||
                    _lastPrefCpuPump != _cfg.PreferredCpuPump ||
                    _lastPrefCaseFan != _cfg.PreferredCaseFan ||
                    _lastPrefCpuTemp != _cfg.PreferredCpuTemp ||
                    _lastPrefGpuTemp != _cfg.PreferredGpuTemp ||
                    _lastPrefMoboTemp != _cfg.PreferredMoboTemp)
                {
                    PreCacheAllSensors(_sensorMap);
                }
            }
        }


        // ===========================================================
        // ===================== 公共取值入口 =========================
        // ===========================================================
        // Runs once on the opening thread. No fan mapping or counter queries here.
        internal Dictionary<string, float?> CaptureProcessorPreview()
        {
            SelectProcessorTemperatures(_sensorMap);
            _manualSensorCache = _sensorMap.GetInternalMap();
            var values = new Dictionary<string, float?>();
            CaptureMetrics(values, _cfg.WebServerEnabled, preview: true);
            return values;
        }

        private float? ReadCpuClock(bool startup)
        {
            string source = _cfg.PreferredCpuClock;
            // A portable copy can move to a CPU without that group. Keep the stored preference.
            if (!string.IsNullOrEmpty(source) && !_perfManager.IsCpuClockSourceUnsupported(source))
                return _perfManager.GetCpuFreq(source);
            return (_cfg.PreferSystemCounters ? _perfManager.GetCpuFreq() : null)
                ?? (startup ? null : _componentProcessor.GetCpuClock());
        }

        // Only the sampling worker advances these counters. The UI and web view read the copy.
        internal void CaptureStartup(Dictionary<string, float?> values)
        {
            bool Need(string key) => _cfg.WebServerEnabled || _cfg.IsAnyEnabled(key);
            if (Need("FPS")) values["FPS"] = _fpsCounter.GetFps();
            if (Need("DATA"))
            {
                var (up, down) = TrafficLogger.GetTodayStats();
                values["DATA.DayUp"] = up;
                values["DATA.DayDown"] = down;
            }
            if (Need("CPU.Clock")) values["CPU.Clock"] = ReadCpuClock(startup: true);
            if (!_cfg.PreferSystemCounters) return;
            if (Need("MEM.Load"))
                (values["MEM.Load"], Settings.DetectedRamTotalGB) = PerformanceCounterManager.GetMemoryData();
            if (Need("CPU.Load")) values["CPU.Load"] = _perfManager.GetCpuLoad();
            if (!_perfManager.IsInitialized || !string.IsNullOrEmpty(_cfg.PreferredDisk)) return;
            bool read = Need("DISK.Read"), write = Need("DISK.Write");
            if (!read && !write) return;
            var rates = _perfManager.GetDiskRates(true);
            if (read) values["DISK.Read"] = rates.Read;
            if (write) values["DISK.Write"] = rates.Write;
        }

        // User-selected display sensors must not change the thermal alarm's reference.
        internal float? GetAlertTemperature(string key)
        {
            if (!Monitor.TryEnter(_lock, 10)) return null;
            try
            {
                return key switch
                {
                    "CPU.Temp" => _componentProcessor.GetCpuTemp(),
                    "GPU.Temp" when !_sensorMap.GpuReadings.Sleeping => SensorTemperature.Gpu(_manualSensorCache, alert: true),
                    "MOBO.Temp" when _sensorMap.TryGetSensor(key, out var sensor) => SensorTemperature.BoardReading(sensor),
                    "DISK.Temp" => _diskManager.AlertTemperature,
                    _ => null
                };
            }
            finally { Monitor.Exit(_lock); }
        }

        public float? GetValue(string key)
        {
            bool lockTaken = false;
            try
            {
                Monitor.TryEnter(_lock, 10, ref lockTaken);
                if (!lockTaken) return null;
                if (_tickCache.TryGetValue(key, out var cached)) return cached;

                float? result = null;
                switch (key)
                {
                    case "CPU.Load":
                        result = (_cfg.PreferSystemCounters ? _perfManager.GetCpuLoad() : null) ?? _componentProcessor.GetCpuLoad();
                        break;
                    case "CPU.Clock":
                        result = ReadCpuClock(startup: false);
                        break;
                    case "CPU.Power":
                        result = _componentProcessor.GetCpuPower();
                        break;
                    case "CPU.Voltage":
                        var voltage = _sensorMap.Voltages.Read(_cfg.PreferredCpuVoltage);
                        if (_voltageSource != voltage.Kind)
                        {
                            var (label, shortLabel) = voltage.Kind switch
                            {
                                CpuVoltage.Source.VrOut => ("CPU VR VOUT", "VOUT"),
                                CpuVoltage.Source.Vcore => ("CPU Vcore", "Vcore"),
                                CpuVoltage.Source.Core => ("CPU Core", "Core V"),
                                CpuVoltage.Source.Vid => ("CPU VID", "VID"),
                                _ => ("", "")
                            };
                            InfoService.InfoService.Instance.InjectValue("PROP.Label.CPU.Voltage", label);
                            InfoService.InfoService.Instance.InjectValue("PROP.ShortLabel.CPU.Voltage", shortLabel);
                            _voltageSource = voltage.Kind;
                        }
                        result = voltage.Value;
                        break;

                    // 2. CPU.Temp
                    case "CPU.Temp":
                        result = string.IsNullOrEmpty(_lastPrefCpuTemp) ? _componentProcessor.GetCpuTemp()
                            : SensorTemperature.Selected(_cpuTemperature);
                        break;
                    case "GPU.Temp":
                        if (_sensorMap.GpuReadings.Sleeping) break;
                        result = string.IsNullOrEmpty(_lastPrefGpuTemp) ? SensorTemperature.Gpu(_manualSensorCache)
                            : SensorTemperature.Selected(_gpuTemperature);
                        break;

                    // 4. 每日流量
                    case "DATA.DayUp":
                        result = TrafficLogger.GetTodayStats().up;
                        break;
                    case "DATA.DayDown":
                        result = TrafficLogger.GetTodayStats().down;
                        break;

                    case "MEM.Load":
                        (result, Settings.DetectedRamTotalGB) = ReadRam(_manualSensorCache);
                        break;
                    case "GPU.Load":
                        result = _sensorMap.GpuReadings.Load;
                        break;
                    case "GPU.Clock":
                        result = _sensorMap.GpuReadings.Clock;
                        break;
                    case "GPU.Power":
                        result = _sensorMap.GpuReadings.Power;
                        break;
                    case "GPU.Voltage":
                        result = _sensorMap.GpuReadings.Voltage;
                        break;
                    case "GPU.VRAM":
                        bool shared = _sensorMap.CachedGpu is { } gpu && HardwareRules.ShouldUseSharedMemory(gpu);
                        (result, Settings.DetectedGpuVramTotalGB) = _sensorMap.GpuReadings.ReadMemory(shared);
                        break;

                    // Valid RPM values were captured in the tick cache alongside the fan page.
                    case "CPU.Fan":
                    case "CPU.Pump":
                    case "CASE.Fan":
                    case "GPU.Fan":
                        return null;

                    case "MOBO.Temp":
                        result = SensorTemperature.BoardReading(_manualSensorCache.GetValueOrDefault(key));
                        break;

                    case "FPS":
                        result = _fpsCounter.GetFps();
                        break;

                    // 电池
                    case "BAT.Percent":
                    case "BAT.Power":
                    case "BAT.Voltage":
                    case "BAT.Current":
                        result = BatteryService.GetBatteryValue(key, _manualSensorCache);
                        break;

                    // 默认分支：处理模糊匹配 (StartsWith/Contains)
                    default:
                        if (key.StartsWith("NET.", StringComparison.Ordinal)) result = _networkManager.GetValue(key);
                        else if (key.StartsWith("DISK.", StringComparison.Ordinal)) result = _diskManager.GetValue(key);
                        else result = _manualSensorCache.GetValueOrDefault(key)?.Value;
                        break;
                }
                if (result.HasValue && !float.IsFinite(result.Value)) result = null;
                return _tickCache[key] = result;
            }
            finally
            {
                if (lockTaken) Monitor.Exit(_lock);
            }
        }

        public void Dispose()
        {
        }
    }
}
