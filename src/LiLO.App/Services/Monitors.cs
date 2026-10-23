using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LiLO.App.Services;

public sealed record MonitorInfo(int Index, string Label, int X, int Y, int Width, int Height, bool Primary);

/// <summary>Display enumeration and GDI grabbing in physical pixels, independent of the process DPI mode.</summary>
public static class Monitors
{
    private static readonly IntPtr PerMonitorV2 = new(-4);
    private const int SrcCopy = 0x00CC0020;
    private const int Halftone = 4;

    /// <summary>Monitors ordered left to right, top to bottom.</summary>
    public static IReadOnlyList<MonitorInfo> List()
    {
        var found = new List<(int X, int Y, int W, int H, bool Primary)>();
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref Rect r, IntPtr data) =>
            {
                var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfo(h, ref info))
                    found.Add((r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.Flags & 1) != 0));
                return true;
            }, IntPtr.Zero);
        }
        finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }

        var ordered = found.OrderBy(m => m.X).ThenBy(m => m.Y).ToList();
        return ordered.Select((m, i) => new MonitorInfo(i,
            $"Monitor {i + 1} – {m.W}×{m.H}{(m.Primary ? " (Hauptbildschirm)" : "")}", m.X, m.Y, m.W, m.H, m.Primary)).ToList();
    }

    /// <summary>The monitor for a stored index; negative or out-of-range falls back to the primary one.</summary>
    public static MonitorInfo? Resolve(int index)
    {
        var all = List();
        if (all.Count == 0) return null;
        return index >= 0 && index < all.Count ? all[index] : all.FirstOrDefault(m => m.Primary) ?? all[0];
    }

    /// <summary>Grabs a monitor scaled to the given width, reusing <paramref name="reuse"/> if the size matches.</summary>
    public static Bitmap? Grab(MonitorInfo monitor, int width, Bitmap? reuse)
    {
        if (monitor.Width <= 0 || monitor.Height <= 0) return reuse;
        var height = Math.Max(1, (int)((long)monitor.Height * width / monitor.Width));
        var bitmap = reuse is not null && reuse.Width == width && reuse.Height == height
            ? reuse
            : new Bitmap(width, height, PixelFormat.Format32bppArgb);
        if (!ReferenceEquals(bitmap, reuse)) reuse?.Dispose();

        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        var screen = GetDC(IntPtr.Zero);
        try
        {
            using var g = Graphics.FromImage(bitmap);
            var dest = g.GetHdc();
            try
            {
                SetStretchBltMode(dest, Halftone);
                StretchBlt(dest, 0, 0, width, height, screen, monitor.X, monitor.Y, monitor.Width, monitor.Height, SrcCopy);
            }
            finally { g.ReleaseHdc(dest); }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
        return bitmap;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, int rop);
}
