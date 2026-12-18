using System;
using System.Drawing;
using System.Linq; // 需要 Linq 来查询 Config
using FanTemp.src.Core;
using FanTemp.src.SystemServices.InfoService; // [New] For Plugin Color Override

namespace FanTemp
{
    public enum MetricRenderStyle
    {
        StandardBar, 
        TwoColumn,   
        TextOnly     
    }

    public class MetricItem
    {
        // [新增] 绑定原始配置对象，实现动态 Label
        public MonitorItemConfig BoundConfig { get; set; }

        private string _key = "";
        
        // [Optimization] 缓存 InfoService 查找键
        private string? _dashColorKey;
        private const string PluginPrefix = "DASH.";

        public string Key 
        { 
            get => _key;
            set 
            {
                _key = UIUtils.Intern(value);
                // 预计算查找键
                // [Fix] 使用 OrdinalIgnoreCase 并正确处理可空性
                if (_key.StartsWith(PluginPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    // 移除 "DASH." 前缀 (长度=5) 并追加 ".Color"
                    // 使用 Span 避免中间子字符串分配 (CA1845)
                    _dashColorKey = UIUtils.Intern(string.Concat(_key.AsSpan(PluginPrefix.Length), ".Color".AsSpan()));
                }
                else
                {
                    _dashColorKey = null;
                }
            } 
        }

        private string _label = "";
        public string Label 
        {
            get 
            {
                // [Refactor] 使用统一的 Label 解析器
                string labelResolved = MetricLabelResolver.ResolveLabel(BoundConfig);
                if (!string.IsNullOrEmpty(labelResolved)) return labelResolved;

                return _label;
            }
            set => _label = UIUtils.Intern(value);
        }
        
        private string _shortLabel = "";
        public string ShortLabel 
        {
            get 
            {
                // [Refactor] 使用统一的 Label 解析器
                string shortResolved = MetricLabelResolver.ResolveShortLabel(BoundConfig);
                if (!string.IsNullOrEmpty(shortResolved)) return shortResolved;

                return _shortLabel;
            }
            set => _shortLabel = UIUtils.Intern(value);
        }
        
        public float? Value { get; set; } = null;
        public string TextValue { get; set; } = null;

        // =============================
        // 缓存字段
        // =============================
        private float _cachedReading = float.NaN;
        private float _cachedTotalGB;
        private string? _cachedUnitFormat;
        private bool _cachedHorizontal; 
        private (bool Ac, bool Charging) _cachedPowerState = (false, false); // [Fix] 缓存完整电源状态
        private string _cachedNormalText = "";       // 完整文本 (值+单位)
        private string _cachedHorizontalText = "";   // 完整横屏文本
        
        // ★★★ [新增] 分离缓存 ★★★
        public string CachedValueText { get; private set; } = "";
        public string CachedUnitText { get; private set; } = "";
        public bool HasCustomUnit { get; private set; } = false; // 标记是否使用了自定义单位


        public int CachedColorState { get; private set; } = 0;
        public double CachedPercent { get; private set; } = 0.0;

        public Color GetTextColor(Theme t)
        {
            return UIUtils.GetStateColor(CachedColorState, t, true);
        }

        public string GetFormattedText(bool isHorizontal)
        {
            // [Debug & Fix] 1. Always update color state for Plugin Items FIRST
            if (_dashColorKey != null) // Use cached check
            {
                string colorVal = InfoService.Instance.GetValue(_dashColorKey);
                
                if (!string.IsNullOrEmpty(colorVal))
                {
                    if (int.TryParse(colorVal, out int state)) 
                    {
                        CachedColorState = state;
                    }
                }
                else
                {
                    CachedColorState = 0; // Default Safe if no color override
                }
            }

            // 2. Load Config (Optimized)
            var cfg = BoundConfig;
            if (cfg == null)
            {
                 // Fallback: This should rarely happen if initialized correctly
                 cfg = Settings.Load().MonitorItems.FirstOrDefault(x => x.Key == Key);
            }
            
            string userFormat = isHorizontal ? cfg?.UnitTaskbar : cfg?.UnitPanel;
            HasCustomUnit = !string.IsNullOrEmpty(userFormat);

            // 3. Return TextValue (Plugin/Dashboard items)
           if (TextValue != null) 
            {
                // [Optimization] 统一使用 MetricUtils 处理单位逻辑
                // 1. 获取默认单位 (自动处理：插件查InfoService，硬件查表)
                var ctx = isHorizontal ? MetricUtils.UnitContext.Taskbar : MetricUtils.UnitContext.Panel;
                string defUnit = MetricUtils.GetUnitStr(Key, null, ctx);

                // 2. 确定最终单位 (自动处理：用户设为Null时用默认，否则用自定义)
                string finalUnit = MetricUtils.GetDisplayUnit(Key, defUnit, userFormat);

                // 3. 智能拼接：如果文本里还没包含这个单位，就拼上去
                if (!string.IsNullOrEmpty(finalUnit) && !TextValue.EndsWith(finalUnit))
                {
                    return TextValue + finalUnit;
                }

                return TextValue;
            }

            if (Value is not float reading || !float.IsFinite(reading))
            {
                _cachedReading = float.NaN;
                CachedColorState = 0;
                CachedPercent = 0;
                CachedUnitText = "";
                return CachedValueText = "--";
            }

            // Text, colour and bar all describe the same sample.
            CachedPercent = MetricUtils.GetProgressValue(Key, reading);
            bool isBat = Key.StartsWith("BAT.", StringComparison.Ordinal);
            var currentPower = isBat ? MetricUtils.GetPowerStatus() : default;
            float totalGB = Key == "GPU.VRAM" ? Settings.DetectedGpuVramTotalGB :
                Key == "MEM.Load" ? Settings.DetectedRamTotalGB : 0;
            string? unitFormat = isHorizontal ? cfg?.UnitTaskbar : cfg?.UnitPanel;
            if (reading != _cachedReading || totalGB != _cachedTotalGB || unitFormat != _cachedUnitFormat ||
                isHorizontal != _cachedHorizontal || (isBat && _cachedPowerState != currentPower))
            {
                _cachedReading = reading;
                _cachedTotalGB = totalGB;
                _cachedUnitFormat = unitFormat;
                _cachedHorizontal = isHorizontal;
                if (isBat) _cachedPowerState = currentPower;
                string valNormal = MetricUtils.GetValueStr(Key, reading, dashboard: true);
                string unitNormal = MetricUtils.GetUnitStr(Key, reading, MetricUtils.UnitContext.Panel);
                string userFmtPanel = cfg?.UnitPanel;
                
                string finalUnitPanel = MetricUtils.GetDisplayUnit(Key, unitNormal, userFmtPanel);
                string valTaskbar = valNormal;
                if (Key is "CPU.Clock" or "GPU.Clock" && MetricUtils.IsClockUnit(userFmtPanel))
                    valNormal = MetricUtils.FormatClock(reading, userFmtPanel!);
                _cachedNormalText = valNormal + finalUnitPanel;

                // === 2. 更新任务栏缓存 (Taskbar/Horizontal) ===
                // 逻辑修正：任务栏模式下，必须使用 Taskbar 上下文 (例如不带 /s)
                string userFmtTaskbar = cfg?.UnitTaskbar;
                bool hasCustomTaskbar = !string.IsNullOrEmpty(userFmtTaskbar);
                
                string unitTaskbar = MetricUtils.GetUnitStr(Key, reading, MetricUtils.UnitContext.Taskbar);
                if (Key is "CPU.Clock" or "GPU.Clock" && MetricUtils.IsClockUnit(userFmtTaskbar))
                    valTaskbar = MetricUtils.FormatClock(reading, userFmtTaskbar!);
                string finalUnitTaskbar = MetricUtils.GetDisplayUnit(Key, unitTaskbar, userFmtTaskbar);
                _cachedHorizontalText = valTaskbar + finalUnitTaskbar;

                // 更新公共属性以便调试 (显示当前请求模式的值)
                if (isHorizontal)
                {
                    CachedValueText = valTaskbar;
                    CachedUnitText = finalUnitTaskbar;
                    HasCustomUnit = hasCustomTaskbar;
                }
                else
                {
                    CachedValueText = valNormal;
                    CachedUnitText = finalUnitPanel;
                    HasCustomUnit = !string.IsNullOrEmpty(userFmtPanel);
                }

                // Only calculate color if NOT a plugin item (already handled above)
                if (!Key.StartsWith("DASH."))
                {
                    CachedColorState = MetricUtils.GetState(Key, reading);
                }
                
            }
            return isHorizontal ? _cachedHorizontalText : _cachedNormalText;
        }

        public MetricRenderStyle Style { get; set; } = MetricRenderStyle.StandardBar;
        public Rectangle Bounds { get; set; } = Rectangle.Empty;

        public Rectangle LabelRect;   
        public Rectangle ValueRect;   
        public Rectangle BarRect;     
        public Rectangle BackRect;    
    }
}
