// SPDX-License-Identifier: GPL-3.0-only
using System.Runtime.InteropServices;

namespace FanTemp.src.UI.Helpers;

// Adapted from FanCtrl 1.8.0 (lich426). Automatic control pauses/resumes
// the rotor. Disabling tray animation resets it to the first frame.
internal sealed class TrayFanAnimation : IDisposable
{
    private const int FrameCount = 8;
    private readonly Action<Icon> _display;
    private readonly Func<bool> _controlEnabled;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private readonly Icon[] _frames = new Icon[FrameCount];
    private int _index;
    private bool _unavailable;

    internal TrayFanAnimation(Action<Icon> display, Func<bool> controlEnabled)
    {
        _display = display;
        _controlEnabled = controlEnabled;
        _timer.Tick += (_, _) => Advance();
    }

    internal Icon StaticIcon => _frames[0] ??= LoadFrame(0, SystemInformation.SmallIconSize);

    internal static Icon LoadFrame(int frame, Size size)
    {
        if (frame == 0) return new Icon(Properties.Resources.AppIcon, size);
        using var stream = typeof(TrayFanAnimation).Assembly.GetManifestResourceStream($"Tray.tray-{frame}.ico")
            ?? throw new InvalidDataException("Tray icon frame missing.");
        return new Icon(stream, size);
    }

    internal void SetEnabled(bool enabled)
    {
        if (_unavailable || _timer.Enabled == enabled) return;
        _index = 0;
        if (!enabled)
        {
            _timer.Stop();
            _display(StaticIcon);
            return;
        }
        if (_frames[1] == null)
        {
            try
            {
                var size = StaticIcon.Size;
                for (int i = 1; i < FrameCount; ++i)
                    _frames[i] = LoadFrame(i, size);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or ExternalException)
            {
                _unavailable = true;
                // The shell still uses the static frame. Dispose all frames together on exit.
                return;
            }
        }
        _timer.Start();
    }

    private void Advance()
    {
        if (!_controlEnabled()) return;
        _display(_frames[_index]);
        _index = (_index + 1) % FrameCount;
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        foreach (var frame in _frames) frame?.Dispose();
    }
}
