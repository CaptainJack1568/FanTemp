using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.Core;

namespace FanTemp.src.SystemServices
{
    /// <summary>
    /// 核心服务：负责将物理硬件传感器映射为标准 Key (如 CPU.Temp)
    /// </summary>
    public class SensorMap
    {
        // 核心映射字典
        private readonly Dictionary<string, ISensor> _map = new();
        
        internal CpuVoltage Voltages { get; private set; } = new();
        
        // 显卡硬件缓存 (用于快速定位)
        public IHardware? CachedGpu { get; private set; }
        internal GpuTelemetry GpuReadings { get; private set; } = new([]);

        private DateTime _lastMapBuild = DateTime.MinValue;
        
        // ★★★ [优化 1] 移除了全系统传感器指纹相关字段 ★★★
        private readonly object _lock = new object();
        
        // ★★★ [新增] 配置引用 ★★★
        private Settings _cfg;

        private long _nextGpuCheck;
        private long _nextSensorCheck;
        private ISensor[] _gpuSensors = [];

        public bool EnsureFresh(Computer computer, Settings cfg)
        {
            if ((DateTime.Now - _lastMapBuild).TotalMinutes > 10)
            {
                Rebuild(computer, cfg);
                return true;
            }

            // 启动时独显可能比核显晚出现。只检查 LHM 已列出的设备，无需重新打开硬件。
            if (Environment.TickCount64 < _nextGpuCheck) return false;
            _nextGpuCheck = Environment.TickCount64 + 5000;
            var gpu = HardwareScanner.SelectGpu(computer, cfg.PreferredGpu ?? "");
            if (ReferenceEquals(gpu, CachedGpu)) return false;
            SetGpu(gpu);
            return true;
        }

        internal void SetGpu(IHardware? gpu)
        {
            lock (_lock)
            {
                bool changed = !ReferenceEquals(CachedGpu, gpu);
                if (changed) Settings.DetectedGpuVramTotalGB = 0;
                CachedGpu = gpu;
                _nextSensorCheck = 0;
                var sensors = gpu?.Sensors ?? [];
                // Rebuilding the map after device discovery must not discard the first engine sample.
                MapGpuSensors(sensors, changed || !_gpuSensors.SequenceEqual(sensors, ReferenceEqualityComparer.Instance));
            }
        }

        // 首次 Update 后立即检查，后续低频比较传感器引用。0% 是有效负载，不触发重扫。
        internal bool RefreshGpuSensors(IHardware gpu)
        {
            if (!ReferenceEquals(gpu, CachedGpu) || Environment.TickCount64 < _nextSensorCheck) return false;
            lock (_lock)
            {
                _nextSensorCheck = Environment.TickCount64 + 3000;
                var sensors = gpu.Sensors;
                if (_gpuSensors.SequenceEqual(sensors, ReferenceEqualityComparer.Instance)) return false;
                MapGpuSensors(sensors);
                return true;
            }
        }

        private void MapGpuSensors(ISensor[] sensors, bool resetTelemetry = true)
        {
            foreach (var key in _map.Keys.Where(k => k.StartsWith("GPU.", StringComparison.Ordinal)).ToArray())
                _map.Remove(key);

            _gpuSensors = sensors;
            if (resetTelemetry)
            {
                GpuReadings.Dispose();
                GpuReadings = new(sensors, CachedGpu);
            }
            if (CachedGpu == null) return;
            foreach (var sensor in sensors)
            {
                var key = SensorMatcher.Match(CachedGpu, sensor);
                if (key == null) continue;
                if (!_map.TryGetValue(key, out var current) || (Has(current.Name, "D3D") && !Has(sensor.Name, "D3D")))
                    _map[key] = sensor;
            }

            var fan = sensors.FirstOrDefault(s => s.SensorType == SensorType.Fan);
            if (fan != null) _map["GPU.Fan"] = fan;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _map.Clear();
                Voltages = new();
                SetGpu(null);
                // _lastSensorFingerprint = 0; // 已移除
            }
        }



        public bool TryGetSensor(string key, out ISensor? sensor)
        {
            lock (_lock)
            {
                return _map.TryGetValue(key, out sensor);
            }
        }

        /// <summary>
        /// [新增] 获取内部映射的副本，用于 HardwareValueProvider 的静态化预热
        /// </summary>
        public Dictionary<string, ISensor> GetInternalMap()
        {
            lock (_lock)
            {
                return new Dictionary<string, ISensor>(_map);
            }
        }

        // =======================================================================
        // [核心] 构建传感器映射与缓存 (最复杂的构建逻辑)
        // =======================================================================
        public void Rebuild(Computer computer, Settings cfg) // ★ 签名修改
        {
            _cfg = cfg;
            // 1. 准备临时容器 (线程安全)
            var newMap = new Dictionary<string, ISensor>(StringComparer.OrdinalIgnoreCase); // 使用忽略大小写的比较器，减少字符串重复
            var voltages = new CpuVoltage();
            
            // ★★★ [新增] 临时列表：用于智能匹配 ★★★
            // 注意：这里不再在递归中直接处理风扇匹配，而是收集起来统一交给 ScanAndMapFans 处理
            // 但为了保持原代码结构，我们依然用candidates收集主板相关数据
            var candidatesMoboTemps = new List<ISensor>(capacity: 10); // 预设容量，减少扩容开销

            var selectedGpu = HardwareScanner.SelectGpu(computer, cfg.PreferredGpu ?? "");

            // 局部递归函数
            void RegisterTo(IHardware hw)
            {
                // 只在 SetGpu 中注册所选适配器，避免缺失指标从另一张显卡补齐。
                if (HardwareScanner.IsGpuHardware(hw)) return;
                if (hw.HardwareType == HardwareType.Cpu) voltages.TrackCpu(hw);

                // ★★★ [新增] 收集主板/SuperIO 传感器 ★★★
                if (hw.HardwareType == HardwareType.Motherboard || hw.HardwareType == HardwareType.SuperIO)
                {
                    foreach (var s in hw.Sensors)
                    {
                        // 风扇数据由后续 ScanAndMapFans 全局扫描，这里只收集温度备用
                        if (s.SensorType == SensorType.Temperature) candidatesMoboTemps.Add(s);
                    }
                }

                // --- 普通传感器映射 ---
                foreach (var s in hw.Sensors)
                {
                    if (s.SensorType == SensorType.Voltage) voltages.Add(hw.HardwareType, hw.Name, s);
                    string? key = SensorMatcher.Match(hw, s);
                    if (!string.IsNullOrEmpty(key)) newMap.TryAdd(key, s);
                }

                foreach (var sub in hw.SubHardware) RegisterTo(sub);
            }

            foreach (var hw in computer.Hardware) RegisterTo(hw);
            
            if (SensorTemperature.Board(candidatesMoboTemps) is { } board)
                newMap["MOBO.Temp"] = board;

            // 2. 原子交换数据 (加锁)
            lock (_lock)
            {
                _map.Clear();
                foreach (var kv in newMap) _map[kv.Key] = kv.Value;
                
                Voltages = voltages;
                SetGpu(selectedGpu);
                _nextGpuCheck = Environment.TickCount64 + 5000;
                
                _lastMapBuild = DateTime.Now;
                // ★★★ [优化 3] 指纹记录已移除 ★★★
            }
        }

        // 复用 HardwareRules 的字符串匹配，避免重复造轮子
        public static bool Has(string source, string sub) => HardwareRules.Has(source, sub);
    }
}
