using LiLO.Core.Devices;

namespace LiLO.Core.Audio;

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

/// <summary>Slowly adjusts input gain towards a target RMS without amplifying gated silence.</summary>
public sealed class AudioGainController
{
    private double _gain = 1;

    public double Update(double rms, double noiseGate, double elapsedSeconds)
    {
        if (rms <= Math.Max(0, noiseGate)) return _gain;
        var target = Math.Clamp(0.15 / rms, 0.1, 1000);
        var timeConstant = target < _gain ? 0.2 : 1.0;
        var weight = 1 - Math.Exp(-Math.Max(0, elapsedSeconds) / timeConstant);
        _gain += (target - _gain) * weight;
        return _gain;
    }
}

/// <summary>Maps the recent range of active input levels to a relative 0..1 visual level.</summary>
internal sealed class RelativeAudioLevel
{
    private readonly Queue<double> _history = new();
    private readonly int _capacity;
    private int _silentFrames;
    private readonly int _resetAfterSilence;

    public RelativeAudioLevel(double framesPerSecond)
    {
        _capacity = Math.Max(20, (int)Math.Round(framesPerSecond * 8));
        _resetAfterSilence = Math.Max(1, (int)Math.Round(framesPerSecond * 5));
    }

    public double Update(double rms, bool silent)
    {
        if (silent || rms <= 0)
        {
            if (++_silentFrames >= _resetAfterSilence) _history.Clear();
            return 0;
        }

        _silentFrames = 0;
        var db = 20 * Math.Log10(rms);
        _history.Enqueue(db);
        if (_history.Count > _capacity) _history.Dequeue();
        var ordered = _history.OrderBy(x => x).ToArray();
        var low = ordered[(int)((ordered.Length - 1) * 0.1)];
        var high = ordered[(int)((ordered.Length - 1) * 0.9)];

        // Avoid turning tiny level fluctuations into full-range flashes.
        if (high - low < 6)
        {
            var center = (high + low) / 2;
            low = center - 3;
            high = center + 3;
        }
        return Math.Clamp((db - low) / (high - low), 0, 1);
    }
}

/// <summary>Detects rising bass transients against a recent baseline; never predicts beats.</summary>
internal sealed class BassOnsetDetector
{
    public const int BandCount = 3;
    private const double Alpha = 0.04;

    private readonly double[] _mean = new double[BandCount], _variance = new double[BandCount], _previous = new double[BandCount];
    private readonly Queue<long> _intervals = new();
    private long _lastOnset = long.MinValue;

    public bool Process(double bass, bool gated, double noiseGate, long nowMilliseconds) =>
        Process([bass, 0, 0], gated, noiseGate, nowMilliseconds);

    /// <summary>
    /// Every bass sub-band keeps its own adaptive baseline (mean and deviation), so the detector adjusts to each song's
    /// bass range. A beat is a clear, rising excursion above the baseline in any band.
    /// </summary>
    public bool Process(ReadOnlySpan<double> bands, bool gated, double noiseGate, long nowMilliseconds)
    {
        var onset = false;
        for (var i = 0; i < BandCount; i++)
        {
            var value = gated || i >= bands.Length ? 0 : Math.Max(0, bands[i]);
            var deviation = Math.Max(Math.Sqrt(_variance[i]), _mean[i] * 0.3);
            if (value > Math.Max(noiseGate * 0.25, _mean[i] + 2 * deviation)
                && value > _previous[i] * 1.2
                && value - _previous[i] > _mean[i] * 0.25)
                onset = true;
            var delta = value - _mean[i];
            _mean[i] += Alpha * delta;
            _variance[i] = (1 - Alpha) * (_variance[i] + Alpha * delta * delta);
            _previous[i] = value;
        }

        if (!onset || (_lastOnset != long.MinValue && nowMilliseconds - _lastOnset < MinInterval())) return false;
        if (_lastOnset != long.MinValue && nowMilliseconds - _lastOnset < 2000)
        {
            _intervals.Enqueue(nowMilliseconds - _lastOnset);
            if (_intervals.Count > 8) _intervals.Dequeue();
        }
        _lastOnset = nowMilliseconds;
        return true;
    }

    // Refractory time follows the recent tempo, so fast beats are not swallowed and hi-hat flutter is ignored.
    private double MinInterval()
    {
        if (_intervals.Count < 3) return 220;
        var sorted = _intervals.Order().ToArray();
        return Math.Clamp(sorted[sorted.Length / 2] * 0.55, 180, 350);
    }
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
