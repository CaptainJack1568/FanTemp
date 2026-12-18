using System;
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices
{
    /// <summary>
    /// 传感器匹配器 (原 SensorMap.NormalizeKey)
    /// 职责：负责将花里胡哨的原始传感器名称，识别为标准 Key (如 "CPU.Temp")
    /// 通俗易懂：这是"翻译官"，把硬件术语翻译成软件能懂的通用词
    /// </summary>
    public static class SensorMatcher
    {
        // 复用 HardwareRules 的字符串匹配，避免重复造轮子
        private static bool Has(string source, string sub) => HardwareRules.Has(source, sub);

        /// <summary>
        /// 尝试匹配传感器名称到标准 Key
        /// </summary>
        public static string? Match(IHardware hw, ISensor s)
        {
            string name = s.Name;
            var type = hw.HardwareType;

            if (type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                return s.SensorType == SensorType.Temperature ? SensorTemperature.GpuKey(name) : null;

            if (type == HardwareType.Memory) 
            {
                // [Critical Fix] 严格排除虚拟内存 (Virtual Memory)
                if (Has(hw.Name, "virtual") || Has(name, "virtual")) return null;
                
                // 1. 负载
                // ★★★ 增强版匹配：支持名称仅为 "Memory" 的负载传感器 (常见于 LibreHardwareMonitor) ★★★
                if (s.SensorType == SensorType.Load)
                {
                     if (Has(name, "memory")) return "MEM.Load";
                     // 兼容只有 "Load" 字样的传感器
                     if (name.Equals("Load", StringComparison.OrdinalIgnoreCase)) return "MEM.Load";
                }
                
                // 2. ★ 增强版匹配：同时接受 Data 和 SmallData
                if (s.SensorType == SensorType.Data || s.SensorType == SensorType.SmallData)
                {
                    if (Has(name, "used")) return "MEM.Used";
                    // [Fix] 恢复对 Free 的支持，防止部分系统 Available 传感器缺失或命名为 Free
                    if (Has(name, "available") || Has(name, "free")) return "MEM.Available";
                }
            }

            // --- Battery ---
            if (type == HardwareType.Battery)
            {
                if (s.SensorType == SensorType.Level && name == "Charge Level") return "BAT.Percent";
                if (s.SensorType == SensorType.Power)
                {
                    // 无论当前是充电还是放电，只要是 Power 类型的电池传感器，都进行映射。
                    return "BAT.Power";
                }
                if (s.SensorType == SensorType.Voltage) return "BAT.Voltage";
                if (s.SensorType == SensorType.Current) return "BAT.Current";
            }

            return null;
        }
    }
}
