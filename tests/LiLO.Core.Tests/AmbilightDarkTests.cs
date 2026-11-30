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

    private sealed class ChangingCapture : IScreenCaptureSource
    {
        private int _frames;
        public ValueTask<ScreenFrame?> CaptureAsync(CancellationToken ct)
        {
            var value = (byte)(Interlocked.Increment(ref _frames) <= 3 ? 0 : 128);
            return ValueTask.FromResult<ScreenFrame?>(new ScreenFrame(1, 1, 4, [value, value, value, 255]));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
        Assert.Equal(17, bright);
    }

    [Theory]
    [InlineData(10, 9)]
    [InlineData(40, 32)]
    [InlineData(100, 79)]
    public async Task PictureBrightness_ScalesWithinConfiguredRange(byte level, int expected)
    {
        var log = await RunAsync(level, new AmbilightSettings { MinBrightness = 1, MaxBrightness = 100 });
        Assert.Contains($"bright {expected}", log);
    }

    [Fact]
    public async Task MinimumCannotExceedConfiguredMaximum()
    {
        var log = await RunAsync(20, new AmbilightSettings { MinBrightness = 50, MaxBrightness = 20 });
        Assert.Contains("bright 20", log);
    }

    [Fact]
    public async Task FixedBrightness_DoesNotChangeBrightnessOrPower()
    {
        var log = await RunAsync(20, new AmbilightSettings { FollowBrightness = false, Dark = DarkBehavior.Off });
        Assert.Contains("rgb 40,20,20", log);
        Assert.Contains("bright 100", log);
        Assert.DoesNotContain("off", log);
    }

    [Fact]
    public async Task DarkOffMode_RestoresPowerAndBrightnessWhenPictureBrightens()
    {
        var sink = new FakeSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        try
        {
            await new AmbilightEngine(new ChangingCapture()).RunAsync(
                new AmbilightSettings { TargetFps = 30, Smoothing = 0, Dark = DarkBehavior.Off, MaxBrightness = 60 },
                [new AmbilightZone(ScreenRegion.Full, sink)], cts.Token);
        }
        catch (OperationCanceledException) { }
        Assert.Equal("off", sink.Log[0]);
        Assert.Equal("on", sink.Log[1]);
        Assert.Contains("bright 31", sink.Log);
    }

    [Fact]
    public async Task BrightnessUpdatesWhenPictureChanges()
    {
        var sink = new FakeSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        try
        {
            await new AmbilightEngine(new ChangingCapture()).RunAsync(
                new AmbilightSettings { TargetFps = 30, Smoothing = 0 },
                [new AmbilightZone(ScreenRegion.Full, sink)], cts.Token);
        }
        catch (OperationCanceledException) { }
        Assert.Equal(["bright 1", "bright 51"], sink.Log.Where(l => l.StartsWith("bright")));
    }

    [Fact]
    public async Task SwitchingToFixedBrightnessWhileDarkTurnsLampBackOn()
    {
        var sink = new FakeSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var calls = 0;
        var initial = new AmbilightSettings { TargetFps = 30, Smoothing = 0, Dark = DarkBehavior.Off };
        try
        {
            await new AmbilightEngine(new FakeCapture(0)).RunAsync(initial,
                [new AmbilightZone(ScreenRegion.Full, sink)], cts.Token,
                () => ++calls < 4 ? initial : initial with { FollowBrightness = false, MaxBrightness = 30 });
        }
        catch (OperationCanceledException) { }
        Assert.Equal("off", sink.Log[0]);
        Assert.Equal("on", sink.Log[1]);
        Assert.Contains("bright 30", sink.Log);
    }

    [Fact]
    public void BrightnessIncludesDarkAndGreyPixelsEvenWhenFilteringColors()
    {
        var frame = new ScreenFrame(2, 1, 8, [0, 0, 255, 255, 0, 0, 0, 255]);
        var sample = ColorAnalyzer.Analyze(frame, ScreenRegion.Full, null, ZoneColorMode.Dominant, 0.5, 1);
        Assert.Equal(new RgbColor(255, 0, 0), sample.Color);
        Assert.Equal(127.5, sample.Brightness);
    }
}
