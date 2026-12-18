using FanTemp.src.Core;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace FanTemp
{
    public enum LayoutMode
    {
        Horizontal,
        Taskbar
    }

    public class HorizontalLayout
    {
        private readonly Theme _t;
        private readonly LayoutMode _mode;
        private readonly Settings _settings;

        private readonly int _padding;
        private int _rowH;
        private readonly Dictionary<string, int> _rateWidths = new(4);

        // DPI
        private readonly float _dpiScale;

        public int PanelWidth { get; private set; }

        public HorizontalLayout(Theme t, int initialWidth, LayoutMode mode, Settings? settings = null)
        {
            _t = t;
            _mode = mode;
            _settings = settings ?? Settings.Load();

            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                _dpiScale = g.DpiX / 96f;
            }

            _padding = t.Layout.Padding;

            if (mode == LayoutMode.Horizontal)
                _rowH = Math.Max(t.FontItem.Height, t.FontValue.Height);
            else
                _rowH = 0; // 任务栏模式稍后根据 taskbarHeight 决定

            PanelWidth = initialWidth;
        }

        /// <summary>
        /// Build：横屏/任务栏共用布局
        /// </summary>
        public int Build(List<Column> cols, int taskbarHeight = 32)
        {
            if (cols == null || cols.Count == 0) return 0;
            
            var s = _settings.GetStyle();
            int pad = _padding;
            int padV = _padding / 2;
            bool isTaskbarSingle = (_mode == LayoutMode.Taskbar && _settings.TaskbarSingleLine);
            bool isHorizontalSingle = (_mode == LayoutMode.Horizontal && _settings.HorizontalSingleLine);

            if (_mode == LayoutMode.Taskbar)
            {
                padV = 0;
                _rowH = isTaskbarSingle ? taskbarHeight : taskbarHeight / 2;
            }

            int totalWidth = pad * 2;
            float dpi = _dpiScale;

            Font? taskbarFont = _mode == LayoutMode.Taskbar ? UIUtils.GetFont(s.Font, s.Size, s.Bold) : null;
            int inner = (int)Math.Round((taskbarFont != null || _settings.HorizontalFollowsTaskbar
                ? s.Inner : _settings.HorizontalInnerSpacing) * dpi);
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                foreach (var col in cols)
                {
                    col.ColumnWidth = taskbarFont != null
                        ? MeasureTaskbarColumn(g, col, taskbarFont, inner)
                        : Math.Max(MeasureHorizontalItem(g, col.Top, inner), MeasureHorizontalItem(g, col.Bottom, inner));
                    totalWidth += col.ColumnWidth;
                }
            }

             // 组间距逻辑
            int gapBase = (_mode == LayoutMode.Taskbar) ? s.Gap : _settings.HorizontalItemSpacing; 
            int gap = (int)Math.Round(gapBase * dpi); 

            if (cols.Count > 1) totalWidth += (cols.Count - 1) * gap;
            PanelWidth = totalWidth;
            
            // ===== 设置列 Bounds =====
            int x = pad;

            foreach (var col in cols)
            {
                int colHeight;
                if (isTaskbarSingle || isHorizontalSingle)
                    colHeight = _rowH;
                else
                    colHeight = _rowH * 2;
                
                col.Bounds = new Rectangle(x, padV, col.ColumnWidth, colHeight);

                if (_mode == LayoutMode.Taskbar)
                {
                    int fixOffset = 1; 
                    
                    if (isTaskbarSingle) {
                        col.BoundsTop = new Rectangle(x, col.Bounds.Y + fixOffset, col.ColumnWidth, colHeight);
                        col.BoundsBottom = Rectangle.Empty;
                    } else {
                        // 双行模式
                        col.BoundsTop = new Rectangle(x, col.Bounds.Y + s.VOff + fixOffset, col.ColumnWidth, _rowH - s.VOff);
                        col.BoundsBottom = new Rectangle(x, col.Bounds.Y + _rowH - s.VOff + fixOffset, col.ColumnWidth, _rowH);
                    }
                }
                else
                {
                    // 横屏模式
                    if (isHorizontalSingle)
                    {
                        // 单行模式：Top 居中显示，隐藏 Bottom
                        col.BoundsTop = new Rectangle(col.Bounds.X, col.Bounds.Y, col.Bounds.Width, _rowH);
                        col.BoundsBottom = Rectangle.Empty;
                    }
                    else
                    {
                        // 默认双行模式
                        col.BoundsTop = new Rectangle(col.Bounds.X, col.Bounds.Y, col.Bounds.Width, _rowH);
                        col.BoundsBottom = new Rectangle(col.Bounds.X, col.Bounds.Y + _rowH, col.Bounds.Width, _rowH);
                    }
                }
                
                x += col.ColumnWidth + gap;
            }

            return padV * 2 + ((isTaskbarSingle || isHorizontalSingle) ? _rowH : _rowH * 2);
        }

        private static int TextWidth(Graphics g, string text, Font font) =>
            TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width;

        private int MeasureTaskbarColumn(Graphics g, Column column, Font font, int inner)
        {
            // 标题和数值分别取上下行的最大宽度，保留相同的右边界和用户设置的间距。
            int labels = 0, values = 0, standalone = 0;
            void Include(MetricItem? item)
            {
                if (item == null) return;
                string label = item.ShortLabel;
                int width = TextWidth(g, item.GetFormattedText(true), font);
                if (item.Key is "NET.Up" or "NET.Down" or "DISK.Read" or "DISK.Write")
                {
                    // 速率按三位整数和实际单位预留，超出后仅在本次任务栏布局内扩宽。
                    if (!_rateWidths.TryGetValue(item.Key, out int reserved))
                    {
                        string unit = MetricUtils.GetDisplayUnit(item.Key, "MB", item.BoundConfig?.UnitTaskbar);
                        reserved = TextWidth(g, "999" + unit, font);
                    }
                    width = _rateWidths[item.Key] = Math.Max(reserved, width);
                }
                if (string.IsNullOrEmpty(label) || label == " ")
                {
                    // 隐藏标题的文本独占一整行，无需额外预留标题和间距。
                    standalone = Math.Max(standalone, width);
                    return;
                }
                labels = Math.Max(labels, TextWidth(g, label, font));
                values = Math.Max(values, width);
            }

            Include(column.Top);
            Include(column.Bottom);
            return Math.Max(standalone, labels == 0 ? 0 : labels + inner + values);
        }

        private int MeasureHorizontalItem(Graphics g, MetricItem? item, int inner)
        {
            if (item == null) return 0;
            string label = item.ShortLabel;
            if (string.IsNullOrEmpty(label) || label == " ")
            {
                string value = item.TextValue ?? item.GetFormattedText(true);
                return string.IsNullOrEmpty(value) ? 0 : TextWidth(g, value, _t.FontItem) + 4;
            }

            // 独立横条继续按样本预留宽度。
            return TextWidth(g, label, _t.FontItem) + inner + TextWidth(g, GenerateSampleText(item), _t.FontValue);
        }

        private string GenerateSampleText(MetricItem item)
        {
            // 1. 优先获取 TextValue
            string val = item.TextValue ?? "";
            
            // ★★★ 优化：直接调用 GetUnitStr 获取默认单位 ★★★
            // 无论是硬件(°C) 还是 插件(从InfoService查)，这里都能统一拿到了
            string rawUnit = MetricUtils.GetUnitStr(item.Key, 0, MetricUtils.UnitContext.Taskbar);

            // 2. 硬件监控项的特殊处理（如果没有 TextValue 且不是插件项，则使用硬件估算逻辑）
            if (string.IsNullOrEmpty(val) && !item.Key.StartsWith("DASH.", StringComparison.OrdinalIgnoreCase))
            {
                val = MetricUtils.GetSampleValueStr(item.Key);

                // [特殊保留] 网速/硬盘仍需强制 "MB"，防止 GetUnitStr 返回 "KB" 导致宽度不够出现抖动
                var type = MetricUtils.GetType(item.Key);
                if (type == MetricType.DataSpeed || type == MetricType.DataSize)
                {
                    rawUnit = "MB"; 
                }
            }

            // 2. 处理显示单位 (叠加用户配置)
            string userFmt = item.BoundConfig?.UnitTaskbar;
            string unit = MetricUtils.GetDisplayUnit(item.Key, rawUnit, userFmt);

            // 3. 拼接并生成样本 (将所有数字替换为 '0')
            // [Optimization] 使用 string.Create 避免中间数组分配 (Net 8.0+)
            bool appendUnit = !string.IsNullOrEmpty(unit) && !val.EndsWith(unit);
            int totalLen = val.Length + (appendUnit ? unit.Length : 0);
            
            return string.Create(totalLen, (val, unit, appendUnit), (span, state) =>
            {
                var (v, u, append) = state;
                int pos = 0;
                
                // 写入数值部分 (数字转0)
                foreach (char c in v)
                {
                    span[pos++] = char.IsDigit(c) ? '0' : c;
                }
                
                // 写入单位部分
                if (append)
                {
                    foreach (char c in u)
                    {
                        span[pos++] = char.IsDigit(c) ? '0' : c; 
                    }
                }
            });
        }

        // [通用方案] 获取当前布局的签名是否变化 (用于检测是否需要重绘)
        public string GetLayoutSignature(List<Column> cols)
        {
            if (cols == null || cols.Count == 0) return "";
            
            unchecked
            {
                int hash = 17;
                foreach (var col in cols)
                {
                    // 直接计算 Top 和 Bottom 的特征哈希，不再生成中间样本字符串
                    void AddItemToHash(MetricItem? item)
                    {
                        if (item == null) return;
                        if (_mode == LayoutMode.Taskbar)
                        {
                            // 比例字体下相同位数也可能有不同宽度，且插件可改变标题或单位。
                            hash = HashCode.Combine(hash, item.ShortLabel, item.GetFormattedText(true));
                            return;
                        }
                        string text = item.TextValue ?? item.GetFormattedText(true);
                        hash = hash * 31 + text.Length;
                        // 关键：数字位宽一致，所以只对非数字字符（单位、小数点）做哈希
                        foreach (char c in text) if (!char.IsDigit(c)) hash = (hash << 5) - hash + c;
                    }

                    AddItemToHash(col.Top);
                    AddItemToHash(col.Bottom);
                }
                return hash.ToString();
            }
        }
    }

    public class Column
    {
        public MetricItem? Top;
        public MetricItem? Bottom;

        public int ColumnWidth;
        public Rectangle Bounds = Rectangle.Empty;

        // ★★ B 方案新增：上下行布局由 Layout 计算，不再由 Renderer 处理
        public Rectangle BoundsTop = Rectangle.Empty;
        public Rectangle BoundsBottom = Rectangle.Empty;
    }
}
