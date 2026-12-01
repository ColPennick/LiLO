using LiLO.Core.Audio;
using LiLO.Core.Ambilight;
using LiLO.Core.Devices;
using NAudio.Wave;

namespace LiLO.Core.Tests;

public class AudioGainTests
{
    [Theory]
    [InlineData(0.001)]
    [InlineData(0.1)]
    public void BassOnsetsReactToRealTransientsNotConstantBassOrSilence(double strength)
    {
        var detector = new BassOnsetDetector();
        long time = 0;
        for (var i = 0; i < 30; i++, time += 40) Assert.False(detector.Process(0, true, 0.00001, time));
        Assert.True(detector.Process(strength, false, 0.00001, time));
        for (var i = 0; i < 15; i++)
        {
            time += 40;
            Assert.False(detector.Process(strength, false, 0.00001, time));
        }
        for (var i = 0; i < 30; i++)
        {
            time += 40;
            Assert.False(detector.Process(0, true, 0.00001, time));
        }
        Assert.True(detector.Process(strength, false, 0.00001, time + 40));
    }

    [Fact]
    public void BassOnsetsDetectBeatsInAnySubBand()
    {
        var detector = new BassOnsetDetector();
        long time = 0;
        for (var i = 0; i < 30; i++, time += 40) detector.Process(new double[3], true, 0.00001, time);
        Assert.True(detector.Process(new[] { 0.0, 0.0, 0.05 }, false, 0.00001, time));
    }

    [Fact]
    public void ColorListsKeepTheirCountAndFlowsScaleWithSpeed()
    {
        var colors = Enumerable.Range(0, 5).Select(i => new RgbColor((byte)i, 0, 0)).ToList();
        Assert.Equal(colors, ColorTrio.FromList(colors).ToList());
        Assert.Equal(2, ColorTrio.FromList(colors.Take(2).ToList()).ToList().Count);
        var flow = new LiLO.Core.Effects.ColorFlow { Name = "t", Steps = [LiLO.Core.Effects.FlowStep.Color(1000, colors[1])], Speed = 4 };
        Assert.StartsWith("250,1,", flow.ToExpression());
    }

    [Fact]
    public void BassOnsetsRejectNoiseAndDuplicateRapidHits()
    {
        var detector = new BassOnsetDetector();
        Assert.False(detector.Process(0.1, true, 0.001, 0));
        Assert.True(detector.Process(0.1, false, 0.001, 40));
        detector.Process(0, true, 0.001, 80);
        Assert.False(detector.Process(0.2, false, 0.001, 120));
    }

    [Theory]
    [InlineData(0.001)]
    [InlineData(0.1)]
    public void RelativeLevelUsesQuietAndLoudPartsAtDifferentPlaybackVolumes(double volume)
    {
        var level = new RelativeAudioLevel(25);
        for (var i = 0; i < 50; i++) level.Update(volume, false);
        var quiet = level.Update(volume * 0.25, false);
        var loud = level.Update(volume * 4, false);
        Assert.Equal(0, quiet);
        Assert.Equal(1, loud);
    }

    [Fact]
    public void RelativeLevelResetsAfterLongSilenceButNotBetweenShortPauses()
    {
        var level = new RelativeAudioLevel(25);
        for (var i = 0; i < 30; i++) level.Update(0.1, false);
        Assert.Equal(0, level.Update(0, true));
        Assert.Equal(1, level.Update(0.4, false));
        for (var i = 0; i < 125; i++) level.Update(0, true);
        Assert.Equal(0.5, level.Update(0.4, false), 6);
    }

    private sealed class ConstantAudio(float amplitude) : IAudioSource
    {
        public string Name => "Test";
        public async Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
        {
            var samples = Enumerable.Range(0, 2048).Select(i => amplitude * (float)Math.Sin(2 * Math.PI * 200 * i / 48000)).ToArray();
            while (!ct.IsCancellationRequested)
            {
                await onFrame(new AudioFrame(samples, 48000));
                await Task.Delay(20, ct);
            }
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingSink : IColorSink, IWhiteColorSink, IBrightnessSink
    {
        public List<int> Brightness { get; } = [];
        public List<RgbColor> Colors { get; } = [];
        public List<string> ColorCommands { get; } = [];
        public List<bool> Power { get; } = [];
        public ValueTask PushAsync(RgbColor color, CancellationToken ct) { Colors.Add(color); ColorCommands.Add("rgb"); return ValueTask.CompletedTask; }
        public ValueTask SetColorTemperatureAsync(int kelvin, CancellationToken ct) { ColorCommands.Add($"kelvin:{kelvin}"); return ValueTask.CompletedTask; }
        public ValueTask SetBrightnessAsync(int percent, CancellationToken ct) { Brightness.Add(percent); return ValueTask.CompletedTask; }
        public ValueTask SetPowerAsync(bool on, CancellationToken ct) { Power.Add(on); return ValueTask.CompletedTask; }
    }

    private sealed class BassPulseAudio : IAudioSource
    {
        public string Name => "Test";
        public async Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sample = 0;
            while (!ct.IsCancellationRequested)
            {
                var elapsed = clock.Elapsed.TotalSeconds;
                var active = elapsed is >= 0.3 and < 0.4 or >= 0.9 and < 1.0;
                var data = Enumerable.Range(sample, 960)
                    .Select(i => active ? (float)(0.2 * Math.Sin(2 * Math.PI * 90 * i / 48000)) : 0f).ToArray();
                sample += data.Length;
                await onFrame(new AudioFrame(data, 48000));
                await Task.Delay(20, ct);
            }
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task BeatPulseChangesBrightnessAndReturnsToRestWithoutChangingFixedColor()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2200));
        var colors = new ColorTrio(new(255, 0, 0), new(0, 255, 0), new(0, 0, 255));
        await new AudioVisualizer(new BassPulseAudio()).RunAsync(
            new AudioVisualizerSettings { Mode = AudioVisualMode.BeatPulse, MaxBrightness = 80, BeatRestBrightness = 5, BeatColors = colors },
            [sink], cts.Token);
        Assert.Equal(5, sink.Brightness.First());
        Assert.Contains(80, sink.Brightness);
        Assert.Equal(5, sink.Brightness.Last());
        Assert.All(sink.Colors, color => Assert.Equal(colors.First, color));
    }

    [Fact]
    public async Task BeatPulseCanCycleColorsOnDetectedBeats()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
        var colors = new ColorTrio(new(255, 0, 0), new(0, 255, 0), new(0, 0, 255));
        await new AudioVisualizer(new BassPulseAudio()).RunAsync(
            new AudioVisualizerSettings { Mode = AudioVisualMode.BeatPulse, BeatCycleColors = true, BeatColors = colors },
            [sink], cts.Token);
        Assert.Equal([colors.First, colors.Second], sink.Colors);
    }

    [Fact]
    public async Task BeatPulseTransitionsBetweenConfiguredColors()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1600));
        var start = new RgbColor(0, 0, 255);
        var target = new RgbColor(255, 0, 0);
        await new AudioVisualizer(new BassPulseAudio()).RunAsync(
            new AudioVisualizerSettings { Mode = AudioVisualMode.BeatPulse, BeatColorTransition = true, BeatStartColor = start, BeatTargetColor = target },
            [sink], cts.Token);
        Assert.Equal(start, sink.Colors.First());
        Assert.Contains(target, sink.Colors);
        Assert.InRange(sink.Colors.Last().B, 245, 255);
    }

    [Fact]
    public async Task AudioSwitchesBetweenRealWhiteAndRgbLive()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var calls = 0;
        var settings = new AudioVisualizerSettings { Mode = AudioVisualMode.BeatPulse };
        await new AudioVisualizer(new ConstantAudio(0)).RunAsync(settings, [sink], cts.Token, () =>
        {
            calls++;
            return calls < 3 ? settings
                : calls < 5 ? settings with { UseWhite = true, WhiteKelvin = 2700 }
                : calls < 7 ? settings with { UseWhite = true, WhiteKelvin = 5000 }
                : settings;
        });
        Assert.Equal(["rgb", "kelvin:2700", "kelvin:5000", "rgb"], sink.ColorCommands);
    }

    [Fact]
    public async Task AudioPaletteKeepsWhiteOffAndBlackDistinct()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var calls = 0;
        var settings = new AudioVisualizerSettings { Mode = AudioVisualMode.Level, FollowBrightness = false, MaxBrightness = 100 };
        await new AudioVisualizer(new ConstantAudio(0)).RunAsync(settings, [sink], cts.Token, () =>
        {
            calls++;
            var selection = calls < 4 ? LightSelection.White(4200, 35)
                : calls < 7 ? LightSelection.Off() : LightSelection.Rgb(new RgbColor(0, 0, 0), 40);
            return settings with { Colors = ColorTrio.FromSelections([selection]) };
        });
        Assert.Equal(["kelvin:4200", "rgb"], sink.ColorCommands);
        Assert.Equal([false, true], sink.Power);
        Assert.Equal(new RgbColor(0, 0, 0), sink.Colors.Single());
        Assert.Contains(35, sink.Brightness);
        Assert.Contains(40, sink.Brightness);
    }

    [Theory]
    [InlineData(0.002f, 0.0005, true)]
    [InlineData(0.0001f, 0.0005, false)]
    public async Task QuietAudioIsAmplifiedButNoiseBelowGateStaysDim(float amplitude, double gate, bool expectLight)
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
        await new AudioVisualizer(new ConstantAudio(amplitude)).RunAsync(
            new AudioVisualizerSettings { Mode = AudioVisualMode.Level, AutoGain = true, NoiseGate = gate, FollowBrightness = true, MaxBrightness = 60 },
            [sink], cts.Token);
        Assert.NotEmpty(sink.Brightness);
        if (expectLight) Assert.InRange(sink.Brightness.Last(), 20, 60);
        else Assert.All(sink.Brightness, b => Assert.Equal(1, b));
    }

    [Fact]
    public async Task FixedBrightnessChangesWhileAudioIsRunning()
    {
        var sink = new RecordingSink();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var calls = 0;
        var settings = new AudioVisualizerSettings { FollowBrightness = false, MaxBrightness = 20 };
        await new AudioVisualizer(new ConstantAudio(0.1f)).RunAsync(settings, [sink], cts.Token,
            () => ++calls < 4 ? settings : settings with { MaxBrightness = 50 });
        Assert.Equal([20, 50], sink.Brightness);
    }

    [Fact]
    public void AutomaticGainNormalizesQuietInputAndAttenuatesLoudInput()
    {
        var gain = new AudioGainController();
        double result = 0;
        for (var i = 0; i < 250; i++) result = gain.Update(0.003, 0.0005, 0.04);
        Assert.InRange(result * 0.003, 0.149, 0.151);
        for (var i = 0; i < 100; i++) result = gain.Update(0.3, 0.0005, 0.04);
        Assert.InRange(result * 0.3, 0.149, 0.151);
    }

    [Fact]
    public void AutomaticGainCanAdaptToVeryQuietDigitalAudio()
    {
        var gain = new AudioGainController();
        double result = 0;
        for (var i = 0; i < 250; i++) result = gain.Update(0.0001, 0.00001, 0.04);
        Assert.InRange(result, 990, 1000);
    }

    [Fact]
    public void SpectrumPreservesRelativeBandStrength()
    {
        var samples = Enumerable.Range(0, SpectrumAnalyzer.FftSize)
            .Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * 94 * i / 48000)
                + 0.05 * Math.Sin(2 * Math.PI * 1000 * i / 48000))).ToArray();
        var bands = new SpectrumAnalyzer().Analyze(samples, 48000);
        Assert.True(bands.Bass > bands.Mid * 5);
        Assert.True(bands.High < bands.Mid);
    }

    [Fact]
    public void AutomaticGainDoesNotIncreaseDuringSilenceOrGatedNoise()
    {
        var gain = new AudioGainController();
        for (var i = 0; i < 100; i++) Assert.Equal(1, gain.Update(0.0001, 0.0005, 0.04));
        Assert.Equal(1, gain.Update(0, 0, 1));
    }

    [Fact]
    public void ConvertsExtensibleFloatAndPackedPcm()
    {
        var floatFormat = new WaveFormatExtensible(48000, 32, 2);
        var floats = BitConverter.GetBytes(0.5f).Concat(BitConverter.GetBytes(-0.25f)).ToArray();
        Assert.Equal(0.125f, NAudioSource.ToMono(floats, floats.Length, floatFormat)[0]);
        var pcm = new WaveFormat(48000, 24, 1);
        Assert.Equal(-0.5f, NAudioSource.ToMono([0, 0, 0xc0], 3, pcm)[0]);
    }
}
