using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices
{
    /// <summary>
    /// 硬件扫描器：负责硬件的发现、列举和命名逻辑 (主要服务于 UI 设置)
    /// </summary>
    public static class HardwareScanner
    {
        private static List<string>? _cachedNetworkList = null;

        public sealed class GpuOption
        {
            public string Label { get; set; } = "";
            public string Value { get; set; } = "";
            public string Name { get; set; } = "";
        }

        /// <summary>
        /// 清除所有扫描缓存
        /// </summary>
        public static void ClearCache()
        {
            _cachedNetworkList = null;
        }

        /// <summary>
        /// 智能命名：将传感器与其所属硬件结合命名，并处理 SuperIO 芯片名的替换
        /// </summary>
        public static string GenerateSmartName(ISensor sensor, IHardware hardware, IComputer computer)
        {
            string hwName = hardware.Name;
            // 如果是 SuperIO，尝试替换为主板名
            if (hardware.HardwareType == HardwareType.SuperIO)
            {
                var mobo = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard);
                if (mobo != null) hwName = mobo.Name;
            }
            return $"{sensor.Name} [{hwName}]";
        }

        /// <summary>
        /// 列出所有网卡名称
        /// </summary>
        public static List<string> ListAllNetworks(IComputer computer)
        {
            if (_cachedNetworkList != null && _cachedNetworkList.Count > 0)
                return _cachedNetworkList.ToList();

            var list = computer.Hardware
                .Where(h => h.HardwareType == HardwareType.Network)
                .Select(h => h.Name).Distinct().ToList();

            if (list.Count > 0) _cachedNetworkList = list;
            return list.ToList();
        }

        /// <summary>
        /// 列出所有硬盘名称
        /// </summary>
        public static List<string> ListAllDisks(IComputer computer) =>
            DiskOptions(computer.Hardware).Select(x => x.Label).ToList();

        internal static IEnumerable<(IHardware Disk, string Label)> DiskOptions(IEnumerable<IHardware> devices)
        {
            foreach (var group in devices.Where(d => d.HardwareType == HardwareType.Storage)
                         .GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                foreach (var disk in group)
                    yield return (disk, group.Count() == 1 ? disk.Name : $"{disk.Name} [{disk.Identifier}]");
        }

        /// <summary>
        /// 列出所有显卡名称，供旧调用点使用。
        /// </summary>
        public static List<string> ListAllGpus(IComputer computer)
        {
            return ListAllGpuOptions(computer).Select(x => x.Label).ToList();
        }

        /// <summary>
        /// 列出所有显卡选项，Value 使用硬件 Identifier，避免同型号多显卡被合并。
        /// </summary>
        public static List<GpuOption> ListAllGpuOptions(IComputer computer)
        {
            var gpus = computer.Hardware.Where(IsGpuHardware).ToList();
            var nameCounts = gpus
                .GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var nameIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var list = new List<GpuOption>();

            foreach (var gpu in gpus)
            {
                string name = gpu.Name ?? "";
                nameIndexes.TryGetValue(name, out int currentIndex);
                currentIndex++;
                nameIndexes[name] = currentIndex;

                bool duplicatedName = nameCounts.TryGetValue(name, out int count) && count > 1;
                string label = duplicatedName ? $"{name} #{currentIndex}" : name;

                list.Add(new GpuOption
                {
                    Label = label,
                    Value = GetHardwareValue(gpu),
                    Name = name
                });
            }

            return list;
        }

        internal static IHardware? SelectGpu(IComputer computer, string preference) =>
            FindGpuByConfig(computer, preference) ??
            computer.Hardware.Where(IsGpuHardware).MinBy(HardwareRules.GetHwPriority);

        public static IHardware? FindGpuByConfig(IComputer computer, string configValue)
        {
            if (string.IsNullOrWhiteSpace(configValue)) return null;

            var gpus = computer.Hardware.Where(IsGpuHardware).ToList();
            var byIdentifier = gpus.FirstOrDefault(h =>
                string.Equals(GetHardwareValue(h), configValue, StringComparison.OrdinalIgnoreCase));
            if (byIdentifier != null) return byIdentifier;

            // 兼容旧配置：旧版本保存的是显卡名。若同名多卡，旧值无法唯一定位，交给自动模式。
            var byName = gpus.Where(h => string.Equals(h.Name, configValue, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count == 1 ? byName[0] : null;
        }

        public static GpuOption? FindGpuOptionByConfig(IComputer computer, string configValue)
        {
            if (string.IsNullOrWhiteSpace(configValue)) return null;

            var options = ListAllGpuOptions(computer);
            var byValue = options.FirstOrDefault(o =>
                string.Equals(o.Value, configValue, StringComparison.OrdinalIgnoreCase));
            if (byValue != null) return byValue;

            var byName = options.Where(o => string.Equals(o.Name, configValue, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count == 1 ? byName[0] : null;
        }

        public static bool IsGpuHardware(IHardware hw)
        {
            return hw.HardwareType == HardwareType.GpuNvidia ||
                   hw.HardwareType == HardwareType.GpuAmd ||
                   hw.HardwareType == HardwareType.GpuIntel;
        }

        private static string GetHardwareValue(IHardware hardware)
        {
            string identifier = hardware.Identifier?.ToString() ?? "";
            return string.IsNullOrWhiteSpace(identifier) ? (hardware.Name ?? "") : identifier;
        }

        // Called under the monitor lock. Existing "Sensor [Board]" values are safe
        // only if they still identify a single input. All new selections use the sensor path.
        internal static IEnumerable<(string Value, string Name, ISensor Sensor)> BoardSources(
            IComputer computer, string preference)
        {
            var inputs = new List<(string Legacy, ISensor Sensor)>();
            void Scan(IHardware hw)
            {
                if (IsGpuHardware(hw) || hw.HardwareType is HardwareType.Cpu or HardwareType.Storage
                    or HardwareType.Memory or HardwareType.Network) return;
                foreach (var sensor in hw.Sensors)
                    if (SensorTemperature.IsMeasurement(sensor))
                        inputs.Add((GenerateSmartName(sensor, hw, computer), sensor));
                foreach (var sub in hw.SubHardware) Scan(sub);
            }
            foreach (var hw in computer.Hardware) Scan(hw);
            foreach (var group in inputs.GroupBy(x => x.Sensor.Name).OrderBy(g => g.Key))
            {
                int ordinal = 0;
                foreach (var (legacy, sensor) in group)
                {
                    bool unique = group.Count() == 1 || group.Count(x => x.Legacy == legacy) == 1;
                    string value = unique && preference == legacy ? legacy : sensor.Identifier.ToString();
                    string label = group.Count() == 1 ? sensor.Name : unique ? legacy : $"{legacy} #{++ordinal}";
                    yield return (value, label, sensor);
                }
            }
        }
    }
}
