using LiLO.Core.Ambilight;
using LiLO.Core.Devices;

namespace LiLO.Core.Tests;

public class AmbilightDarkTests
{
    private sealed class FakeCapture(byte level) : IScreenCaptureSource
    {
        public ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct)
        {
            var data = new byte[8 * 8 * 4];
            for (var i = 0; i < data.Length; i += 4) (data[i], data[i + 1], data[i + 2], data[i + 3]) = (level, level, (byte)(level * 2), 255);
            return ValueTask.FromResult<ScreenFrame?>(new ScreenFrame(8, 8, 32, data));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeSink : IColorSink, IBrightnessSink
    {
        public List<string> Log { get; } = [];
        public ValueTask PushAsync(RgbColor color, CancellationToken ct) { Log.Add($"rgb {color.R},{color.G},{color.B}"); return default; }
        public ValueTask SetBrightnessAsync(int percent, CancellationToken ct) { Log.Add($"bright {percent}"); return default; }
        public ValueTask SetPowerAsync(bool on, CancellationToken ct) { Log.Add(on ? "on" : "off"); return default; }
    }

    private static async Task<List<string>> RunAsync(byte level, AmbilightSettings settings)
    {
        var sink = new FakeSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        try { await new AmbilightEngine(new FakeCapture(level)).RunAsync(settings with { TargetFps = 30, Smoothing = 0 }, [new AmbilightZone(ScreenRegion.Full, sink)], cts.Token); }
        catch (OperationCanceledException) { }
        return sink.Log;
    }

    [Fact]
    public async Task BlackPicture_CanSwitchLampOff()
    {
        var log = await RunAsync(0, new AmbilightSettings { Dark = DarkBehavior.Off });
        Assert.Equal("off", log[0]);
        Assert.DoesNotContain(log, l => l.StartsWith("rgb"));
    }

    [Fact]
    public async Task BlackPicture_Dims_InsteadOfLightingUp()
    {
        var log = await RunAsync(2, new AmbilightSettings { Dark = DarkBehavior.Dim, MinBrightness = 3 });
        Assert.Contains("bright 3", log);
        Assert.DoesNotContain(log, l => l.StartsWith("rgb"));
    }

    [Fact]
    public async Task DimPicture_SendsFullColorWithLowBrightness()
    {
        var log = await RunAsync(20, new AmbilightSettings());
        Assert.Contains("rgb 255,128,128", log);
        var bright = int.Parse(log.First(l => l.StartsWith("bright")).Split(' ')[1]);
        Assert.InRange(bright, 5, 80);
    }
}
