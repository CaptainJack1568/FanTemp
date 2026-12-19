// SPDX-License-Identifier: GPL-3.0-only
using System.Globalization;
using FanTemp.src.Core;
using FanTemp.src.UI.Controls;

namespace FanTemp.src.UI.SettingsPage;

internal sealed class CalibrationEditor : Panel
{
    private readonly HardwareCalibration _item;
    private readonly Func<Settings> _draft;
    private readonly LiteUnderlineInput _input;
    private readonly Label _source;
    private readonly Button _reset;
    private readonly ToolTip _tip = new();
    private bool _rendering, _edited;
    internal bool Invalid { get; private set; }
    private string ErrorText => string.Format(LanguageManager.T("Menu.CalibrationInvalid"), _item.Maximum);

    internal CalibrationEditor(HardwareCalibration item, Func<Settings> draft)
    {
        _item = item;
        _draft = draft;
        Name = "Calibration." + item.Key;
        Height = UIUtils.S(26);
        _input = new("", item.Unit, width: 81, align: HorizontalAlignment.Center);
        _input.Inner.AccessibleName = LanguageManager.T("Items." + item.Key) + " (" + item.Unit + ")";
        _source = new Label
        {
            Font = UIFonts.Regular(8F), ForeColor = UIColors.TextSub, TextAlign = ContentAlignment.MiddleCenter,
            Height = Height, Left = _input.Width + UIUtils.S(4), UseMnemonic = false
        };
        _source.Width = Enum.GetValues<CalibrationSource>().Max(source =>
            TextRenderer.MeasureText(Title(source), _source.Font).Width) + UIUtils.S(3);
        _reset = new Button
        {
            Text = "↺", Font = new Font("Segoe UI Symbol", 11F), FlatStyle = FlatStyle.Flat,
            ForeColor = UIColors.Primary, BackColor = Color.White, Cursor = Cursors.Hand,
            AccessibleName = LanguageManager.T("Menu.CalibrationReset"),
            Left = _source.Right, Width = UIUtils.S(22), Height = Height, Visible = false
        };
        _reset.FlatAppearance.BorderSize = 0;
        Width = _reset.Right;
        Controls.AddRange([_input, _source, _reset]);
        _input.Inner.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            _edited = true;
            bool empty = string.IsNullOrWhiteSpace(_input.Inner.Text);
            Invalid = !empty && !TryValue(out _);
            _input.SetTextColor(Invalid ? UIColors.TextCrit : UIColors.TextSub);
            _tip.SetToolTip(_input.Inner, Invalid ? ErrorText : "");
            if (!empty) ShowSource(CalibrationSource.Manual);
        };
        _input.Inner.Leave += (_, _) => Commit();
        _input.Inner.KeyDown += (_, args) =>
        {
            if (args.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            args.SuppressKeyPress = true;
            if (args.KeyCode == Keys.Escape) RevertInput();
            else if (!Commit()) FocusError();
        };
        _reset.Click += (_, _) =>
        {
            _item.SetManual(_draft(), null);
            RevertInput();
        };
    }

    private static string Title(CalibrationSource source) => LanguageManager.T("Menu.Calibration" + source);

    private void ShowSource(CalibrationSource source)
    {
        _source.Text = Title(source);
        _reset.Visible = source == CalibrationSource.Manual;
        if (source == CalibrationSource.Manual)
        {
            var fallback = _item.Automatic(_draft());
            _tip.SetToolTip(_reset, $"{_reset.AccessibleName} ({Title(fallback.Source)} {fallback.Value:0.##} {_item.Unit})");
        }
    }

    internal void RefreshValue()
    {
        if (_edited || _draft() is not { } draft) return;
        var (value, source) = _item.Resolve(draft);
        _rendering = true;
        try
        {
            string text = value.ToString("0.##", CultureInfo.CurrentCulture);
            if (_input.Inner.Text != text) _input.Inner.Text = text;
            ShowSource(source);
        }
        finally { _rendering = false; }
    }

    private bool TryValue(out float value)
    {
        var text = _input.Inner.Text.Trim();
        const NumberStyles style = NumberStyles.AllowDecimalPoint;
        if (!float.TryParse(text, style, CultureInfo.CurrentCulture, out value) &&
            !float.TryParse(text, style, CultureInfo.InvariantCulture, out value)) return false;
        if (!_item.Valid(value)) return false;
        value = MathF.Round(value, 2);
        return value > 0;
    }

    private void RevertInput()
    {
        _edited = Invalid = false;
        _input.SetTextColor(UIColors.TextSub);
        _tip.SetToolTip(_input.Inner, "");
        RefreshValue();
    }

    internal bool Commit()
    {
        if (!_edited) { RefreshValue(); return true; }
        float? limit = null;
        if (!string.IsNullOrWhiteSpace(_input.Inner.Text))
        {
            if (!TryValue(out float value)) return false;
            limit = value;
        }
        _item.SetManual(_draft(), limit);
        RevertInput();
        return true;
    }

    internal void FocusError()
    {
        _input.Inner.Focus();
        _input.Inner.SelectAll();
        _tip.Show(ErrorText, _input.Inner, 0, _input.Height, 4000);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
