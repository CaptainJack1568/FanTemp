// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Drawing.Drawing2D;
using FanTemp.FanControl;
using FanTemp.src.Core;

namespace FanTemp.src.UI.Controls;

internal sealed class FanCurveEditor : Control
{
    private const TextFormatFlags LabelFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
        TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
    private readonly FanRule _rule;
    private int _selectedDegrees = 50;
    private int _hover = -1;
    private double? _temperature;
    private int? _pressY;
    private float _grabOffset;
    private bool _dragging;
    private float ScaleRatio => DeviceDpi / 96f;

    public event EventHandler? SelectionChanged;
    public event EventHandler? Edited;
    public event EventHandler? EditStarted;

    public FanCurveEditor(FanRule rule)
    {
        _rule = rule;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        BackColor = SystemInformation.HighContrast ? SystemColors.Window : UIColors.CardBg;
        Size = UIUtils.S(new Size(550, 170));
        TabStop = true;
        AccessibleRole = AccessibleRole.Chart;
        AccessibleName = LanguageManager.T("Fan.Curve");
    }

    // Keep the selected temperature when the user changes the grid resolution.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => (int)Math.Round(_selectedDegrees / (double)_rule.Unit);
        set
        {
            int index = Math.Clamp(value, 0, _rule.Values.Count - 1);
            if (index == SelectedIndex) return;
            _selectedDegrees = index * _rule.Unit;
            Invalidate();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            AnnouncePoint();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double? Temperature
    {
        get => _temperature;
        set
        {
            var next = value is double t && double.IsFinite(t) ? value : null;
            if (_temperature == next) return;
            _temperature = next;
            Invalidate();
        }
    }

    private string LabelFor(int index) => $"{index * _rule.Unit} °C  ·  {_rule.Values[index]}%";

    private void AnnouncePoint()
    {
        if (IsDisposed || !IsHandleCreated) return;
        AccessibleDescription = LabelFor(SelectedIndex);
        AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1);
    }

    private Rectangle PlotArea()
    {
        var label = TextRenderer.MeasureText("100°C", Font, Size.Empty, LabelFlags);
        int margin = (int)Math.Ceiling(8 * ScaleRatio);
        return Rectangle.FromLTRB(label.Width + margin, Math.Max(margin + 1, label.Height / 2 + 2),
            Width - label.Width / 2 - margin, Height - label.Height - margin - 1);
    }

    private static float X(Rectangle plot, double degrees) => plot.Left + plot.Width * (float)degrees / 100;
    private static float Y(Rectangle plot, double percent) => plot.Bottom - plot.Height * (float)percent / 100;
    private PointF Node(Rectangle plot, int index) =>
        new(X(plot, index * _rule.Unit), Y(plot, _rule.Values[index]));

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        var plot = PlotArea();
        float s = ScaleRatio;
        if (plot.Width < 60 * s || plot.Height < 35 * s || !_rule.IsValid()) return;
        bool contrast = SystemInformation.HighContrast;
        var line = contrast ? SystemColors.Highlight : UIColors.Primary;
        var text = contrast ? SystemColors.WindowText : UIColors.TextSub;
        var grid = contrast ? SystemColors.GrayText : Color.FromArgb(226, 231, 236);

        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        DrawGrid(g, plot, text, grid);
        if (_rule.Auto > 0)
        {
            float edge = X(plot, _rule.Auto);
            using var shade = new SolidBrush(Color.FromArgb(23, text));
            using var separator = new Pen(text, s) { DashStyle = DashStyle.Dash };
            g.FillRectangle(shade, plot.Left, plot.Top, edge - plot.Left, plot.Height);
            g.DrawLine(separator, edge, plot.Top, edge, plot.Bottom);
            string hardware = LanguageManager.T("Fan.Hardware");
            var size = TextRenderer.MeasureText(g, hardware, Font, Size.Empty, LabelFlags);
            int inset = (int)(6 * s);
            int last = Math.Min(_rule.Values.Count - 1, (int)Math.Ceiling(_rule.Auto / (double)_rule.Unit));
            if (edge - plot.Left > size.Width + 2 * inset && Node(plot, last).Y > plot.Top + size.Height + 2 * inset)
                TextRenderer.DrawText(g, hardware, Font,
                    new Rectangle(plot.Left + inset, plot.Top + inset, size.Width, size.Height), text, LabelFlags);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        PointF previous = Node(plot, 0);
        for (int i = 1; i < _rule.Values.Count; i++)
        {
            PointF point = Node(plot, i);
            if (_rule.Step)
            {
                path.AddLine(previous, new PointF(point.X, previous.Y));
                previous.X = point.X;
            }
            path.AddLine(previous, point);
            previous = point;
        }

        using var stroke = new Pen(line, 2.2f * s) { LineJoin = LineJoin.Round };
        if (!contrast)
        {
            using var area = (GraphicsPath)path.Clone();
            area.AddLine(plot.Right, plot.Bottom, plot.Left, plot.Bottom);
            area.CloseFigure();
            using var fill = new LinearGradientBrush(plot, Color.FromArgb(58, line),
                Color.FromArgb(7, line), LinearGradientMode.Vertical);
            g.FillPath(fill, area);
        }
        g.DrawPath(stroke, path);

        using var ring = new Pen(line, 1.5f * s);
        using var surface = new SolidBrush(BackColor);
        using var accent = new SolidBrush(line);
        void DrawNode(int index, float radius, bool selected)
        {
            var pt = Node(plot, index);
            float r = radius * s;
            var bounds = new RectangleF(pt.X - r, pt.Y - r, r * 2, r * 2);
            g.FillEllipse(surface, bounds);
            g.DrawEllipse(selected ? stroke : ring, bounds);
            if (selected) g.FillEllipse(accent, pt.X - 2 * s, pt.Y - 2 * s, 4 * s, 4 * s);
        }

        // Thin the handles only. Every sample still participates in the line and hit testing.
        float spacing = plot.Width * _rule.Unit / 100f;
        int stride = spacing >= 14 * s ? 1 : spacing >= 7 * s ? 2 : 5;
        for (int i = 0; i < _rule.Values.Count; i += stride)
            if (i != SelectedIndex) DrawNode(i, 2.8f, false);
        if (_hover >= 0 && _hover < _rule.Values.Count && _hover != SelectedIndex)
            DrawNode(_hover, 4, false);
        DrawNode(SelectedIndex, 5.3f, true);

        if (Temperature is double t)
            DrawTemperature(g, plot, Math.Clamp(t, 0, 100), contrast ? text : Color.FromArgb(166, 79, 0));

        int hint = _hover >= 0 && _hover < _rule.Values.Count ? _hover : Focused ? SelectedIndex : -1;
        if (hint >= 0)
            DrawHint(g, plot, hint, contrast ? SystemColors.WindowText : UIColors.TextMain);
        if (Focused)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), text, BackColor);
    }

    private void DrawGrid(Graphics g, Rectangle plot, Color text, Color grid)
    {
        using var pen = new Pen(grid);
        int xStep = plot.Width >= 420 * ScaleRatio ? 10 : 20;
        int yStep = plot.Height >= Font.Height * 6 ? 20 : plot.Height >= Font.Height * 4 ? 25 : 50;
        int gap = (int)(5 * ScaleRatio);
        for (int t = 0; t <= 100; t += xStep)
        {
            int x = (int)Math.Round(X(plot, t));
            g.DrawLine(pen, x, plot.Top, x, plot.Bottom);
            var bounds = new Rectangle(x - plot.Left, plot.Bottom + gap, 2 * plot.Left, Height - plot.Bottom - gap);
            TextRenderer.DrawText(g, $"{t}°C", Font, bounds, text, LabelFlags);
        }
        for (int value = 0; value <= 100; value += yStep)
        {
            int y = (int)Math.Round(Y(plot, value));
            g.DrawLine(pen, plot.Left, y, plot.Right, y);
            var bounds = new Rectangle(0, y - Font.Height / 2, plot.Left - gap, Font.Height);
            TextRenderer.DrawText(g, $"{value}%", Font, bounds, text,
                (LabelFlags & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.Right);
        }
    }

    // This is the geometric intersection of the input and the draft curve.
    // Runtime hysteresis, delay and other sensors never alter the plotted samples.
    private void DrawTemperature(Graphics g, Rectangle plot, double t, Color color)
    {
        double position = t / _rule.Unit;
        int lower = (int)position;
        double output = _rule.Values[lower];
        if (!_rule.Step && lower + 1 < _rule.Values.Count)
            output += (_rule.Values[lower + 1] - output) * (position - lower);
        float x = X(plot, t), y = Y(plot, output), r = 5 * ScaleRatio;
        using var pen = new Pen(color, 1.4f * ScaleRatio) { DashStyle = DashStyle.Dash };
        using var brush = new SolidBrush(color);
        using var outline = new Pen(BackColor, 1.2f * ScaleRatio);
        g.DrawLine(pen, x, plot.Top, x, plot.Bottom);
        PointF[] diamond = [new(x, y - r), new(x + r, y), new(x, y + r), new(x - r, y)];
        g.FillPolygon(brush, diamond);
        g.DrawPolygon(outline, diamond);
    }

    private void DrawHint(Graphics g, Rectangle plot, int index, Color background)
    {
        var point = Node(plot, index);
        string label = LabelFor(index);
        int pad = (int)(4 * ScaleRatio);
        var size = TextRenderer.MeasureText(g, label, Font, Size.Empty, LabelFlags);
        size += new Size(4 * pad, 2 * pad);
        if (size.Width > plot.Width || size.Height > plot.Height) return;
        int x = Math.Clamp((int)point.X - size.Width / 2, plot.Left, plot.Right - size.Width);
        int y = (int)point.Y - size.Height - 3 * pad;
        if (y < plot.Top) y = (int)point.Y + 3 * pad;
        var box = new Rectangle(new Point(x, Math.Min(y, plot.Bottom - size.Height)), size);
        using var brush = new SolidBrush(background);
        g.FillRoundedRectangle(brush, box, new Size(pad, pad));
        TextRenderer.DrawText(g, label, Font, box, BackColor, LabelFlags);
    }

    private int HitTest(Rectangle plot, Point location)
    {
        int padding = (int)(7 * ScaleRatio);
        if (plot.Width <= 0 || plot.Height <= 0 ||
            !Rectangle.Inflate(plot, padding, padding).Contains(location)) return -1;
        double fraction = (location.X - plot.Left) / (double)plot.Width;
        return (int)Math.Round(Math.Clamp(fraction, 0, 1) * (_rule.Values.Count - 1));
    }

    private void SetHover(int index)
    {
        if (_hover == index) return;
        _hover = index;
        Cursor = index < 0 ? Cursors.Default : Cursors.SizeNS;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var plot = PlotArea();
        int index = HitTest(plot, e.Location);
        if (index < 0) return;
        Focus();
        SelectedIndex = index;
        SetHover(index);
        _pressY = e.Y;
        _dragging = false;
        float offset = e.Y - Node(plot, index).Y;
        _grabOffset = Math.Abs(offset) <= 8 * ScaleRatio ? offset : 0;
        Capture = true;
        EditStarted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var plot = PlotArea();
        if (_pressY is not int start)
        {
            SetHover(HitTest(plot, e.Location));
            return;
        }
        if (!_dragging && Math.Abs(e.Y - start) < 2 * ScaleRatio) return;
        if (plot.Height <= 0) return;
        _dragging = true;
        double percent = 100.0 * (plot.Bottom - e.Y + _grabOffset) / plot.Height;
        int snapped = (int)Math.Round(Math.Clamp(percent, 0, 100) / _rule.Unit) * _rule.Unit;
        SetOutput(snapped, keyboard: false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        _pressY = null;
        Capture = false;
        SetHover(HitTest(PlotArea(), e.Location));
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        _pressY = null;
        SetHover(-1);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_pressY is null) SetHover(-1);
    }

    protected override bool IsInputKey(Keys keyData) =>
        keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End ||
        base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != Keys.None || _pressY.HasValue) return;
        switch (e.KeyCode)
        {
            case Keys.Left: SelectedIndex--; break;
            case Keys.Right: SelectedIndex++; break;
            case Keys.Home: SelectedIndex = 0; break;
            case Keys.End: SelectedIndex = _rule.Values.Count - 1; break;
            case Keys.Up: SetOutput(_rule.Values[SelectedIndex] + _rule.Unit, keyboard: true); break;
            case Keys.Down: SetOutput(_rule.Values[SelectedIndex] - _rule.Unit, keyboard: true); break;
            default: return;
        }
        SetHover(-1);
        e.SuppressKeyPress = true;
    }

    private void SetOutput(int value, bool keyboard)
    {
        if (Math.Clamp(value, 0, 100) == _rule.Values[SelectedIndex]) return;
        if (keyboard) EditStarted?.Invoke(this, EventArgs.Empty);
        _rule.SetPoint(SelectedIndex, value);
        Invalidate();
        Edited?.Invoke(this, EventArgs.Empty);
        AnnouncePoint();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        AnnouncePoint();
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        if (Capture) Capture = false;
        Invalidate();
    }
}
