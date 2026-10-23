using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LiLO.Core.Ambilight;

namespace LiLO.App.Services;

/// <summary>
/// Low-cost GDI screen grab of one monitor, downscaled by the GPU/driver during the blit.
/// Works for desktop, video and borderless/windowed games; exclusive-fullscreen games may appear black.
/// </summary>
public sealed class GdiScreenCapture : IScreenCaptureSource
{
    private const int TargetWidth = 320;
    private Bitmap? _bitmap;
    private MonitorInfo? _monitor;

    public void SelectMonitor(int index) => _monitor = Monitors.Resolve(index);

    public ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct)
    {
        var monitor = _monitor ??= Monitors.Resolve(-1);
        if (monitor is null) return ValueTask.FromResult<ScreenFrame?>(null);

        _bitmap = Monitors.Grab(monitor, TargetWidth, _bitmap);
        if (_bitmap is null) return ValueTask.FromResult<ScreenFrame?>(null);

        var data = _bitmap.LockBits(new Rectangle(0, 0, _bitmap.Width, _bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * _bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return ValueTask.FromResult<ScreenFrame?>(new ScreenFrame(_bitmap.Width, _bitmap.Height, data.Stride, bytes));
        }
        finally { _bitmap.UnlockBits(data); }
    }

    public ValueTask DisposeAsync()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        return ValueTask.CompletedTask;
    }
}
