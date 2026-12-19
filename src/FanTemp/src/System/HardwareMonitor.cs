using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices; // ★★★ 新增：引用用于内存修剪的库
using LibreHardwareMonitor.Hardware;
using FanTemp.src.Core;
using System.Linq;
using System.Threading;

namespace FanTemp.src.SystemServices
{
    public sealed class HardwareMonitor : IDisposable
    {
        #region Singleton & Events
        public static HardwareMonitor? Instance { get; private set; }
        public event Action? OnValuesUpdated;
        #endregion

        #region Private Fields
        private readonly Settings _cfg;
        private readonly Computer _computer;
        private readonly object _lock = new object();
        private readonly object _startupLock = new();

        // 拆分出的子服务
        private readonly SensorMap _sensorMap;
        private readonly NetworkManager _networkManager;
        private readonly DiskManager _diskManager;
        private readonly FpsCounter _fpsCounter;
        private readonly HardwareValueProvider _valueProvider;

        // 性能计数器管理器
        private readonly PerformanceCounterManager _perfCounterManager;

        
        // 状态标记 (防止并发重载)
        private volatile bool _isReloading = false;
        private volatile bool _isOpening = false;
        private volatile bool _disposed;
        // Published snapshots contain numbers only. Never let the UI walk a partial hardware tree.
        private volatile Dictionary<string, float?> _processorPreview = [];
        private volatile Dictionary<string, float?>? _startupReadings = [];
        internal bool Starting => _startupReadings != null;
        internal Task Initialization { get; }

        // 计时器相关
        private double _secondAccumulator = 0;
        private long _secondsCounter = 0;
        private long _lastMaintenanceTick = Stopwatch.GetTimestamp();
        #endregion

        #region Public Properties
        // [新增] 允许 UI 层访问原始硬件树（用于硬件信息面板）
        public IComputer ComputerInstance => _computer;
        public object SyncLock => _lock;
        public FanRuntime Fans { get; }
        #endregion

        #region Constructor
        public HardwareMonitor(Settings cfg)
        {
            _cfg = cfg;

            // 1. 初始化 Computer
            _computer = new Computer(new FanRuntimeSettings())
            {
                // ★★★ 修正：强制开启 CPU ★★★
                // 必须始终为 true。如果依赖 IsAnyEnabled("")，当用户未开启任何 CPU 监控项时，
                // LHM 将不会初始化 CPU 节点。后续即使通过热切换开启了风扇监控，
                // 由于 RefreshHardwareConfig 仅切换 IsControllerEnabled 而不更新 IsCpuEnabled，
                // 依然无法读取到依赖 CPU 节点的传感器数据。
                IsCpuEnabled = true, 
                
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsNetworkEnabled = true,
                // 主板、控制器、存储与电池在首批读数就绪后，在同一棵硬件树上开启。
                IsPsuEnabled = false
            };

            // ★★★ [新增] 1. 初始化计数器管理器 (必须在 ValueProvider 之前) ★★★
            _perfCounterManager = new PerformanceCounterManager();

            // 2. 初始化服务
            _sensorMap = new SensorMap();
            _networkManager = new NetworkManager(_perfCounterManager);
            _diskManager = new DiskManager();
            _fpsCounter = new FpsCounter(cfg.IsAnyEnabled("FPS"));

            // ★★★ [修改] 2. 将 Manager 注入给 ValueProvider ★★★
            _valueProvider = new HardwareValueProvider(
                _computer, 
                cfg, 
                _sensorMap, 
                _networkManager, 
                _diskManager, 
                _fpsCounter, 
                _perfCounterManager, 
                _lock
            );

            Fans = new FanRuntime(_computer, _lock, ReloadComputerSafe);
            Instance = this;
            _perfCounterManager.InitializeAsync();
            Initialization = InitializeAsync();
        }
        #endregion

        #region Public Methods

        internal bool DiskTemperatureSampled => !_isOpening && _diskManager.TemperatureSampled;
        internal bool DiskTargetChanged => _diskManager.TargetChanged;

        internal float? GetAlertTemperature(string key) =>
            _isOpening || _disposed ? null : _valueProvider.GetAlertTemperature(key);

        internal List<(string Value, string Label)>? ListCpuClocks()
        {
            if (_disposed || !_perfCounterManager.CpuReady) return null;
            return _perfCounterManager.CpuClockOptions.Select(group => (group, LanguageManager.T(group switch
            {
                "P" => "Menu.PerformanceCores",
                "E" => "Menu.EfficiencyCores",
                _ => "Menu.LowPowerCores"
            }))).ToList();
        }

        internal List<(string Value, string Label)>? ListCpuVoltages()
        {
            if (_isOpening || _disposed || !Monitor.TryEnter(_lock, 20)) return null;
            try
            {
                if (_disposed) return [];
                List<(string Value, string Label)> options = [];
                void Add(string value, string label)
                {
                    if (_sensorMap.Voltages.Read(value).Value.HasValue) options.Add((value, label));
                }
                Add("VID", LanguageManager.T("Menu.CoreVid"));
                Add("VOUT", "VR VOUT");
                Add("Vcore", "Vcore");
                Add("Core", LanguageManager.T("Menu.CoreVoltage"));
                return options;
            }
            finally { Monitor.Exit(_lock); }
        }

        internal List<(string Value, string Label)>? ListTemperatureSources(string key, string preferredDevice)
        {
            if (_isOpening || _disposed || !Monitor.TryEnter(_lock, 20)) return null;
            try
            {
                if (_disposed) return [];
                if (key == "MOBO.Temp")
                    return HardwareScanner.BoardSources(_computer, _cfg.PreferredMoboTemp)
                        .Select(s => (s.Value, SensorTemperature.Label(s.Name, SensorTemperature.BoardReading(s.Sensor))))
                        .ToList();
                var device = key switch
                {
                    "CPU.Temp" => _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu),
                    "GPU.Temp" => string.IsNullOrEmpty(preferredDevice)
                        ? HardwareScanner.SelectGpu(_computer, "") : HardwareScanner.FindGpuByConfig(_computer, preferredDevice),
                    "DISK.Temp" => _diskManager.TemperatureDevice(_computer, preferredDevice, _cfg.LastAutoDisk),
                    _ => null
                };
                return SensorTemperature.Options(device);
            }
            finally { Monitor.Exit(_lock); }
        }

        public float? Get(string key)
        {
            return _startupReadings is { } startup ? startup.GetValueOrDefault(key) : _valueProvider.GetValue(key);
        }

        public string GetNetworkIP() => _networkManager.GetCurrentIP();

        // ★★★ [新增] 动态刷新硬件配置 (热切换) ★★★
        public void RefreshHardwareConfig()
        {
            // 1. 计算期望状态
            bool targetState = ShouldEnableController();

            // 2. 检查当前状态 (无需加锁，bool读写原子且 IsControllerEnabled 只是个属性)
            bool currentState = _computer.IsControllerEnabled;

            // 3. 如果状态一致，无需操作
            if (targetState == currentState) return;

            // ★★★ [需求变更] 关闭风扇/水泵不需要重载，仅首次开启时重载 ★★★
            // 避免关闭监控项时触发重载导致软件短暂卡顿或设备重连
            // 如果当前已开启 (true) 且目标是关闭 (false)，则保持开启状态，不执行重载
            if (currentState && !targetState)
            {
                System.Diagnostics.Debug.WriteLine($"[HotSwap] Controller disable requested but ignored to avoid reload (Latch Mode).");
                return;
            }

            // 4. 状态变更 (False -> True)，触发异步重载
            System.Diagnostics.Debug.WriteLine($"[HotSwap] Controller State Change: {currentState} -> {targetState}");

            // Fire-and-forget 异步任务，避免阻塞 UI
            Task.Run(() =>
            {
                // LHM 修改此属性时会直接增删设备，必须在共享锁内、关闭硬件树之后执行。
                ReloadComputerSafe(enableControllers: targetState);
            });
        }

        private long _lastBoardRead = -1000;
        // Allow normal timer jitter at 1 Hz without making faster displays poll the board every tick.
        internal static bool BoardReadDue(long elapsedMs) => elapsedMs >= 960;

        public void UpdateAll() => UpdateAll(false);

        internal (FanReadings Fans, Dictionary<string, float?> Readings) UpdateAll(
            bool readFans, bool includeSources = false, bool showHardware = false)
        {
            var sample = new FanReadings();
            bool opening = _isOpening;
            Dictionary<string, float?> readings = opening ? new(_processorPreview) : new(12);
            if (_disposed) return (sample, readings);

            // [Fix #290] 标记是否需要触发重载（因硬件变更或故障）
            bool needsReload = false;

            try
            {
                if (opening)
                {
                    // Serialize only with disposal, never wait on slow hardware discovery.
                    lock (_startupLock)
                    {
                        if (_disposed) return (sample, readings);
                        _valueProvider.CaptureStartup(readings);
                        _startupReadings = readings;
                    }
                    return (sample, readings);
                }

                // 1. 更新计时器
                long previousSecond = _secondsCounter;
                UpdateTiming();

                // 2. 计算更新需求
                var requirements = CheckUpdateRequirements();

                lock (_lock)
                {
                    if (_disposed) return (sample, readings);
                    _valueProvider.OnUpdateTickStarted();
                    if (_sensorMap.EnsureFresh(_computer, _cfg))
                        _valueProvider.PreCacheAllSensors(_sensorMap);

                    // Fast UI refresh rates must not hammer the motherboard controller.
                    long now = Environment.TickCount64;
                    bool pollBoard = (readFans || includeSources || requirements.NeedBoardFans || requirements.NeedMobo)
                        && BoardReadDue(now - _lastBoardRead);
                    if (pollBoard) _lastBoardRead = now;
                    _networkManager.ProcessUpdate(_computer, _cfg, requirements.NeedNet);
                    // The hardware tree displays raw sensors, including virtual memory.
                    bool pollMemory = (requirements.NeedMem && !_valueProvider.SampleSystemMemory()) || showHardware;
                    bool pollDiskSpeed = requirements.NeedDiskSpeed && !_valueProvider.SampleSystemDisk();
                    _diskManager.ProcessUpdate(_computer, _cfg, requirements.NeedDisk || pollDiskSpeed, pollDiskSpeed,
                        Environment.TickCount64);

                    foreach (var hw in _computer.Hardware)
                    {
                        if (hw.HardwareType == HardwareType.Cpu && (requirements.NeedCpu || showHardware || includeSources))
                        {
                            Fans.UpdateHardware(hw);
                            _valueProvider.RefreshCpuTemperature(hw);
                            continue;
                        }
                        
                        // [Fix #290] 显卡防闪退保护：双显卡切换时 Update 可能抛出异常
                        if (IsGpu(hw) && (requirements.NeedGpu || readFans || includeSources))
                        { 
                            if (!readFans && !ShouldUpdateGpuHardware(hw)) continue;

                            bool selected = ReferenceEquals(hw, _sensorMap.CachedGpu);
                            bool monitorLoad = selected && (requirements.ForceAll || _cfg.IsAnyEnabled("GPU.Load"));
                            if (WindowsGpuEngines.IsPoweredDown((hw as LibreHardwareMonitor.Hardware.Gpu.GenericGpu)?.DeviceId))
                            {
                                if (selected) _sensorMap.GpuReadings.RefreshEngines(hw, monitorLoad, sleeping: true);
                                continue;
                            }
                            try { Fans.UpdateHardware(hw); }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[GPU Error] Update failed: {ex.Message}");
                                needsReload = true;
                                continue;
                            }
                            _valueProvider.RefreshGpuSensors(hw);
                            if (selected)
                            {
                                var gpu = _sensorMap.GpuReadings;
                                gpu.RefreshEngines(hw, monitorLoad, sleeping: false);
                                if (requirements.ForceAll || includeSources || _cfg.IsAnyEnabled("GPU.Power")) gpu.RefreshPower(hw);
                            }
                            if (readFans) sample.Collect(hw);
                            continue; 
                        }

                        if (hw.HardwareType == HardwareType.Network && showHardware)
                        {
                            // Only the hardware tree needs the library's raw, per-device sensor values.
                            try { hw.Update(); }
                            catch (System.Net.NetworkInformation.NetworkInformationException) { }
                            continue;
                        }
                        if (hw.HardwareType == HardwareType.Memory && pollMemory) { Fans.UpdateHardware(hw); continue; }
                        if (hw.HardwareType == HardwareType.Battery && (requirements.NeedBat || showHardware)) { hw.Update(); continue; }

                        if (IsMoboOrCooler(hw))
                        {
                            if (pollBoard) UpdateWithSubHardware(hw);
                            if (readFans) sample.Collect(hw);
                            continue;
                        }
                    }
                    _valueProvider.CaptureMetrics(readings, requirements.ForceAll);
                    _valueProvider.CaptureFans(sample, includeSources);
                    sample.Limits = _valueProvider.ReadLimits(now, requirements.NeedCpu || includeSources,
                        requirements.NeedGpu || includeSources);
                    if (Starting) _startupReadings = null;
                }
                
                // 任务错峰执行 (调用 SystemOptimizer)
                // A background refresh can cross several whole seconds at once.
                for (long second = previousSecond + 1; second <= _secondsCounter; second++)
                    SystemOptimizer.RunMaintenanceTasks(second);
                
                OnValuesUpdated?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Monitor] Update failed: {ex.Message}");
                if (!opening) _startupReadings = null;
                sample = new FanReadings();
                readings.Clear();
            }

            // [Fix #290] 硬件故障自动恢复
            // 如果检测到 GPU 丢失或驱动崩溃，触发安全重载以刷新硬件列表
            if (needsReload && !_isReloading)
            {
                _isReloading = true;
                System.Diagnostics.Debug.WriteLine("[HardwareMonitor] Hardware change detected, triggering reload...");
                
                // 异步延迟重载，给硬件切换留出缓冲时间
                Task.Run(async () => 
                {
                    try
                    {
                        await Task.Delay(2000); // 等待 2秒让系统硬件列表稳定
                        ReloadComputerSafe();
                    }
                    finally
                    {
                        _isReloading = false;
                    }
                });
            }
            return (sample, readings);
        }

        public void CleanMemory(Action<int>? onProgress = null) => SystemOptimizer.CleanMemory(onProgress);

        public void Dispose()
        {
            Fans.Dispose();
            // ★★★ 核心修复：加锁！防止与正在运行的 UpdateAll() 冲突 ★★★
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _sensorMap.GpuReadings.Dispose();
                if (ReferenceEquals(Instance, this)) Instance = null;
                try 
                {
                    // 将 Close 操作放入锁内，确保此时 UpdateAll 不在运行
                    _computer.Close(); 
                }
                catch (Exception ex)
                {
                    // 吞掉关闭时的异常，防止弹窗报错困扰用户
                    System.Diagnostics.Debug.WriteLine($"Dispose Error: {ex.Message}");
                }
            }

            lock (_startupLock)
            {
                _valueProvider.Dispose();
                _perfCounterManager.Dispose();
                _fpsCounter.Dispose();
            }
            _networkManager.ClearCache();
            _diskManager.ClearCache(); // 漏掉的，补上
        }
        #endregion

        #region Private Helpers (Logic)

        private Task InitializeAsync()
        {
            _isOpening = true;
            return Task.Run(() =>
            {
                try
                {
                    lock (_lock)
                    {
                        if (_disposed) return;
                        _computer.Open();
                        try { PrepareFirstReadings(); }
                        catch (Exception ex) { Debug.WriteLine($"[Monitor] Preview unavailable: {ex.Message}"); }

                        // Only expose the fan runtime after every device group and binding is ready.
                        EnableRemainingDevices(ShouldEnableController());
                        WarmUpMotherboardSensors();
                        WarmUpBatterySensors();

                        _sensorMap.Rebuild(_computer, _cfg);
                        
                        // ★★★ [新增] 静态化预热：将所有传感器对象存入 Provider 缓存 ★★★
                        _valueProvider.PreCacheAllSensors(_sensorMap);
                        Fans.Opened();
                    }

                    // 首轮缓存就绪后再做历史记录禁用和内存整理，避免延后第一屏数据。
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3000);

                        lock (_lock)
                        {
                            if (_disposed) return;
                            DisableSensorHistory();
                        }

                        // 优化 T1：启动后大扫除
                        GC.Collect(2, GCCollectionMode.Forced, true, true);
                        SystemOptimizer.TrimWorkingSet();
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Init Error: {ex.Message}");
                    Fans.OpenFailed();
                }
                finally
                {
                    _isOpening = false;
                    _processorPreview = [];
                }
            });
        }

        private void EnableRemainingDevices(bool controllers)
        {
            _computer.IsMotherboardEnabled = true;
            if (controllers) _computer.IsControllerEnabled = true;
            _computer.IsStorageEnabled = true;
            _computer.IsBatteryEnabled = true;
        }

        private void PrepareFirstReadings()
        {
            var need = CheckUpdateRequirements();
            var gpu = need.NeedGpu ? HardwareScanner.SelectGpu(_computer, _cfg.PreferredGpu ?? "") : null;
            if (gpu != null)
            {
                _sensorMap.SetGpu(gpu);
                if (WindowsGpuEngines.IsPoweredDown((gpu as LibreHardwareMonitor.Hardware.Gpu.GenericGpu)?.DeviceId))
                    _sensorMap.GpuReadings.RefreshEngines(gpu, monitorLoad: false, sleeping: true);
                else if (need.ForceAll || _cfg.IsAnyEnabled("GPU.Power"))
                    _sensorMap.GpuReadings.RefreshPower(gpu);
            }
            if (need.NeedCpu && _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu) is { } cpu)
                Fans.UpdateHardware(cpu);
            // Do not make already available readings wait for the first GPU Engine PDH query.
            _processorPreview = _valueProvider.CaptureProcessorPreview();
            if (need.NeedNet)
            {
                // Prime the interface byte counters before the first full sample.
                _networkManager.ProcessUpdate(_computer, _cfg, true);
            }
            if (gpu != null && (need.ForceAll || _cfg.IsAnyEnabled("GPU.Load")))
                _sensorMap.GpuReadings.RefreshEngines(gpu, monitorLoad: true, _sensorMap.GpuReadings.Sleeping);
        }

        // ★★★ [新增] 动态判断是否需要开启控制器 ★★★
        private bool ShouldEnableController()
        {
            // 检查是否开启了任何需要读取外部控制器的监控项。
            // 主板温度走 Motherboard/SuperIO 硬件树，不应该因此打开 Controller 扫描。
            if (_cfg.IsAnyEnabled("CPU.Fan")) return true;
            if (_cfg.IsAnyEnabled("CPU.Pump")) return true;
            if (_cfg.IsAnyEnabled("CASE.Fan")) return true;
            return false;
        }

        internal static bool NeedsBoardRetry(IList<IHardware> hardware) =>
            hardware.Any(h => h.HardwareType == HardwareType.Motherboard) &&
            !hardware.Any(h => h.HardwareType == HardwareType.SuperIO ||
                h.SubHardware.Any(child => child.HardwareType == HardwareType.SuperIO));

        private void WarmUpMotherboardSensors()
        {
            // A busy ISA bus can leave the board present without its Super I/O group.
            // Reprobe only that group, once per open, before caching any sensor references.
            if (NeedsBoardRetry(_computer.Hardware))
            {
                try
                {
                    _computer.IsMotherboardEnabled = false;
                    _computer.IsMotherboardEnabled = true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[Monitor] Board probe failed: {ex.Message}");
                }
            }

            // 主板硬件树本来就是常开。启动时预热一次，保证主板温度即使暂未显示，
            // 也能在 SensorMap.Rebuild 阶段完成有效映射，后续打开显示项可直接读缓存。
            foreach (var hw in _computer.Hardware)
            {
                if (IsMotherboardSensorHardware(hw))
                {
                    try { UpdateWithSubHardware(hw); }
                    catch { }
                }
            }
        }

        private void WarmUpBatterySensors()
        {
            // 电池传感器在新版硬件库中可能需要先 Update 才会稳定暴露数值。
            // 只预热 Battery，避免恢复启动时全硬件 Update 带来的多显卡/磁盘卡顿。
            foreach (var hw in _computer.Hardware)
            {
                if (hw.HardwareType == HardwareType.Battery)
                {
                    try { hw.Update(); }
                    catch { }
                }
            }
        }

        private void UpdateTiming()
        {
            long now = Stopwatch.GetTimestamp();
            double timeDelta = Stopwatch.GetElapsedTime(_lastMaintenanceTick, now).TotalSeconds;
            _lastMaintenanceTick = now;
            if (timeDelta > 5.0) timeDelta = 0; // 防止休眠唤醒后的数据突刺

            // ★★★ [智能处理] 刷新率自适应逻辑 ★★★
            // 无论 UpdateAll 是 300ms 调一次还是 2s 调一次，
            // 我们都将时间累加，直到凑满 1秒，才增加 _secondsCounter。
            // 这样后续的 % 60, % 600 逻辑就是基于"真实时间"，而非"调用次数"。
            _secondAccumulator += timeDelta;
            while (_secondAccumulator >= 1.0)
            {
                _secondAccumulator -= 1.0;
                _secondsCounter++;
            }
        }

        private (bool ForceAll, bool NeedCpu, bool NeedGpu, bool NeedMem, bool NeedNet, bool NeedDisk, bool NeedDiskSpeed, bool NeedBat, bool NeedMobo, bool NeedBoardFans) CheckUpdateRequirements()
        {
            // === [优化开始] 精细化判断更新需求 ===
        
            // 1. 获取计数器状态
            bool forceAll = _cfg.WebServerEnabled;

            // 告警独立于监控项可见性，隐藏后也要更新对应的温度。
            bool needTemperatures = forceAll || _cfg.AlertTempEnabled;
            bool needCpu = needTemperatures || _cfg.IsAnyEnabled("CPU");
            bool needGpu = needTemperatures || _cfg.IsAnyEnabled("GPU");
            
            // 4. ★★★ [优化 1] 内存: 如果走了计数器，就不需要 LHM 轮询了 ★★★
            bool needMem = forceAll || _cfg.IsAnyEnabled("MEM");
            
            // 5. 网络: 保持不变
            bool needNet = forceAll || _cfg.IsAnyEnabled("NET") || _cfg.IsAnyEnabled("DATA");
            
            // 7. 电池: 只有在开启时才更新
            bool needBat = forceAll || _cfg.IsAnyEnabled("BAT");

            // 6. ★★★ [优化 2] 磁盘: 智能判断 ★★★
            // 只有当 (没开计数器 OR 指定了特定盘 OR 需要看温度) 时，才需要 LHM 介入
            bool needDiskTemp = _cfg.IsAnyEnabled("DISK.Temp");
            bool needDiskSpeed = forceAll || _cfg.IsAnyEnabled("DISK.Read") ||
                _cfg.IsAnyEnabled("DISK.Write") || _cfg.IsAnyEnabled("DISK.Activity");
            bool needDisk = forceAll || needDiskTemp;

            bool needMobo = needTemperatures || _cfg.IsAnyEnabled("MOBO") || _cfg.IsAnyEnabled("CPU.Voltage");
            bool needBoardFans = forceAll || _cfg.IsAnyEnabled("CPU.Fan") ||
                _cfg.IsAnyEnabled("CPU.Pump") ||
                _cfg.IsAnyEnabled("CASE.Fan");
            
            return (forceAll, needCpu, needGpu, needMem, needNet, needDisk, needDiskSpeed, needBat, needMobo, needBoardFans);
        }

        private void ReloadComputerSafe() => ReloadComputerSafe(enableControllers: false);

        internal bool CanRescan => !_disposed && !_isOpening && !_isReloading && !Fans.IsRunning && !Fans.IsTesting;

        internal void RescanHardware() => ReloadComputerSafe(ShouldEnableController(), manual: true);

        private void ReloadComputerSafe(bool enableControllers, bool manual = false)
        {
            try
            {
                lock (_lock)
                {
                    if (_disposed || (manual && !CanRescan)) return;
                    if (!manual && enableControllers && (_computer.IsControllerEnabled || !ShouldEnableController())) return;
                    Fans.Closing();
                    // 1. 清理业务缓存
                    _networkManager.ClearCache();
                    _diskManager.ClearCache();
                    _sensorMap.Clear();
                    
                    _valueProvider.ClearCache();
                    
                    // 清理扫描器缓存
                    HardwareScanner.ClearCache();

                    // 2. 清理字符串池
                    UIUtils.ClearStringPool();

                    // 3. 关闭旧硬件服务
                    _computer.Close();
                    
                    EnableRemainingDevices(enableControllers);
                    _computer.Open();
                    WarmUpMotherboardSensors();
                    WarmUpBatterySensors();

                    DisableSensorHistory();
                    _sensorMap.Rebuild(_computer, _cfg);
                    _valueProvider.PreCacheAllSensors(_sensorMap);
                    Fans.Opened();
                }

                // 4. 优化 T1：重置后再次修剪内存
                GC.Collect();
                SystemOptimizer.TrimWorkingSet();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HardwareMonitor] Reload failed: {ex.Message}");
                Fans.OpenFailed();
            }
        }

        // =========================================================
        // ★★★ 核心修复：禁用所有传感器的历史记录 ★★★
        // 这将阻止 LibreHardwareMonitor 在内存中保留 24 小时的数据缓存
        // =========================================================
        private void DisableSensorHistory()
        {
            try { _computer.Accept(new DisableHistoryVisitor(Fans)); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[MemoryFix] Failed: {ex.Message}"); }
        }

        // 递归更新子硬件，确保 SuperIO 刷新
        private void UpdateWithSubHardware(IHardware hw)
        {
            Fans.UpdateHardware(hw);
            foreach (var sub in hw.SubHardware) UpdateWithSubHardware(sub);
        }

        private static bool IsGpu(IHardware hw)
        {
            return hw.HardwareType == HardwareType.GpuNvidia || 
                   hw.HardwareType == HardwareType.GpuAmd || 
                   hw.HardwareType == HardwareType.GpuIntel;
        }

        private bool ShouldUpdateGpuHardware(IHardware hw)
        {
            var activeGpu = _sensorMap.CachedGpu;
            if (activeGpu == null) return true;

            // 当前面板只有一组 GPU 指标，刷新非当前显卡只会增加启动和轮询耗时。
            return ReferenceEquals(hw, activeGpu);
        }

        private static bool IsMoboOrCooler(IHardware hw)
        {
            return hw.HardwareType == HardwareType.Motherboard || 
                   hw.HardwareType == HardwareType.SuperIO || 
                   hw.HardwareType == HardwareType.Cooler;
        }

        private static bool IsMotherboardSensorHardware(IHardware hw)
        {
            return hw.HardwareType == HardwareType.Motherboard ||
                   hw.HardwareType == HardwareType.SuperIO;
        }
        #endregion

        #region Static UI Helpers (Delegated to HardwareScanner)
        public static string GenerateSmartName(ISensor sensor, IHardware hardware) => 
            HardwareScanner.GenerateSmartName(sensor, hardware, Instance!._computer);

        public static List<string> ListAllNetworks() => HardwareScanner.ListAllNetworks(Instance!._computer);

        public static List<string> ListAllDisks() => HardwareScanner.ListAllDisks(Instance!._computer);

        public static List<string> ListAllGpus()
        {
            lock (Instance!._lock)
                return HardwareScanner.ListAllGpus(Instance!._computer);
        }

        public static List<HardwareScanner.GpuOption> ListAllGpuOptions()
        {
            lock (Instance!._lock)
                return HardwareScanner.ListAllGpuOptions(Instance!._computer);
        }


        #endregion

        #region Inner Visitors
        /// <summary>
        /// 关闭未参与温控的传感器历史记录。
        /// </summary>
        private class DisableHistoryVisitor(FanRuntime fans) : IVisitor
        {
            public void VisitComputer(IComputer computer) => computer.Traverse(this);
            public void VisitHardware(IHardware hardware)
            {
                foreach (var sub in hardware.SubHardware) sub.Accept(this);
                foreach (var sensor in hardware.Sensors) VisitSensor(sensor);
            }
            public void VisitSensor(ISensor sensor)
            {
                // 控扇期间保留温源的最近时间戳，供失效检测使用。
                if (!fans.Tracks(sensor)) sensor.ValuesTimeWindow = TimeSpan.Zero;
            }
            public void VisitParameter(IParameter parameter) { }
        }

        #endregion
    }
}
