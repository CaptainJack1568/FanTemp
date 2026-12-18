using System;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LibreHardwareMonitor.Hardware;
using FanTemp.src.Core;

namespace FanTemp.src.SystemServices
{
    public class NetworkManager
    {
        private readonly PerformanceCounterManager _perfManager;
        private readonly NetworkRates _rates = new();
        private float? _upload, _download;
        private string _preference = "";
        private static string _staticIPCache = "";
        private static DateTime _lastIPCheckTime = DateTime.MinValue;

        static NetworkManager()
        {
            // IP changes do not reset interface byte counters.
            NetworkChange.NetworkAddressChanged += (_, _) => _staticIPCache = "";
        }

        public NetworkManager(PerformanceCounterManager? perfManager = null)
        {
            _perfManager = perfManager ?? new PerformanceCounterManager();
        }

        public void ClearCache()
        {
            _rates.Clear();
            _upload = _download = null;
            _staticIPCache = "";
        }

        internal void ProcessUpdate(IComputer computer, Settings cfg, bool needNetwork)
        {
            if (_preference != cfg.PreferredNetwork)
            {
                _preference = cfg.PreferredNetwork;
                ClearCache();
            }
            if (!needNetwork)
            {
                _rates.Clear();
                _upload = _download = null;
                return;
            }

            Guid? selected = null;
            if (!string.IsNullOrEmpty(_preference))
            {
                foreach (var hw in computer.Hardware)
                {
                    if (hw.HardwareType != HardwareType.Network ||
                        !hw.Name.Equals(_preference, StringComparison.OrdinalIgnoreCase)) continue;
                    selected = AdapterId(hw.Identifier.ToString());
                    break;
                }
                if (!selected.HasValue)
                {
                    ClearCache();
                    return;
                }
            }

            var sample = _rates.Read(selected);
            _upload = sample?.Upload;
            _download = sample?.Download;
            if (sample is not { } value) return;

            long up = value.Sent, down = value.Received;
            // SMB is a system-wide estimate. Apply it once to the combined totals only.
            if (cfg.ExcludeSmbFromTotals && _perfManager.IsInitialized)
            {
                var smb = _perfManager.GetEstimatedSmbBytes(value.Seconds);
                up = Math.Max(0, up - smb.UpBytes);
                down = Math.Max(0, down - smb.DownBytes);
            }
            if (up == 0 && down == 0) return;
            cfg.SessionUploadBytes += up;
            cfg.SessionDownloadBytes += down;
            TrafficLogger.AddTraffic(up, down);
        }

        internal float? GetValue(string key) => key switch
        {
            "NET.Up" => _upload,
            "NET.Down" => _download,
            _ => null
        };

        internal static Guid? AdapterId(string identifier)
        {
            string path = Uri.UnescapeDataString(identifier);
            return path.StartsWith("/nic/", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(path.AsSpan(5), out var guid) ? guid : null;
        }

        public string GetCurrentIP()
        {
            if (!string.IsNullOrEmpty(_staticIPCache) && (DateTime.Now - _lastIPCheckTime).TotalSeconds < 30)
                return _staticIPCache;

            string? foundIP = null;
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (_preference.Length > 0 && (nic.Name.Equals(_preference, StringComparison.OrdinalIgnoreCase) ||
                        nic.Description.Equals(_preference, StringComparison.OrdinalIgnoreCase)))
                    {
                        foundIP = GetIPv4FromAdapter(nic) ?? foundIP;
                        break;
                    }
                    if (foundIP == null && !IsVirtualNetwork(nic.Description) && !IsVirtualNetwork(nic.Name))
                        foundIP = GetIPv4FromAdapter(nic);
                }
            }
            catch (NetworkInformationException) { }
            _staticIPCache = foundIP ?? "";
            _lastIPCheckTime = DateTime.Now;
            return _staticIPCache;
        }

        private static string? GetIPv4FromAdapter(NetworkInterface nic)
        {
            try
            {
                var props = nic.GetIPProperties();
                string? bestIP = null;

                foreach (var ip in props.UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        string ipStr = ip.Address.ToString();
                        
                        // [Fix #287] 忽略 APIPA (169.254.x.x) 地址
                        // 这些地址通常是 DHCP 失败时的临时地址，会导致网页版服务绑定错误
                        if (ipStr.StartsWith("169.254.")) continue;

                        // [Fix #206] 优先返回 192.168.x.x 类型的内网 IP
                        if (ipStr.StartsWith("192.168."))
                        {
                            return ipStr;
                        }

                        // 如果还没找到最佳 IP，暂时存第一个找到的 IPv4 作为兜底
                        if (bestIP == null)
                        {
                            bestIP = ipStr;
                        }
                    }
                }
                return bestIP;
            }
            catch { }
            return null;
        }

        private static bool IsVirtualNetwork(string name)
        {
            foreach (var keyword in _virtualNicKW)
                if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static readonly string[] _virtualNicKW = { "virtual", "vmware", "hyper-v", "hyper v", "vbox", "loopback", "tunnel", "tap", "tun", "bluetooth", "zerotier", "tailscale", "wan miniport" };
    }
}
