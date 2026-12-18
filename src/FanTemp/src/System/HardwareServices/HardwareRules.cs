using System;
using LibreHardwareMonitor.Hardware;

namespace FanTemp.src.SystemServices
{
    /// <summary>
    /// 硬件规则 (原 HardwareClassifier)
    /// 包含硬件优先级、显卡类型判断等核心业务规则
    /// 通俗易懂：这里定义了"什么样的硬件更好"、"什么样的显卡该用什么内存"
    /// </summary>
    public static class HardwareRules
    {
        // 字符串匹配辅助 (高性能版)
        public static bool Has(string source, string sub)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(sub)) return false;
            return source.AsSpan().Contains(sub.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 获取硬件优先级 (数字越小优先级越高，越强)
        /// 0: 顶级独显 / 1: 顶级核显 / 2: 中端 / 3: 低端 / 4: 其他 / 100: 垃圾
        /// </summary>
        public static int GetHwPriority(IHardware hw)
        {
            string name = hw.Name;
            
            // 1. 特殊处理：Microsoft Basic Render Driver 永远垫底
            if (name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)) return 100;

            // 2. Nvidia 显卡 (默认视为独显/最强)
            if (hw.HardwareType == HardwareType.GpuNvidia) return 0;

            // RX、Radeon Pro W 和 FirePro 是明确的独显系列。不能仅凭 Radeon 后有型号
            // 就把 780M、890M 等处理器集显排到 NVIDIA 等独显之前。
            if (hw.HardwareType == HardwareType.GpuAmd)
            {
                return Has(name, " RX ") || Has(name, "Radeon Pro W") || Has(name, "FirePro") ? 0 : 2;
            }

            // 4. Intel 显卡
            if (hw.HardwareType == HardwareType.GpuIntel)
            {
                if (!ShouldUseSharedMemory(hw)) return 0;
                if (Has(name, "Arc")) return 1;

                // Iris -> 优先级 2
                if (name.Contains("Iris", StringComparison.OrdinalIgnoreCase)) return 2;

                // UHD -> 优先级 3
                if (name.Contains("UHD", StringComparison.OrdinalIgnoreCase)) return 3;
            }

            // 其他 -> 优先级 4
            return 4;
        }

        /// <summary>
        /// 判断是否为独显版 Arc (A/B/Pro 系列)
        /// </summary>
        public static bool IsDiscreteArc(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int arc = name.IndexOf("Arc", StringComparison.OrdinalIgnoreCase);
            if (arc < 0) return false;
            // 只匹配 Arc 后面的型号，如 A770、B580、Pro A40，不能匹配 Arc 本身。
            for (int i = arc + 3; i + 2 < name.Length; i++)
                if (name[i] == ' ' && name[i + 1] is 'A' or 'a' or 'B' or 'b' && char.IsAsciiDigit(name[i + 2]))
                    return true;
            return false;
        }

        /// <summary>
        /// 判断是否应该使用共享内存 (Shared Memory)
        /// </summary>
        public static bool ShouldUseSharedMemory(IHardware hw)
        {
            if (hw.HardwareType != HardwareType.GpuIntel) return false;
            // LHM 直接区分 Intel 集显和独显。仅在没有该标识时按型号判断。
            string? id = hw.Identifier?.ToString();
            if (id?.StartsWith("/gpu-intel-integrated/", StringComparison.OrdinalIgnoreCase) == true) return true;
            if (id?.StartsWith("/gpu-intel/", StringComparison.OrdinalIgnoreCase) == true) return false;
            return !IsDiscreteArc(hw.Name);
        }
    }
}
