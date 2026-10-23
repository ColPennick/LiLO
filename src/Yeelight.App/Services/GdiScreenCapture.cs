using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Yeelight.Core.Ambilight;

namespace Yeelight.App.Services;

/// <summary>
/// Low-cost GDI screen grab of the primary monitor, downscaled by the GPU/driver during the blit.
/// Works for desktop, video and borderless/windowed games; exclusive-fullscreen games may appear black.
/// </summary>
public sealed class GdiScreenCapture : IScreenCaptureSource
{
    private const int TargetWidth = 160;
    private const int SrcCopy = 0x00CC0020;
    private const int Halftone = 4;
    private Bitmap? _bitmap;

    public ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct)
    {
        var sw = GetSystemMetrics(0);
        var sh = GetSystemMetrics(1);
        if (sw <= 0 || sh <= 0) return ValueTask.FromResult<ScreenFrame?>(null);

        var w = TargetWidth;
        var h = Math.Max(1, (int)((long)sh * w / sw));
        if (_bitmap is null || _bitmap.Width != w || _bitmap.Height != h)
        {
            _bitmap?.Dispose();
            _bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        }

        var screen = GetDC(IntPtr.Zero);
        try
        {
            using var g = Graphics.FromImage(_bitmap);
            var dest = g.GetHdc();
            try
            {
                SetStretchBltMode(dest, Halftone);
                StretchBlt(dest, 0, 0, w, h, screen, 0, 0, sw, sh, SrcCopy);
            }
            finally { g.ReleaseHdc(dest); }
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }

        var data = _bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * h];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return ValueTask.FromResult<ScreenFrame?>(new ScreenFrame(w, h, data.Stride, bytes));
        }
        finally { _bitmap.UnlockBits(data); }
    }

    public ValueTask DisposeAsync()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        return ValueTask.CompletedTask;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
}
