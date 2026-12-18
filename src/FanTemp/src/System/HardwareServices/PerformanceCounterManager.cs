using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FanTemp.src.SystemServices
{
    /// <summary>
    /// Windows 性能计数器统一管理器
    /// <para>按需读取原生系统指标和 Windows 性能计数器。</para>
    /// </summary>
    public class PerformanceCounterManager : IDisposable
    {
        // --- 核心计数器实例 ---
        private volatile WindowsCpuCounters? _cpu;
        private Task _initialization = Task.CompletedTask;
        private PerformanceCounter? _cpuLoadCounter;      // CPU 总使用率 (含内核时间)
        private PerformanceCounter? _cpuFreqCounter;      // Actual Frequency, MHz
        private PerformanceCounter? _diskReadCounter;     // 磁盘总读取速度
        private PerformanceCounter? _diskWriteCounter;    // 磁盘总写入速度
        private PerformanceCounter? _diskActiveCounter;   // 磁盘活动时间 (%)
        private (long? Read, long? Write, long At) _previousDisk;

        private PerformanceCounter? _smbClientReadCounter;
        private PerformanceCounter? _smbClientWriteCounter;
        private PerformanceCounter? _smbServerReadCounter;
        private PerformanceCounter? _smbServerWriteCounter;

        /// <summary>
        /// 标记计数器是否已完成初始化和预热。
        /// </summary>
        private volatile bool _initialized;
        public bool IsInitialized => _initialized;
        internal bool CpuReady => _cpu != null || _initialization.IsCompleted;

        /// <summary>
        /// 异步初始化所有计数器。
        /// <para>建议在程序启动时调用，运行在后台线程，避免阻塞 UI。</para>
        /// </summary>
        public void InitializeAsync()
        {
            _initialization = Task.Run(() =>
            {
                try
                {
                    // Establish both native baselines before the (sometimes slow) category lookup.
                    var cpu = new WindowsCpuCounters();
                    cpu.ReadLoad(null);
                    cpu.ReadClock();
                    _cpu = cpu;
                    _cpuLoadCounter = CreateCounter("Processor Information", "% Processor Time", "_Total") ??
                                      CreateCounter("Processor", "% Processor Time", "_Total");
                    // A hybrid CPU has no single base clock for converting _Total performance percentages.
                    _cpuFreqCounter = CreateCounter("Processor Information", "Actual Frequency", "_Total");

                    // 磁盘：读取物理磁盘总和 (_Total)
                    _diskReadCounter = CreateCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
                    _diskWriteCounter = CreateCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
                    _diskActiveCounter = CreateCounter("PhysicalDisk", "% Disk Time", "_Total"); // 任务管理器里的磁盘%

                    // SMB (内网流量)：使用 SMB Client/Server Shares 类别
                    // Client: Read/Write Bytes/sec
                    _smbClientReadCounter = CreateCounter("SMB Client Shares", "Read Bytes/sec", "_Total");
                    _smbClientWriteCounter = CreateCounter("SMB Client Shares", "Write Bytes/sec", "_Total");

                    // Server: Received/Sent Bytes/sec
                    _smbServerReadCounter = CreateCounter("SMB Server Shares", "Received Bytes/sec", "_Total");
                    _smbServerWriteCounter = CreateCounter("SMB Server Shares", "Sent Bytes/sec", "_Total");

                    // 3. ★关键步骤★：预热 (Pre-warming)
                    // PerformanceCounter 的机制是计算两次采样的时间差。
                    // 第一次调用 NextValue() 永远返回 0。
                    // 必须在这里先读一次，这样用户在 UI 上第一次看到数据时就是有值的。
                    // [Fix] 使用 SafeRead 代替直接调用 NextValue，防止某个计数器崩溃导致整个初始化失败 (#268)
                    
                    SafeRead(_cpuLoadCounter);
                    SafeRead(_cpuFreqCounter);
                    SampleDisk(true);
                    SafeRead(_diskActiveCounter);
                    
                    SafeRead(_smbClientReadCounter);
                    SafeRead(_smbClientWriteCounter);
                    SafeRead(_smbServerReadCounter);
                    SafeRead(_smbServerWriteCounter);

                    _initialized = true;
                }
                catch
                {
                    // 初始化失败通常是因为系统组件损坏 (如精简版 Windows)
                    // 这里只记录日志，IsInitialized 保持为 false，上层逻辑会自动回退到 LHM
                }
            });
        }

        /// <summary>
        /// 安全创建计数器的辅助方法
        /// </summary>
        private PerformanceCounter? CreateCounter(string category, string counter, string instance = "")
        {
            try
            {
                if (!PerformanceCounterCategory.CounterExists(counter, category)) return null;
                return string.IsNullOrEmpty(instance) 
                    ? new PerformanceCounter(category, counter) 
                    : new PerformanceCounter(category, counter, instance);
            }
            catch
            {
                return null;
            }
        }

        public float? GetCpuLoad()
        {
            float? timed = IsInitialized && SafeRead(_cpuLoadCounter) is float load and >= 0 and <= 100 ? load : null;
            return _cpu?.ReadLoad(timed) ?? timed;
        }

        internal IReadOnlyList<string> CpuClockOptions => _cpu?.ClockOptions ?? [];

        internal bool IsCpuClockSourceUnsupported(string? source) =>
            CpuReady && !string.IsNullOrEmpty(source) && !CpuClockOptions.Contains(source);

        public float? GetCpuFreq() => GetCpuFreq(null);

        public float? GetCpuFreq(string? source)
        {
            return _cpu?.ReadClock(source) ?? (IsInitialized && string.IsNullOrEmpty(source)
                ? ComponentProcessor.ValidClock(SafeRead(_cpuFreqCounter)) : null);
        }

        internal static (float? Percent, float TotalGB) PhysicalMemory(ulong total, ulong available)
        {
            if (total == 0 || available > total) return (null, 0);
            return ((float)((total - available) * 100d / total), total / 1073741824f);
        }

        internal static (float? Percent, float TotalGB) GetMemoryData()
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref status) ? PhysicalMemory(status.ullTotalPhys, status.ullAvailPhys) : default;
        }

        internal (float? Read, float? Write) GetDiskRates(bool preferSystemCounters) =>
            IsInitialized || _initialization.IsCompleted ? SampleDisk(preferSystemCounters) : default;

        private (float? Read, float? Write) SampleDisk(bool preferSystemCounters)
        {
            // Both paths read cumulative bytes for the same PhysicalDisk(_Total) instance.
            // A category snapshot does not open the drives or query SMART.
            long? read = null, write = null;
            if (preferSystemCounters && _diskReadCounter != null && _diskWriteCounter != null)
                (read, write) = (RawBytes(_diskReadCounter), RawBytes(_diskWriteCounter));
            if (!read.HasValue || !write.HasValue)
            {
                var totals = DiskManager.ReadCounters("_Total");
                read ??= totals.Read;
                write ??= totals.Write;
            }
            return DiskRates(read, write, Environment.TickCount64);
        }

        private static long? RawBytes(PerformanceCounter counter)
        {
            try { return counter.NextSample().RawValue; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        internal (float? Read, float? Write) DiskRates(long? read, long? write, long now)
        {
            var last = _previousDisk;
            _previousDisk = (read, write, now);
            long elapsed = now - last.At;
            return (DiskManager.Rate(last.Read, read, elapsed), DiskManager.Rate(last.Write, write, elapsed));
        }

        public float? GetDiskActive() => SafeRead(_diskActiveCounter);

        /// <summary>
        /// 用全机 SMB 计数器估算本周期的字节增量。
        /// </summary>
        /// <param name="seconds">距离上次采样的秒数</param>
        public (long UpBytes, long DownBytes) GetEstimatedSmbBytes(double seconds)
        {
            var rate = GetSmbTrafficRate();

            return ((long)(rate.UpRate * seconds), (long)(rate.DownRate * seconds));
        }

        /// <summary>
        /// 获取当前内网 SMB 流量速率 (Client + Server)
        /// <para>单位：Bytes/sec</para>
        /// </summary>
        private (float UpRate, float DownRate) GetSmbTrafficRate()
        {
            float up = 0;
            float down = 0;

            // 1. Client (Redirector)
            // Upload = Transmitted
            if (_smbClientWriteCounter != null) up += (SafeRead(_smbClientWriteCounter) ?? 0);
            // Download = Received
            if (_smbClientReadCounter != null) down += (SafeRead(_smbClientReadCounter) ?? 0);

            // 2. Server
            // Upload = Transmitted (别人下载我的文件)
            if (_smbServerWriteCounter != null) up += (SafeRead(_smbServerWriteCounter) ?? 0);
            // Download = Received (别人传文件给我)
            if (_smbServerReadCounter != null) down += (SafeRead(_smbServerReadCounter) ?? 0);

            return (up, down);
        }

        /// <summary>
        /// 包裹 try-catch 的读取，防止运行时因为系统组件重置导致的崩溃
        /// </summary>
        private float? SafeRead(PerformanceCounter? pc)
        {
            if (pc == null) return null;
            try
            {
                var val = pc.NextValue();
                return float.IsFinite(val) && val >= 0 ? val : null;
            }
            catch
            {
                return null; 
            }
        }

        public void Dispose()
        {
            if (_initialization.IsCompleted) DisposeCounters();
            else _ = _initialization.ContinueWith(_ => DisposeCounters(), TaskScheduler.Default);
        }

        private void DisposeCounters()
        {
            // 释放所有计数器资源
            _cpu?.Dispose();
            _cpuLoadCounter?.Dispose();
            _cpuFreqCounter?.Dispose();
            _diskReadCounter?.Dispose();
            _diskWriteCounter?.Dispose();
            _diskActiveCounter?.Dispose();
            
            // 释放 SMB 计数器
            _smbClientReadCounter?.Dispose();
            _smbClientWriteCounter?.Dispose();
            _smbServerReadCounter?.Dispose();
            _smbServerWriteCounter?.Dispose();
        }

        // --- Win32 API 内存结构体定义 ---
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}
