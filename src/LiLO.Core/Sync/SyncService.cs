using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LiLO.Core.Ambilight;
using LiLO.Core.Audio;
using LiLO.Core.Devices;
using LiLO.Core.Persistence;
using LiLO.Core.Protocol;
using LiLO.Core.Scenes;

namespace LiLO.Core.Sync;

public enum SyncKind { Ambilight, Audio }

/// <summary>Ambilight region choice. Zones assigns lamps in order: left, right, top, bottom.</summary>
public enum AmbilightArea { Full, Top, Bottom, Left, Right, Zones, Custom }

public sealed record SyncSettings
{
    public SyncKind Kind { get; init; } = SyncKind.Ambilight;
    /// <summary>Empty = all lamps.</summary>
    public string DeviceId { get; init; } = "";
    public int Brightness { get; init; } = 100;

    public AmbilightArea Area { get; init; } = AmbilightArea.Full;

    /// <summary>Monitor index to capture; negative = primary.</summary>
    public int Monitor { get; init; } = -1;
    /// <summary>Free rectangle used when <see cref="Area"/> is Custom.</summary>
    public NormalizedRect CustomRect { get; init; } = NormalizedRect.Full;
    public ZoneColorMode ColorMode { get; init; } = ZoneColorMode.Average;
    /// <summary>Ignore pixels less saturated than this (0..1), e.g. grey UI around a team color.</summary>
    public double MinSaturation { get; init; }

    /// <summary>Lamp brightness follows the picture brightness; a black picture then dims or switches the lamp off.</summary>
    public bool FollowBrightness { get; init; } = true;
    /// <summary>Lowest lamp brightness (percent) while following the picture.</summary>
    public int MinBrightness { get; init; } = 1;
    /// <summary>Picture brightness in percent below which it counts as dark.</summary>
    public double DarkThreshold { get; init; } = 4;
    public DarkBehavior Dark { get; init; } = DarkBehavior.Dim;
    public int Fps { get; init; } = 15;
    public double Smoothing { get; init; } = 0.5;
    /// <summary>Gaming mode: 30 FPS with minimal smoothing.</summary>
    public bool Gaming { get; init; }

    public AudioSourceKind AudioSource { get; init; } = AudioSourceKind.Loopback;
    public string AudioApp { get; init; } = "";
    /// <summary>Empty selects the current Windows default endpoint.</summary>
    public string AudioDeviceId { get; init; } = "";
    public AudioVisualMode AudioMode { get; init; } = AudioVisualMode.Spectrum;
    public double Sensitivity { get; init; } = 1.0;
    public bool AudioAutoGain { get; init; } = true;
    public bool AudioAutomaticNoiseGate { get; init; } = true;
    public AudioResponse AudioResponse { get; init; } = AudioResponse.Balanced;
    public double AudioNoiseGate { get; init; } = 0.0005;
    public bool AudioFollowBrightness { get; init; } = true;
    public int BeatRestBrightness { get; init; } = 1;
    public bool BeatCycleColors { get; init; }
    public ColorTrio BeatPulseColors { get; init; } = ColorTrio.BeatDefault;
    public bool AudioUseWhite { get; init; }
    public int AudioWhiteKelvin { get; init; } = 2700;
    public bool BeatColorTransition { get; init; }
    public RgbColor BeatStartColor { get; init; } = new(0, 0, 0);
    public RgbColor BeatTargetColor { get; init; } = new(255, 0, 90);
    public LightState? BeatStartSelection { get; init; }
    public LightState? BeatTargetSelection { get; init; }

    /// <summary>Ambilight saturation factor (1 = unchanged).</summary>
    public double Saturation { get; init; } = 1.0;

    /// <summary>When true the mode uses the matching trio below instead of the built-in colors.</summary>
    public bool CustomColors { get; init; }
    public ColorTrio LevelColors { get; init; } = ColorTrio.LevelDefault;
    public ColorTrio SpectrumColors { get; init; } = ColorTrio.SpectrumDefault;
    public ColorTrio BeatColors { get; init; } = ColorTrio.BeatDefault;
}

/// <summary>A named, saved Ambilight/music configuration.</summary>
public sealed record SyncProfile(string Name, SyncSettings Settings);

/// <summary>
/// Runs Ambilight or the audio visualizer over music-mode channels. Only one session at a time;
/// the lamps' previous state is restored when it stops.
/// </summary>
public sealed class SyncService
{
    private readonly IDeviceRegistry _registry;
    private readonly ConfigurationContext _config;
    private readonly IScreenCaptureSource _capture;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _run;
    private SyncSettings? _liveSettings;

    public SyncService(IDeviceRegistry registry, ConfigurationContext config, IScreenCaptureSource capture, ILogger<SyncService>? logger = null)
    {
        _registry = registry;
        _config = config;
        _capture = capture;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public bool IsRunning => _run is { IsCompleted: false };

    /// <summary>Raised on start, stop and failure with a short German status text and whether a session is running.</summary>
    public event Action<string, bool>? StatusChanged;
    public event Action<double>? AudioLevelChanged;

    /// <summary>Updates parameters that can be changed without reconnecting the current session.</summary>
    public void UpdateLiveSettings(SyncSettings settings) => Volatile.Write(ref _liveSettings, settings);

    public async Task StartAsync(SyncSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            var ids = settings.DeviceId.Length == 0 ? _registry.Devices.Select(d => d.Id).ToList() : [settings.DeviceId];
            var devices = _registry.Resolve(new DeviceTarget { DeviceIds = ids }).Where(d => d is IMusicCapable).ToList();
            if (devices.Count == 0) throw new InvalidOperationException("Keine Lampe verfügbar.");

            // A running gauge would fight over the lamp.
            await _config.UpdateAsync(c =>
            {
                for (var i = 0; i < c.Gauges.Count; i++) c.Gauges[i] = c.Gauges[i] with { Enabled = false };
            }).ConfigureAwait(false);

            var saved = new List<(ILightDevice Device, LightState State)>();
            var channels = new List<MusicChannel>();
            try
            {
                foreach (var d in devices)
                {
                    saved.Add((d, (await d.GetStateAsync(ct).ConfigureAwait(false)).ToLightState()));
                    await d.SetPowerAsync(true, null, ct).ConfigureAwait(false);
                    await d.SetBrightnessAsync(Math.Clamp(settings.Brightness, 1, 100), null, ct).ConfigureAwait(false);
                    channels.Add(await ((IMusicCapable)d).OpenMusicAsync(ct).ConfigureAwait(false));
                }
            }
            catch
            {
                await CleanupAsync(channels, saved).ConfigureAwait(false);
                throw;
            }

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            UpdateLiveSettings(settings);
            _run = Task.Run(() => RunAsync(settings, channels, saved, token));
            StatusChanged?.Invoke(settings.Kind == SyncKind.Ambilight ? "Ambilight läuft" : "Musik-Modus läuft", true);
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task StopCoreAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        try { if (_run is not null) await _run.ConfigureAwait(false); }
        catch (Exception) { }
        _cts.Dispose();
        _cts = null;
        _run = null;
    }

    private async Task RunAsync(SyncSettings s, List<MusicChannel> channels, List<(ILightDevice Device, LightState State)> saved, CancellationToken ct)
    {
        string? error = null;
        try
        {
            if (s.Kind == SyncKind.Ambilight)
            {
                AmbilightSettings CurrentAmbilightSettings()
                {
                    var live = Volatile.Read(ref _liveSettings) ?? s;
                    return new AmbilightSettings
                    {
                        TargetFps = s.Gaming ? 30 : s.Fps,
                        Smoothing = s.Gaming ? 0.1 : live.Smoothing,
                        MinChange = 4,
                        SampleStep = 2,
                        Saturation = live.Saturation,
                        MinSaturationOverride = live.MinSaturation,
                        Monitor = s.Monitor,
                        FollowBrightness = live.FollowBrightness,
                        MinBrightness = live.MinBrightness,
                        MaxBrightness = live.Brightness,
                        DarkThreshold = live.DarkThreshold,
                        Dark = live.Dark,
                    };
                }
                await new AmbilightEngine(_capture).RunAsync(CurrentAmbilightSettings(), BuildZones(s, channels), ct, CurrentAmbilightSettings).ConfigureAwait(false);
            }
            else
            {
                await using IAudioSource source = s.AudioSource == AudioSourceKind.Application ? new ProcessLoopbackSource(s.AudioApp) : new NAudioSource(s.AudioSource, s.AudioDeviceId);
                AudioVisualizerSettings CurrentAudioSettings()
                {
                    var live = Volatile.Read(ref _liveSettings) ?? s;
                    return new AudioVisualizerSettings
                    {
                        Mode = s.AudioMode,
                        Sensitivity = live.Sensitivity,
                        AutoGain = live.AudioAutoGain,
                        Response = live.AudioResponse,
                        NoiseGate = live.AudioAutomaticNoiseGate
                            ? (s.AudioSource == AudioSourceKind.Microphone ? 0.0005 : 0.00001)
                            : live.AudioNoiseGate,
                        FollowBrightness = live.AudioFollowBrightness,
                        MaxBrightness = live.Brightness,
                        BeatRestBrightness = live.BeatRestBrightness,
                        BeatCycleColors = live.BeatCycleColors,
                        BeatColors = live.BeatPulseColors,
                        UseWhite = live.AudioUseWhite,
                        WhiteKelvin = live.AudioWhiteKelvin,
                        BeatColorTransition = live.BeatColorTransition,
                        BeatStartColor = live.BeatStartColor,
                        BeatTargetColor = live.BeatTargetColor,
                        BeatStartSelection = live.BeatStartSelection,
                        BeatTargetSelection = live.BeatTargetSelection,
                        Colors = !live.CustomColors ? null : s.AudioMode switch
                        {
                            AudioVisualMode.Level => live.LevelColors,
                            AudioVisualMode.Beat => live.BeatColors,
                            _ => live.SpectrumColors,
                        },
                    };
                }
                var visualizer = new AudioVisualizer(source);
                visualizer.InputLevelChanged += level => AudioLevelChanged?.Invoke(level);
                await visualizer.RunAsync(CurrentAudioSettings(), channels, ct, CurrentAudioSettings).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Sync session failed");
            error = ex.Message;
        }
        finally
        {
            if (s.Kind == SyncKind.Audio) AudioLevelChanged?.Invoke(0);
            await CleanupAsync(channels, saved).ConfigureAwait(false);
            StatusChanged?.Invoke(error is null ? "Gestoppt" : $"Fehler: {error}", false);
        }
    }

    private static List<AmbilightZone> BuildZones(SyncSettings s, List<MusicChannel> channels)
    {
        if (s.Area != AmbilightArea.Zones)
        {
            var region = s.Area switch
            {
                AmbilightArea.Top => ScreenRegion.Top,
                AmbilightArea.Bottom => ScreenRegion.Bottom,
                AmbilightArea.Left => ScreenRegion.Left,
                AmbilightArea.Right => ScreenRegion.Right,
                _ => ScreenRegion.Full,
            };
            return channels.Select(c => new AmbilightZone(region, c, s.Area == AmbilightArea.Custom ? s.CustomRect : null, s.ColorMode, s.MinSaturation)).ToList();
        }
        ScreenRegion[] order = [ScreenRegion.Left, ScreenRegion.Right, ScreenRegion.Top, ScreenRegion.Bottom];
        return channels.Select((c, i) => new AmbilightZone(i < order.Length ? order[i] : ScreenRegion.Full, c, null, s.ColorMode, s.MinSaturation)).ToList();
    }

    private async Task CleanupAsync(List<MusicChannel> channels, List<(ILightDevice Device, LightState State)> saved)
    {
        foreach (var c in channels) await c.DisposeAsync().ConfigureAwait(false);
        foreach (var (device, state) in saved)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await device.ApplyAsync(state, TimeSpan.FromMilliseconds(400), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Restore after sync failed"); }
        }
    }
}
