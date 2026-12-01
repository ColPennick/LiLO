using LiLO.Core.Devices;

namespace LiLO.Core.Ambilight;

/// <summary>BGRA32 frame, as delivered by Windows.Graphics.Capture / DXGI.</summary>
public sealed record ScreenFrame(int Width, int Height, int Stride, byte[] Bgra);

public enum ScreenRegion { Full, Top, Bottom, Left, Right }

/// <summary>How a zone's pixels are reduced to one color.</summary>
public enum ZoneColorMode
{
    /// <summary>Mean of all pixels.</summary>
    Average,
    /// <summary>The most prominent hue (weighted by saturation and brightness) – good for team or status colors.</summary>
    Dominant,
}

/// <summary>Rectangle in fractions (0..1) of the captured monitor.</summary>
public sealed record NormalizedRect(double X, double Y, double Width, double Height)
{
    public static NormalizedRect Full { get; } = new(0, 0, 1, 1);

    public NormalizedRect Clamped()
    {
        var x = Math.Clamp(double.IsFinite(X) ? X : 0, 0, 1);
        var y = Math.Clamp(double.IsFinite(Y) ? Y : 0, 0, 1);
        var w = Math.Clamp(double.IsFinite(Width) ? Width : 1, 0, 1 - x);
        var h = Math.Clamp(double.IsFinite(Height) ? Height : 1, 0, 1 - y);
        return new(x, y, w, h);
    }
}

public interface IScreenCaptureSource : IAsyncDisposable
{
    /// <summary>Returns the latest frame, or null if the screen has not changed.</summary>
    ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct);

    /// <summary>Selects the monitor to capture; negative = primary. Sources that cannot switch ignore it.</summary>
    void SelectMonitor(int index) { }
}

public interface IColorSink
{
    ValueTask PushAsync(RgbColor color, CancellationToken ct);
}

public interface IWhiteColorSink
{
    ValueTask SetColorTemperatureAsync(int kelvin, CancellationToken ct);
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

    /// <summary>
    /// Reduces a zone (a fixed region or a free rectangle) to one color. Pixels below <paramref name="minSaturation"/>
    /// (0..1) are ignored unless nothing else is left.
    /// </summary>
    public static RgbColor Sample(ScreenFrame frame, ScreenRegion region, NormalizedRect? rect, ZoneColorMode mode, double minSaturation, int step)
        => Analyze(frame, region, rect, mode, minSaturation, step).Color;

    /// <summary>Measures brightness over all pixels, independently of the color filter and color mode.</summary>
    public static (RgbColor Color, double Brightness) Analyze(ScreenFrame frame, ScreenRegion region, NormalizedRect? rect, ZoneColorMode mode, double minSaturation, int step)
    {
        var (x0, y0, x1, y1) = rect is null ? Bounds(frame, region) : Bounds(frame, rect);
        if (x1 - x0 < 24 || y1 - y0 < 24) step = 1;
        step = Math.Max(1, step);

        var bins = new (double W, long R, long G, long B, long N)[12];
        long r = 0, g = 0, b = 0, n = 0, fr = 0, fg = 0, fb = 0, fn = 0, brightness = 0;
        for (var y = y0; y < y1; y += step)
        {
            var row = y * frame.Stride;
            for (var x = x0; x < x1; x += step)
            {
                var i = row + x * 4;
                int pb = frame.Bgra[i], pg = frame.Bgra[i + 1], pr = frame.Bgra[i + 2];
                fr += pr; fg += pg; fb += pb; fn++;
                var max = Math.Max(pr, Math.Max(pg, pb));
                brightness += max;
                var min = Math.Min(pr, Math.Min(pg, pb));
                var sat = max == 0 ? 0 : (max - min) / (double)max;
                if (sat < minSaturation) continue;

                r += pr; g += pg; b += pb; n++;
                if (mode == ZoneColorMode.Dominant && max > min)
                {
                    var bin = HueBin(pr, pg, pb, max, min);
                    ref var s = ref bins[bin];
                    s.W += sat * (max / 255.0);
                    s.R += pr; s.G += pg; s.B += pb; s.N++;
                }
            }
        }

        if (mode == ZoneColorMode.Dominant)
        {
            var best = 0;
            for (var k = 1; k < bins.Length; k++) if (bins[k].W > bins[best].W) best = k;
            var s = bins[best];
            if (s.N > 0) return (new RgbColor((byte)(s.R / s.N), (byte)(s.G / s.N), (byte)(s.B / s.N)), fn == 0 ? 0 : brightness / (double)fn);
        }
        var color = n > 0 ? new RgbColor((byte)(r / n), (byte)(g / n), (byte)(b / n))
            : fn == 0 ? default : new RgbColor((byte)(fr / fn), (byte)(fg / fn), (byte)(fb / fn));
        return (color, fn == 0 ? 0 : brightness / (double)fn);
    }

    private static int HueBin(int r, int g, int b, int max, int min)
    {
        double d = max - min, h;
        if (max == r) h = ((g - b) / d) % 6;
        else if (max == g) h = (b - r) / d + 2;
        else h = (r - g) / d + 4;
        if (h < 0) h += 6;
        return Math.Min(11, (int)(h * 2));
    }

    private static (int, int, int, int) Bounds(ScreenFrame f, NormalizedRect rect)
    {
        var q = rect.Clamped();
        var x0 = Math.Min(f.Width - 1, (int)Math.Floor(q.X * f.Width));
        var y0 = Math.Min(f.Height - 1, (int)Math.Floor(q.Y * f.Height));
        var x1 = Math.Clamp((int)Math.Ceiling((q.X + q.Width) * f.Width), x0 + 1, f.Width);
        var y1 = Math.Clamp((int)Math.Ceiling((q.Y + q.Height) * f.Height), y0 + 1, f.Height);
        return (x0, y0, x1, y1);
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

public sealed record AmbilightZone(ScreenRegion Region, IColorSink Sink, NormalizedRect? Rect = null, ZoneColorMode Mode = ZoneColorMode.Average, double MinSaturation = 0);

public sealed record AmbilightSettings
{
    public int TargetFps { get; init; } = 20;

    /// <summary>0 = no smoothing, 0.9 = very slow response.</summary>
    public double Smoothing { get; init; } = 0.4;

    /// <summary>Colour changes below this per-channel distance are not sent (saves network).</summary>
    public int MinChange { get; init; } = 6;
    public int SampleStep { get; init; } = 8;

    /// <summary>Monitor index to capture; negative = primary.</summary>
    public int Monitor { get; init; } = -1;

    /// <summary>Color saturation factor: 1 = unchanged, above 1 = more vivid, below 1 = paler.</summary>
    public double Saturation { get; init; } = 1.0;
    public double? MinSaturationOverride { get; init; }

    /// <summary>Lamp brightness follows the scene brightness (needs a sink that supports brightness).</summary>
    public bool FollowBrightness { get; init; } = true;
    /// <summary>Brightness range in percent used while following the scene.</summary>
    public int MinBrightness { get; init; } = 1;
    public int MaxBrightness { get; init; } = 100;
    /// <summary>Scene brightness (percent) below which the image counts as dark.</summary>
    public double DarkThreshold { get; init; } = 4;
    public DarkBehavior Dark { get; init; } = DarkBehavior.Dim;
}

/// <summary>What the lamp does while the picture is (nearly) black.</summary>
public enum DarkBehavior
{
    /// <summary>Stay on at the minimum brightness, keeping the last color.</summary>
    Dim,
    /// <summary>Switch the lamp off and back on when the picture brightens.</summary>
    Off,
    /// <summary>Do nothing; the lamp stays as it was.</summary>
    Hold,
}

/// <summary>A sink that can also control brightness and power (music-mode channels).</summary>
public interface IBrightnessSink
{
    ValueTask SetBrightnessAsync(int percent, CancellationToken ct);
    ValueTask SetPowerAsync(bool on, CancellationToken ct);
}

public sealed class AmbilightEngine
{
    private readonly IScreenCaptureSource _capture;

    public AmbilightEngine(IScreenCaptureSource capture) => _capture = capture;

    public async Task RunAsync(AmbilightSettings settings, IReadOnlyList<AmbilightZone> zones, CancellationToken ct, Func<AmbilightSettings>? currentSettings = null)
    {
        _capture.SelectMonitor(settings.Monitor);
        var smoothed = new (double R, double G, double B)?[zones.Count];
        var brightness = new double?[zones.Count];
        var states = zones.Select(_ => new ZoneState()).ToArray();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / Math.Clamp(settings.TargetFps, 1, 60)));

        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            settings = currentSettings?.Invoke() ?? settings;
            var frame = await _capture.CaptureAsync(ct).ConfigureAwait(false);
            if (frame is null) continue;

            for (var i = 0; i < zones.Count; i++)
            {
                var z = zones[i];
                var sample = ColorAnalyzer.Analyze(frame, z.Region, z.Rect, z.Mode, settings.MinSaturationOverride ?? z.MinSaturation, settings.SampleStep);
                var raw = sample.Color;
                var a = Math.Clamp(settings.Smoothing, 0, 0.95);
                var prev = smoothed[i] ?? (raw.R, raw.G, raw.B);
                var cur = (R: prev.R * a + raw.R * (1 - a), G: prev.G * a + raw.G * (1 - a), B: prev.B * a + raw.B * (1 - a));
                smoothed[i] = cur;
                var currentBrightness = (brightness[i] ?? sample.Brightness) * a + sample.Brightness * (1 - a);
                brightness[i] = currentBrightness;

                var state = states[i];
                var ok = await UpdateZoneAsync(z.Sink, state, cur, currentBrightness, settings, ct).ConfigureAwait(false);
                if (!ok) { state.SentColor = null; state.SentBrightness = null; } // retry on next frame
            }
        }
    }

    private sealed class ZoneState
    {
        public RgbColor? SentColor;
        public int? SentBrightness;
        public bool Off, Dark;
    }

    /// <summary>Returns false if sending failed.</summary>
    private static async Task<bool> UpdateZoneAsync(IColorSink sink, ZoneState st, (double R, double G, double B) cur, double brightness, AmbilightSettings s, CancellationToken ct)
    {
        try
        {
            var max = Math.Max(cur.R, Math.Max(cur.G, cur.B));
            var color = new RgbColor((byte)Math.Round(cur.R), (byte)Math.Round(cur.G), (byte)Math.Round(cur.B));

            if (!s.FollowBrightness || sink is not IBrightnessSink)
            {
                if (sink is IBrightnessSink fixedLamp)
                {
                    if (st.Off)
                    {
                        await fixedLamp.SetPowerAsync(true, ct).ConfigureAwait(false);
                        st.Off = false;
                        st.SentBrightness = null;
                    }
                    await SetBrightnessIfChangedAsync(fixedLamp, st, s.MaxBrightness, ct, 1).ConfigureAwait(false);
                }
                color = ColorParser.Saturate(color, s.Saturation);
                if (st.SentColor is { } last && MaxDelta(last, color) < s.MinChange) return true;
                st.SentColor = color;
                await sink.PushAsync(color, ct).ConfigureAwait(false);
                return true;
            }

            var lamp = (IBrightnessSink)sink;
            // The lamp treats RGB as hue/saturation only (brightness is separate), so a dark scene would
            // otherwise light up at full brightness. Send the color at full value plus the scene brightness.
            var value = brightness / 255.0 * 100;
            var threshold = Math.Clamp(s.DarkThreshold, 0, 50);
            st.Dark = st.Dark ? value < threshold + 2 : value < threshold;
            var maxB = Math.Clamp(s.MaxBrightness, 1, 100);
            var minB = Math.Clamp(s.MinBrightness, 1, maxB);

            if (st.Dark)
            {
                switch (s.Dark)
                {
                    case DarkBehavior.Off:
                        if (!st.Off) { await lamp.SetPowerAsync(false, ct).ConfigureAwait(false); st.Off = true; }
                        return true;
                    case DarkBehavior.Hold:
                        return true;
                    default:
                        await SetBrightnessIfChangedAsync(lamp, st, minB, ct).ConfigureAwait(false);
                        return true;
                }
            }

            if (st.Off)
            {
                await lamp.SetPowerAsync(true, ct).ConfigureAwait(false);
                st.Off = false;
                st.SentBrightness = null;
            }

            var t = Math.Clamp(value / 100.0, 0, 1);
            await SetBrightnessIfChangedAsync(lamp, st, (int)Math.Round(minB + (maxB - minB) * t), ct).ConfigureAwait(false);

            var k = 255.0 / Math.Max(1.0, max);
            var full = ColorParser.Saturate(new RgbColor(
                (byte)Math.Min(255, Math.Round(cur.R * k)), (byte)Math.Min(255, Math.Round(cur.G * k)), (byte)Math.Min(255, Math.Round(cur.B * k))), s.Saturation);
            if (st.SentColor is { } prev && MaxDelta(prev, full) < s.MinChange) return true;
            st.SentColor = full;
            await sink.PushAsync(full, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task SetBrightnessIfChangedAsync(IBrightnessSink lamp, ZoneState st, int percent, CancellationToken ct, int minChange = 2)
    {
        percent = Math.Clamp(percent, 1, 100);
        if (st.SentBrightness is { } b && Math.Abs(b - percent) < minChange) return;
        st.SentBrightness = percent;
        await lamp.SetBrightnessAsync(percent, ct).ConfigureAwait(false);
    }

    private static int MaxDelta(RgbColor a, RgbColor b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
}
