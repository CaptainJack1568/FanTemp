using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace FanTemp.src.SystemServices
{
    public class FpsCounter : IDisposable
    {
        private readonly object _lifecycle = new();
        private readonly System.Threading.Timer _timer;
        private volatile bool _isRunning;
        private bool _disposed;
        private long _lastAccess;
        private long _retryAfter;
        private Process? _presentMonProc;
        private string? _sessionName;
        private readonly FpsSamples _samples = new();
        private readonly FpsRenderers _renderers = new();
        private static readonly string ExePath = Path.Combine(AppContext.BaseDirectory, "resources", "PresentMon", "PresentMon.exe");

        public FpsCounter(bool requested = false)
        {
            if (requested) _lastAccess = Environment.TickCount64;
            _timer = new System.Threading.Timer(Update, null, requested ? 0 : 500, 500);
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        private void OnProcessExit(object? sender, EventArgs e) => Dispose();

        // GetGUIThreadInfo(0) returns the foreground thread's active and focused windows.
        // Some launchers host a focused rendering window owned by a different PID.
        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size, Flags;
            public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out int pid);

        [DllImport("user32.dll")]
        private static extern nint GetForegroundWindow();

        public float? GetFps()
        {
            long now = Environment.TickCount64;
            Interlocked.Exchange(ref _lastAccess, now);
            if (!_isRunning) return null;

            var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
            nint active = GetGUIThreadInfo(0, ref info) && info.Active != 0 ? info.Active : GetForegroundWindow();
            int foreground = 0;
            if (active != 0) GetWindowThreadProcessId(active, out foreground);
            int focused = 0;
            if (info.Focus != 0 && info.Focus != active)
                GetWindowThreadProcessId(info.Focus, out focused);
            return _samples.GetFps(foreground, focused, now, _renderers);
        }

        // 采集、重启与释放串行处理。未请求 FPS 时不启动子进程。
        private void Update(object? state)
        {
            if (!Monitor.TryEnter(_lifecycle)) return;
            try
            {
                if (_disposed) return;
                long now = Environment.TickCount64;
                long requested = Interlocked.Read(ref _lastAccess);
                // A hidden panel can still request FPS for a 10-second history sample.
                if (requested == 0 || now - requested > 15_000)
                {
                    StopService();
                    return;
                }

                if (_presentMonProc == null)
                {
                    if (now < _retryAfter) return;
                    _retryAfter = now + 3000;
                    if (File.Exists(ExePath) && IsAdministrator()) StartService();
                    return;
                }

                // A static desktop can legitimately produce no frames. Only restart an exited collector.
                if (_presentMonProc.HasExited)
                {
                    StopService();
                    _retryAfter = now + 3000;
                    return;
                }

                _samples.Expire(now);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"FPS: {ex.Message}");
                StopService();
            }
            finally { Monitor.Exit(_lifecycle); }
        }

        private void StartService()
        {
            string session = $"FanTemp_FPS_{Guid.NewGuid():N}";
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = ExePath,
                Arguments = $"--session_name {session} --output_stdout --no_console_stats " +
                    "--no_track_gpu --no_track_display --no_track_input --v1_metrics",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (process == null) return;

            _sessionName = session;
            _presentMonProc = process;
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data)) Debug.WriteLine($"PresentMon: {e.Data}");
            };
            process.OutputDataReceived += (_, e) =>
            {
                if (!ReferenceEquals(Volatile.Read(ref _presentMonProc), process) || string.IsNullOrEmpty(e.Data)) return;
                _samples.Add(e.Data, Environment.TickCount64);
            };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            _isRunning = true;
        }

        private void StopService()
        {
            var process = Interlocked.Exchange(ref _presentMonProc, null);
            if (process == null) return;
            _isRunning = false;

            // 仅停止本实例本次启动生成的唯一 ETW 会话，不接管已有会话。
            try
            {
                if (_sessionName != null && !Environment.HasShutdownStarted)
                {
                    using var stop = Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.SystemDirectory, "logman.exe"),
                        Arguments = $"stop {_sessionName} -ets",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    stop?.WaitForExit(500);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Debug.WriteLine(ex.Message);
            }
            finally { _sessionName = null; }

            // 等待采集器自行退出。超时时仅处理之前启动的子进程句柄。
            try
            {
                if (!process.WaitForExit(300)) process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex) { Debug.WriteLine(ex.Message); }
            finally { process.Dispose(); }

            _samples.Clear();
        }

        /// <summary>
        /// 检查当前进程是否有管理员权限
        /// </summary>
        /// <returns>有管理员权限返回 true，否则返回 false</returns>
        public static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent()) {
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            lock (_lifecycle)
            {
                if (_disposed) return;
                _disposed = true;
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                _timer.Dispose();
                StopService();
            }
        }
    }

    // PresentMon emits one row per application Present(). Keep one second of
    // event times per swap chain, independent of stdout buffering or timer jitter.
    internal sealed class FpsSamples
    {
        private sealed class Chain(long tick, bool desktop)
        {
            public readonly bool Desktop = desktop;
            // Only the collector's OutputDataReceived handler changes the queue.
            private readonly Queue<double> _times = new();
            private double _last = -1;
            public long LastSeen = tick;
            public volatile float Rate;

            public void Add(double time, long now)
            {
                if (time <= _last) return;
                _last = time;
                while (_times.TryPeek(out double first) && time - first > 1.0) _times.Dequeue();
                _times.Enqueue(time);
                double seconds = time - _times.Peek();
                Rate = seconds >= 0.1 ? (float)((_times.Count - 1) / seconds) : 0;
                Volatile.Write(ref LastSeen, now);
            }
        }

        private readonly ConcurrentDictionary<(int Pid, ulong Address), Chain> _chains = new();
        private volatile int _lastTarget;

        public void Add(ReadOnlySpan<char> line, long now)
        {
            // --v1_metrics without display/GPU/input tracking has exactly ten columns.
            // The executable name can contain a comma. The nine fields after it are fixed.
            Span<Range> fields = stackalloc Range[10];
            int end = line.Length;
            for (int i = fields.Length - 1; i > 0; --i)
            {
                int comma = line[..end].LastIndexOf(',');
                if (comma < 0) return;
                fields[i] = (comma + 1)..end;
                end = comma;
            }
            fields[0] = ..end;
            if (!int.TryParse(line[fields[1]], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) || pid <= 0)
                return;

            var name = line[fields[0]].Trim('"');
            if (name.IsEmpty ||
                name.Equals("FanTemp.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("PresentMon.exe", StringComparison.OrdinalIgnoreCase)) return;

            var address = line[fields[2]];
            if (address.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) address = address[2..];
            if (!ulong.TryParse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong chain) ||
                !double.TryParse(line[fields[7]], NumberStyles.Float, CultureInfo.InvariantCulture, out double time) ||
                !double.IsFinite(time) || time < 0) return;

            if (!_chains.TryGetValue((pid, chain), out var stream))
            {
                bool desktop = name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase);
                stream = _chains.GetOrAdd((pid, chain), new Chain(now, desktop));
            }
            stream.Add(time, now);
        }

        public float? GetFps(int foreground, int focused, long now, FpsRenderers? renderers = null)
        {
            // Opening our settings should not hide a game that continues to render.
            bool ownWindow = foreground == Environment.ProcessId;
            if (!ownWindow) _lastTarget = foreground;
            int target = ownWindow ? _lastTarget : foreground;
            float activeRate = 0, focusedRate = 0, desktopRate = 0;
            bool otherApps = false;
            foreach (var (key, chain) in _chains)
            {
                if (now - Volatile.Read(ref chain.LastSeen) > 1500 || chain.Rate <= 0) continue;
                if (chain.Desktop) desktopRate = Math.Max(desktopRate, chain.Rate);
                else if (key.Pid == target) activeRate = Math.Max(activeRate, chain.Rate);
                else if (target > 0 && key.Pid == focused) focusedRate = Math.Max(focusedRate, chain.Rate);
                else otherApps = true;
            }
            float fps = activeRate > 0 ? activeRate : focusedRate;
            if (fps == 0 && target > 0 && otherApps && renderers != null)
            {
                var children = renderers.ForWindow(target, now);
                foreach (var (key, chain) in _chains)
                    if (!chain.Desktop && now - Volatile.Read(ref chain.LastSeen) <= 1500 && children.Contains(key.Pid))
                        fps = Math.Max(fps, chain.Rate);
            }
            // When an app does not present its own frames, use DWM's actual Presents.
            // Do not add swap chains, guess the monitor Hz, or select an unrelated process.
            if (fps == 0) fps = desktopRate;
            return fps > 0 ? MathF.Round(fps) : null;
        }

        public void Expire(long now)
        {
            foreach (var (key, chain) in _chains)
                if (now - Volatile.Read(ref chain.LastSeen) > 5000)
                    _chains.TryRemove(key, out _);
        }

        public void Clear()
        {
            _chains.Clear();
            _lastTarget = 0;
        }
    }
}
