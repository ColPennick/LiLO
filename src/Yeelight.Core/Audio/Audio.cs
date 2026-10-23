using Yeelight.Core.Devices;

namespace Yeelight.Core.Audio;

/// <summary>Mono float samples (-1..1) from microphone or WASAPI loopback.</summary>
public sealed record AudioFrame(float[] Samples, int SampleRate);

public interface IAudioSource : IAsyncDisposable
{
    string Name { get; }
    Task RunAsync(Func<AudioFrame, ValueTask> onFrame, CancellationToken ct);
}

public static class AudioAnalysis
{
    public static double Rms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return 0;
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    /// <summary>Level visualizer: green (quiet) through yellow to red (loud). <paramref name="level"/> is 0..1.</summary>
    public static RgbColor LevelToColor(double level)
    {
        level = Math.Clamp(level, 0, 1);
        return RgbColor.FromHsv(120 * (1 - level), 100, 100);
    }

    /// <summary>Maps RMS to a perceptual 0..1 level (dBFS, floor at -60 dB).</summary>
    public static double RmsToLevel(double rms) =>
        rms <= 0 ? 0 : Math.Clamp((20 * Math.Log10(rms) + 60) / 60, 0, 1);
}

/// <summary>Energy-based beat detector: a beat is energy well above the recent average.</summary>
public sealed class BeatDetector
{
    private readonly Queue<double> _history = new();
    private readonly int _historyLength;
    private readonly double _sensitivity;
    private readonly TimeSpan _minInterval;
    private DateTimeOffset _lastBeat = DateTimeOffset.MinValue;

    public BeatDetector(int historyLength = 43, double sensitivity = 1.4, TimeSpan? minInterval = null)
    {
        _historyLength = historyLength;
        _sensitivity = sensitivity;
        _minInterval = minInterval ?? TimeSpan.FromMilliseconds(200);
    }

    public bool Process(double energy, DateTimeOffset now)
    {
        var avg = _history.Count > 0 ? _history.Average() : 0;
        _history.Enqueue(energy);
        if (_history.Count > _historyLength) _history.Dequeue();

        if (_history.Count < _historyLength / 2 || energy < 0.01) return false;
        if (energy <= avg * _sensitivity || now - _lastBeat < _minInterval) return false;
        _lastBeat = now;
        return true;
    }
}
