using System.Numerics;
using System.Text.Json.Serialization;
using LiLO.Core.Ambilight;
using LiLO.Core.Devices;

namespace LiLO.Core.Audio;

public sealed record BandLevels(double Bass, double Mid, double High);

/// <summary>FFT-based band analyzer with a shared decaying peak, preserving relative band strengths.</summary>
public sealed class SpectrumAnalyzer
{
    public const int FftSize = 2048;
    private double _peak = 1e-3;
    private readonly double _peakDecay;

    public SpectrumAnalyzer(double peakDecay = 0.995) => _peakDecay = peakDecay;

    public BandLevels Analyze(ReadOnlySpan<float> samples, int sampleRate)
    {
        var raw = AnalyzeRaw(samples, sampleRate);
        _peak = Math.Max(Math.Max(Math.Max(raw.Bass, Math.Max(raw.Mid, raw.High)), 1e-3), _peak * _peakDecay);
        return new(Math.Clamp(raw.Bass / _peak, 0, 1), Math.Clamp(raw.Mid / _peak, 0, 1), Math.Clamp(raw.High / _peak, 0, 1));
    }

    internal static BandLevels AnalyzeRaw(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (samples.Length < FftSize) return new(0, 0, 0);
        var data = new Complex[FftSize];
        var start = samples.Length - FftSize;
        for (var i = 0; i < FftSize; i++)
            data[i] = samples[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1)));
        Fft(data);

        var hz = (double)sampleRate / FftSize;
        return new(Band(data, hz, 20, 250), Band(data, hz, 250, 4000), Band(data, hz, 4000, 16000));
    }

    /// <summary>Energy of the bass sub-bands (20-60, 60-120, 120-250 Hz), used for onset detection.</summary>
    internal static double[] AnalyzeBassBands(ReadOnlySpan<float> samples, int sampleRate)
    {
        var result = new double[BassOnsetDetector.BandCount];
        if (samples.Length < FftSize) return result;
        var data = new Complex[FftSize];
        var start = samples.Length - FftSize;
        for (var i = 0; i < FftSize; i++)
            data[i] = samples[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1)));
        Fft(data);
        var hz = (double)sampleRate / FftSize;
        result[0] = Band(data, hz, 20, 60);
        result[1] = Band(data, hz, 60, 120);
        result[2] = Band(data, hz, 120, 250);
        return result;
    }

    private static double Band(Complex[] spectrum, double hzPerBin, double lowHz, double highHz)
    {
        var lo = Math.Max(1, (int)(lowHz / hzPerBin));
        var hi = Math.Min(FftSize / 2 - 1, (int)(highHz / hzPerBin));
        if (hi < lo) return 0;
        double energy = 0;
        for (var i = lo; i <= hi; i++) energy += spectrum[i].Magnitude * spectrum[i].Magnitude;
        return Math.Sqrt(energy) / FftSize * 4;
    }

    /// <summary>In-place radix-2 Cooley-Tukey FFT.</summary>
    internal static void Fft(Complex[] a)
    {
        var n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var w = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (var i = 0; i < n; i += len)
            {
                var wn = Complex.One;
                for (var k = 0; k < len / 2; k++)
                {
                    var u = a[i + k];
                    var v = a[i + k + len / 2] * wn;
                    a[i + k] = u + v;
                    a[i + k + len / 2] = u - v;
                    wn *= w;
                }
            }
        }
    }
}

public enum AudioVisualMode { Level, Spectrum, Beat, BeatPulse }
public enum AudioResponse { Calm, Balanced, Vivid }

/// <summary>
/// Three user colors per mode. Level: quiet, medium, loud. Spectrum: bass, mid, high. Beat: colors cycled on each beat.
/// </summary>
public sealed record ColorTrio(RgbColor First, RgbColor Second, RgbColor Third)
{
    public static ColorTrio LevelDefault { get; } = new(new(0, 255, 0), new(255, 200, 0), new(255, 0, 0));
    public static ColorTrio SpectrumDefault { get; } = new(new(255, 0, 0), new(0, 255, 0), new(0, 0, 255));
    public static ColorTrio BeatDefault { get; } = new(new(255, 0, 90), new(0, 140, 255), new(255, 220, 0));

    public const int MaxColors = 8;

    /// <summary>Number of colors in use (1..8). Colors beyond the third are stored in <see cref="More"/>.</summary>
    public int Count { get; init; } = 3;
    public List<RgbColor> More { get; init; } = new();
    public List<LightState>? Selections { get; init; }

    public bool Equals(ColorTrio? other) =>
        other is not null && First == other.First && Second == other.Second && Third == other.Third
        && Count == other.Count && More.SequenceEqual(other.More)
        && (Selections is null ? other.Selections is null : other.Selections is not null && Selections.SequenceEqual(other.Selections));

    public override int GetHashCode() => HashCode.Combine(First, Second, Third, Count, More.Count);

    public IReadOnlyList<RgbColor> ToList()
    {
        List<RgbColor> all = [First, Second, Third, .. More];
        return all.Take(Math.Clamp(Count, 1, MaxColors)).ToList();
    }

    public static ColorTrio FromList(IReadOnlyList<RgbColor> colors)
    {
        var c = colors.Count == 0 ? [new RgbColor(255, 255, 255)] : colors.Take(MaxColors).ToList();
        RgbColor At(int i) => c[Math.Min(i, c.Count - 1)];
        return new(At(0), At(1), At(2)) { Count = c.Count, More = c.Skip(3).ToList() };
    }

    public IReadOnlyList<LightState> ToSelections()
    {
        var fallback = ToList().Select(c => LightSelection.Rgb(c)).ToList();
        return Selections is { Count: > 0 } && Selections.Count == fallback.Count ? Selections : fallback;
    }

    public static ColorTrio FromSelections(IReadOnlyList<LightState> selections)
    {
        var states = selections.Count == 0 ? [LightSelection.Rgb(new RgbColor(255, 255, 255))] : selections.Take(MaxColors).ToList();
        return FromList(states.Select(LightSelection.Preview).ToList()) with { Selections = states };
    }

    [JsonIgnore]
    public bool HasExtendedSelections => ToSelections().Any(IsExtended);

    public static bool IsExtended(LightState selection) =>
        selection.Power == false || selection.ColorTemperature is not null || (selection.Brightness ?? 100) != 100;

    /// <summary>Additive mix of the three colors weighted by 0..1 amounts (spectrum mode).</summary>
    public RgbColor Mix(double a, double b, double c)
    {
        static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return new(
            Clamp(First.R * a + Second.R * b + Third.R * c),
            Clamp(First.G * a + Second.G * b + Third.G * c),
            Clamp(First.B * a + Second.B * b + Third.B * c));
    }
}

public sealed record AudioVisualizerSettings
{
    public AudioVisualMode Mode { get; init; } = AudioVisualMode.Spectrum;
    public int TargetFps { get; init; } = 25;

    /// <summary>Input gain multiplier (0.5 = less sensitive, 2 = more sensitive).</summary>
    public double Sensitivity { get; init; } = 1.0;
    public bool AutoGain { get; init; } = true;
    public AudioResponse Response { get; init; } = AudioResponse.Balanced;
    /// <summary>Silence threshold applied to the raw RMS signal (0..1).</summary>
    public double NoiseGate { get; init; } = 0.0005;
    public bool FollowBrightness { get; init; }
    public int MaxBrightness { get; init; } = 100;
    public int BeatRestBrightness { get; init; } = 1;
    public bool BeatCycleColors { get; init; }
    public ColorTrio BeatColors { get; init; } = ColorTrio.BeatDefault;
    public bool UseWhite { get; init; }
    public int WhiteKelvin { get; init; } = 2700;
    public bool BeatColorTransition { get; init; }
    public RgbColor BeatStartColor { get; init; } = new(0, 0, 0);
    public RgbColor BeatTargetColor { get; init; } = new(255, 0, 90);
    public LightState? BeatStartSelection { get; init; }
    public LightState? BeatTargetSelection { get; init; }

    /// <summary>Custom colors for the selected mode; null keeps the built-in color scheme.</summary>
    public ColorTrio? Colors { get; init; }
}

/// <summary>Turns audio into lamp colors: level (green to red), frequency bands (bass red, mid green, high blue) or beat pulses.</summary>
public sealed class AudioVisualizer
{
    private readonly IAudioSource _source;

    public AudioVisualizer(IAudioSource source) => _source = source;
    public event Action<double>? InputLevelChanged;

    public async Task RunAsync(AudioVisualizerSettings settings, IReadOnlyList<IColorSink> sinks, CancellationToken ct, Func<AudioVisualizerSettings>? currentSettings = null)
    {
        var ring = new float[SpectrumAnalyzer.FftSize];
        var gate = new object();
        long lastFrame = 0;
        var sampleRate = 48000;

        using var captureCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var capture = _source.RunAsync(frame =>
        {
            lock (gate)
            {
                var n = Math.Min(frame.Samples.Length, ring.Length);
                Array.Copy(ring, n, ring, 0, ring.Length - n);
                Array.Copy(frame.Samples, frame.Samples.Length - n, ring, ring.Length - n, n);
                sampleRate = frame.SampleRate;
                lastFrame = Environment.TickCount64;
            }
            return ValueTask.CompletedTask;
        }, captureCts.Token);

        var spectrum = new SpectrumAnalyzer();
        var beats = new BeatDetector();
        var onsets = new BassOnsetDetector();
        var autoGain = new AudioGainController();
        var interval = 1.0 / Math.Clamp(settings.TargetFps, 5, 60);
        var relativeLevel = new RelativeAudioLevel(1.0 / interval);
        double level = 0, envelope = 0, hue = 0;
        (double R, double G, double B)? smoothedColor = null;
        var beatIndex = 0;
        var pulseIndex = -1;
        var buffer = new float[ring.Length];
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(interval));
        RgbColor? last = null;
        int? lastWhiteKelvin = null;
        int? lastBrightness = null;
        LightState? lastExtended = null;
        bool wasExtended = false, powerOff = false;
        long lastMeter = 0;

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                settings = currentSettings?.Invoke() ?? settings;
                var sensitivity = Math.Clamp(settings.Sensitivity, 0.1, 20);
                if (capture.IsCompleted)
                {
                    await capture.ConfigureAwait(false);
                    throw new InvalidOperationException("Die Audioaufnahme wurde unerwartet beendet.");
                }
                int rate;
                bool silent;
                lock (gate)
                {
                    Array.Copy(ring, buffer, ring.Length);
                    rate = sampleRate;
                    silent = Environment.TickCount64 - lastFrame > 400;
                }
                if (silent) Array.Clear(buffer);
                var inputRms = AudioAnalysis.Rms(buffer.AsSpan(buffer.Length - 1024));
                var gateLevel = Math.Clamp(settings.NoiseGate, 0, 1);
                var gated = inputRms <= gateLevel;
                var bassBands = settings.Mode == AudioVisualMode.BeatPulse && !gated && !silent
                    ? SpectrumAnalyzer.AnalyzeBassBands(buffer, rate) : new double[BassOnsetDetector.BandCount];
                var gain = sensitivity * (settings.AutoGain ? autoGain.Update(inputRms, gateLevel, interval) : 1);
                if (gated) Array.Clear(buffer);
                for (var i = 0; i < buffer.Length; i++) buffer[i] = (float)Math.Clamp(buffer[i] * gain, -1, 1);
                if (Environment.TickCount64 - lastMeter >= 100)
                {
                    InputLevelChanged?.Invoke(inputRms);
                    lastMeter = Environment.TickCount64;
                }

                RgbColor color;
                BandLevels? currentBands = null;
                switch (settings.Mode)
                {
                    case AudioVisualMode.Level:
                    {
                        var target = relativeLevel.Update(inputRms, gated || silent);
                        level += (target - level) * (target > level ? 0.65 : 0.35);
                        var c = settings.Colors is { } custom ? ColorParser.Lerp(custom.ToList(), level) : AudioAnalysis.LevelToColor(level);
                        var s = 0.15 + 0.85 * level;
                        color = new RgbColor((byte)(c.R * s), (byte)(c.G * s), (byte)(c.B * s));
                        break;
                    }
                    case AudioVisualMode.Spectrum:
                    {
                        var b = spectrum.Analyze(buffer, rate);
                        if (silent) b = new(0, 0, 0);
                        currentBands = b;
                        var trio = settings.Colors ?? ColorTrio.SpectrumDefault;
                        color = trio.Mix(Math.Pow(b.Bass, 1.5), Math.Pow(b.Mid, 1.5), Math.Pow(b.High, 1.5));
                        break;
                    }
                    case AudioVisualMode.BeatPulse:
                    {
                        if (onsets.Process(bassBands, gated || silent, gateLevel, Environment.TickCount64))
                        {
                            envelope = 1;
                            pulseIndex++;
                        }
                        else envelope *= settings.Response switch { AudioResponse.Calm => 0.90, AudioResponse.Vivid => 0.68, _ => 0.80 };
                        var pulsePalette = settings.BeatColors.ToList();
                        color = pulsePalette[settings.BeatCycleColors ? Math.Max(0, pulseIndex) % pulsePalette.Count : 0];
                        break;
                    }
                    default:
                    {
                        var b = spectrum.Analyze(buffer, rate);
                        if (!silent && beats.Process(b.Bass, DateTimeOffset.UtcNow))
                        {
                            envelope = 1;
                            hue = (hue + 47) % 360;
                            beatIndex++;
                        }
                        else envelope *= settings.Response switch { AudioResponse.Calm => 0.92, AudioResponse.Vivid => 0.68, _ => 0.82 };
                        var c = settings.Colors is { } palette ? palette.ToList()[beatIndex % palette.ToList().Count] : RgbColor.FromHsv((int)hue, 100, 100);
                        color = new RgbColor((byte)(c.R * envelope), (byte)(c.G * envelope), (byte)(c.B * envelope));
                        break;
                    }
                }

                if (!settings.UseWhite && settings.BeatColorTransition && settings.Mode is (AudioVisualMode.Beat or AudioVisualMode.BeatPulse))
                    color = ColorParser.Lerp([settings.BeatStartColor, settings.BeatTargetColor], envelope);

                var maxBrightness = Math.Clamp(settings.MaxBrightness, 1, 100);
                var brightnessLevel = settings.Mode is AudioVisualMode.Beat or AudioVisualMode.BeatPulse
                    ? envelope : AudioAnalysis.RmsToLevel(AudioAnalysis.Rms(buffer.AsSpan(buffer.Length - 1024)));
                var targetBrightness = settings.Mode == AudioVisualMode.BeatPulse
                    ? (int)Math.Round(Math.Clamp(settings.BeatRestBrightness, 1, maxBrightness)
                        + (maxBrightness - Math.Clamp(settings.BeatRestBrightness, 1, maxBrightness)) * envelope)
                    : settings.FollowBrightness
                    ? Math.Clamp((int)Math.Round(brightnessLevel * maxBrightness), 1, maxBrightness)
                    : maxBrightness;

                LightState? selected = null;
                if (!settings.UseWhite && settings.BeatColorTransition && settings.Mode is (AudioVisualMode.Beat or AudioVisualMode.BeatPulse)
                    && (settings.BeatStartSelection is { } start && ColorTrio.IsExtended(start)
                        || settings.BeatTargetSelection is { } targetSelection && ColorTrio.IsExtended(targetSelection)))
                {
                    selected = LightSelection.Interpolate(settings.BeatStartSelection ?? LightSelection.Rgb(settings.BeatStartColor),
                        settings.BeatTargetSelection ?? LightSelection.Rgb(settings.BeatTargetColor), envelope <= 0.01 ? 0 : envelope);
                }
                else if (!settings.UseWhite && !(settings.BeatColorTransition && settings.Mode is (AudioVisualMode.Beat or AudioVisualMode.BeatPulse)))
                {
                    var palette = settings.Mode == AudioVisualMode.BeatPulse ? settings.BeatColors : settings.Colors;
                    if (palette?.HasExtendedSelections == true)
                    {
                        var choices = palette.ToSelections();
                        selected = settings.Mode switch
                        {
                            AudioVisualMode.Level => InterpolateSelections(choices, level),
                            AudioVisualMode.Spectrum => choices[DominantBand(currentBands, choices.Count)],
                            AudioVisualMode.BeatPulse => choices[settings.BeatCycleColors ? Math.Max(0, pulseIndex) % choices.Count : 0],
                            _ => choices[beatIndex % choices.Count],
                        };
                        if (settings.Mode == AudioVisualMode.Beat && selected.Power != false)
                            targetBrightness = Math.Max(1, (int)Math.Round(targetBrightness * envelope));
                    }
                }
                if (selected is not null)
                {
                    if (sinks.Any(s => s is not IBrightnessSink))
                        throw new InvalidOperationException("Eine Lampe unterstützt Helligkeit oder Ein/Aus im Musik-Modus nicht.");
                    if (selected.Power == false)
                    {
                        if (!powerOff)
                            await Task.WhenAll(sinks.Cast<IBrightnessSink>().Select(s => s.SetPowerAsync(false, ct).AsTask())).ConfigureAwait(false);
                        powerOff = true;
                        lastExtended = selected;
                        wasExtended = true;
                        continue;
                    }
                    if (powerOff)
                    {
                        await Task.WhenAll(sinks.Cast<IBrightnessSink>().Select(s => s.SetPowerAsync(true, ct).AsTask())).ConfigureAwait(false);
                        powerOff = false;
                        lastExtended = null;
                    }
                    if (selected.ColorTemperature is { } kelvin)
                    {
                        if (sinks.Any(s => s is not IWhiteColorSink))
                            throw new InvalidOperationException("Eine Lampe unterstützt kein Weißlicht im Musik-Modus.");
                        if (lastExtended?.ColorTemperature != kelvin)
                            await Task.WhenAll(sinks.Cast<IWhiteColorSink>().Select(s => s.SetColorTemperatureAsync(kelvin, ct).AsTask())).ConfigureAwait(false);
                    }
                    else if (selected.Rgb is { } rgb && (lastExtended?.Rgb != rgb || lastExtended.ColorTemperature is not null))
                        await Task.WhenAll(sinks.Select(s => s.PushAsync(rgb, ct).AsTask())).ConfigureAwait(false);

                    var selectedBrightness = Math.Clamp((int)Math.Round(targetBrightness * Math.Clamp(selected.Brightness ?? 100, 1, 100) / 100.0), 1, maxBrightness);
                    if (lastExtended?.Brightness != selectedBrightness)
                        await Task.WhenAll(sinks.Cast<IBrightnessSink>().Select(s => s.SetBrightnessAsync(selectedBrightness, ct).AsTask())).ConfigureAwait(false);
                    lastExtended = selected with { Brightness = selectedBrightness };
                    wasExtended = true;
                    continue;
                }
                if (wasExtended)
                {
                    if (powerOff)
                        await Task.WhenAll(sinks.Cast<IBrightnessSink>().Select(s => s.SetPowerAsync(true, ct).AsTask())).ConfigureAwait(false);
                    powerOff = false;
                    wasExtended = false;
                    lastExtended = null;
                    last = null;
                    lastWhiteKelvin = null;
                    lastBrightness = null;
                    smoothedColor = null;
                }

                if (settings.UseWhite)
                {
                    var kelvin = Math.Clamp(settings.WhiteKelvin, 1700, 6500);
                    if (lastWhiteKelvin != kelvin)
                    {
                        if (sinks.Any(s => s is not IWhiteColorSink))
                            throw new InvalidOperationException("Eine Lampe unterstützt kein Weißlicht im Musik-Modus.");
                        await Task.WhenAll(sinks.Cast<IWhiteColorSink>().Select(s => s.SetColorTemperatureAsync(kelvin, ct).AsTask())).ConfigureAwait(false);
                        lastWhiteKelvin = kelvin;
                    }
                    last = null;
                    smoothedColor = null;
                }
                else
                {
                    if (lastWhiteKelvin is not null) { last = null; smoothedColor = null; }
                    lastWhiteKelvin = null;
                }

                if (!settings.UseWhite && settings.Mode == AudioVisualMode.BeatPulse && last != color)
                {
                    await Task.WhenAll(sinks.Select(s => s.PushAsync(color, ct).AsTask())).ConfigureAwait(false);
                    last = color;
                }
                if (lastBrightness is null || Math.Abs(targetBrightness - lastBrightness.Value) >= (settings.Mode == AudioVisualMode.BeatPulse ? 1 : settings.FollowBrightness ? 2 : 1))
                {
                    foreach (var sink in sinks.OfType<IBrightnessSink>())
                        await sink.SetBrightnessAsync(targetBrightness, ct).ConfigureAwait(false);
                    lastBrightness = targetBrightness;
                }

                if (settings.UseWhite || settings.Mode == AudioVisualMode.BeatPulse) continue;
                var weight = settings.Response switch { AudioResponse.Calm => 0.18, AudioResponse.Vivid => 0.8, _ => 0.45 };
                var previous = smoothedColor ?? (color.R, color.G, color.B);
                var current = (R: previous.R + (color.R - previous.R) * weight,
                    G: previous.G + (color.G - previous.G) * weight, B: previous.B + (color.B - previous.B) * weight);
                smoothedColor = current;
                color = new RgbColor((byte)Math.Round(current.R), (byte)Math.Round(current.G), (byte)Math.Round(current.B));
                if (last is { } l && Math.Max(Math.Abs(l.R - color.R), Math.Max(Math.Abs(l.G - color.G), Math.Abs(l.B - color.B))) < 4) continue;
                last = color;
                await Task.WhenAll(sinks.Select(s => PushSafe(s, color, ct))).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            captureCts.Cancel();
            try { await capture.ConfigureAwait(false); }
            catch (OperationCanceledException) when (captureCts.IsCancellationRequested) { }
        }
    }

    private static LightState InterpolateSelections(IReadOnlyList<LightState> choices, double amount)
    {
        if (choices.Count == 1) return choices[0];
        var position = Math.Clamp(amount, 0, 1) * (choices.Count - 1);
        var index = Math.Min((int)position, choices.Count - 1);
        return index == choices.Count - 1 ? choices[index] : LightSelection.Interpolate(choices[index], choices[index + 1], position - index);
    }

    private static int DominantBand(BandLevels? levels, int count)
    {
        if (levels is null || count < 2) return 0;
        return levels.Mid > levels.Bass && levels.Mid >= levels.High ? 1
            : levels.High > levels.Bass && levels.High > levels.Mid && count > 2 ? 2 : 0;
    }

    private static async Task PushSafe(IColorSink sink, RgbColor color, CancellationToken ct)
    {
        try { await sink.PushAsync(color, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
    }
}
