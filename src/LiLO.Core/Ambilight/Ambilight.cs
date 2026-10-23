using LiLO.Core.Devices;

namespace LiLO.Core.Ambilight;

/// <summary>BGRA32 frame, as delivered by Windows.Graphics.Capture / DXGI.</summary>
public sealed record ScreenFrame(int Width, int Height, int Stride, byte[] Bgra);

public enum ScreenRegion { Full, Top, Bottom, Left, Right }

public interface IScreenCaptureSource : IAsyncDisposable
{
    /// <summary>Returns the latest frame, or null if the screen has not changed.</summary>
    ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct);
}

public interface IColorSink
{
    ValueTask PushAsync(RgbColor color, CancellationToken ct);
}

public sealed class DeviceColorSink : IColorSink
{
    private readonly ILightDevice _device;
    private readonly TimeSpan _transition;

    public DeviceColorSink(ILightDevice device, TimeSpan? transition = null)
    {
        _device = device;
        _transition = transition ?? TimeSpan.FromMilliseconds(100);
    }

    public async ValueTask PushAsync(RgbColor color, CancellationToken ct) =>
        await _device.SetRgbAsync(color, _transition, ct).ConfigureAwait(false);
}

public static class ColorAnalyzer
{
    /// <summary>Average color of a region; samples every <paramref name="step"/> pixels to keep CPU low.</summary>
    public static RgbColor Average(ScreenFrame frame, ScreenRegion region = ScreenRegion.Full, int step = 8)
    {
        var (x0, y0, x1, y1) = Bounds(frame, region);
        step = Math.Max(1, step);
        long r = 0, g = 0, b = 0, n = 0;
        for (var y = y0; y < y1; y += step)
        {
            var row = y * frame.Stride;
            for (var x = x0; x < x1; x += step)
            {
                var i = row + x * 4;
                b += frame.Bgra[i];
                g += frame.Bgra[i + 1];
                r += frame.Bgra[i + 2];
                n++;
            }
        }
        return n == 0 ? default : new RgbColor((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    private static (int, int, int, int) Bounds(ScreenFrame f, ScreenRegion region) => region switch
    {
        ScreenRegion.Top => (0, 0, f.Width, Math.Max(1, f.Height / 4)),
        ScreenRegion.Bottom => (0, f.Height - Math.Max(1, f.Height / 4), f.Width, f.Height),
        ScreenRegion.Left => (0, 0, Math.Max(1, f.Width / 4), f.Height),
        ScreenRegion.Right => (f.Width - Math.Max(1, f.Width / 4), 0, f.Width, f.Height),
        _ => (0, 0, f.Width, f.Height),
    };
}

public sealed record AmbilightZone(ScreenRegion Region, IColorSink Sink);

public sealed record AmbilightSettings
{
    public int TargetFps { get; init; } = 20;

    /// <summary>0 = no smoothing, 0.9 = very slow response.</summary>
    public double Smoothing { get; init; } = 0.4;

    /// <summary>Colour changes below this per-channel distance are not sent (saves network).</summary>
    public int MinChange { get; init; } = 6;
    public int SampleStep { get; init; } = 8;

    /// <summary>Color saturation factor: 1 = unchanged, above 1 = more vivid, below 1 = paler.</summary>
    public double Saturation { get; init; } = 1.0;
}

public sealed class AmbilightEngine
{
    private readonly IScreenCaptureSource _capture;

    public AmbilightEngine(IScreenCaptureSource capture) => _capture = capture;

    public async Task RunAsync(AmbilightSettings settings, IReadOnlyList<AmbilightZone> zones, CancellationToken ct)
    {
        var smoothed = new (double R, double G, double B)?[zones.Count];
        var sent = new RgbColor?[zones.Count];
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / Math.Clamp(settings.TargetFps, 1, 60)));

        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var frame = await _capture.CaptureAsync(ct).ConfigureAwait(false);
            if (frame is null) continue;

            for (var i = 0; i < zones.Count; i++)
            {
                var raw = ColorAnalyzer.Average(frame, zones[i].Region, settings.SampleStep);
                var a = Math.Clamp(settings.Smoothing, 0, 0.95);
                var prev = smoothed[i] ?? (raw.R, raw.G, raw.B);
                var cur = (R: prev.R * a + raw.R * (1 - a), G: prev.G * a + raw.G * (1 - a), B: prev.B * a + raw.B * (1 - a));
                smoothed[i] = cur;

                var color = ColorParser.Saturate(new RgbColor((byte)Math.Round(cur.R), (byte)Math.Round(cur.G), (byte)Math.Round(cur.B)), settings.Saturation);
                if (sent[i] is { } last && MaxDelta(last, color) < settings.MinChange) continue;

                sent[i] = color;
                try { await zones[i].Sink.PushAsync(color, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    sent[i] = null; // retry on next frame
                }
            }
        }
    }

    private static int MaxDelta(RgbColor a, RgbColor b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
}
