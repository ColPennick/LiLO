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

    private sealed class RecordingSink : IColorSink, IBrightnessSink
    {
        public List<int> Brightness { get; } = [];
        public ValueTask PushAsync(RgbColor color, CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask SetBrightnessAsync(int percent, CancellationToken ct) { Brightness.Add(percent); return ValueTask.CompletedTask; }
        public ValueTask SetPowerAsync(bool on, CancellationToken ct) => ValueTask.CompletedTask;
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
