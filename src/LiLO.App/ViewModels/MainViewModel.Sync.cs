using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiLO.App.Services;
using LiLO.Core.Audio;
using LiLO.Core.Devices;
using LiLO.Core.Presets;
using LiLO.Core.Protocol;
using LiLO.Core.Sync;

namespace LiLO.App.ViewModels;

public sealed record SyncModeChoice(string Key, string Label);
public sealed record LampChoice(string Id, string Name);
public sealed record AudioSourceChoice(AudioSourceKind Kind, string Label);
public sealed record MonitorChoice(int Index, string Label);
public sealed record DarkChoice(LiLO.Core.Ambilight.DarkBehavior Mode, string Label);
public sealed record ColorModeChoice(LiLO.Core.Ambilight.ZoneColorMode Mode, string Label);
public sealed record AudioResponseChoice(AudioResponse Mode, string Label);

public sealed partial class ColorSlot : ObservableObject
{
    [ObservableProperty] private LightState _selection = LightSelection.Rgb(new RgbColor(255, 255, 255));
    [ObservableProperty] private string _label = "";
}

public sealed partial class MainViewModel
{
    private readonly SyncService _sync;

    public IReadOnlyList<SyncModeChoice> SyncModes { get; } =
    [
        new("amb-full", "Ambilight – ganzer Bildschirm"),
        new("amb-top", "Ambilight – oben"),
        new("amb-bottom", "Ambilight – unten"),
        new("amb-left", "Ambilight – links"),
        new("amb-right", "Ambilight – rechts"),
        new("amb-custom", "Ambilight – eigener Bereich (frei wählbar)"),
        new("amb-zones", "Ambilight – Zonen (Lampen: links, rechts, oben, unten)"),
        new("amb-gaming", "Ambilight – Gaming (30 FPS, minimal geglättet)"),
        new("audio-level", "Musik – Pegel (grün → gelb → rot)"),
        new("audio-spectrum", "Musik – Frequenzen (Bass rot, Mitten grün, Höhen blau)"),
        new("audio-beat", "Musik – Beat-Impulse"),
        new("audio-pulse", "Musik – Beat-Ausschlag"),
    ];

    public IReadOnlyList<AudioSourceChoice> AudioSources { get; } =
        [new(AudioSourceKind.Loopback, "Windows-Wiedergabe (Spotify, YouTube, Spiele, Discord …)"), new(AudioSourceKind.Microphone, "Mikrofon"), new(AudioSourceKind.Application, "Benutzerdefinierte Anwendung …")];

    public ObservableCollection<LiLO.Core.Audio.AudioApplication> AudioApps { get; } = new();
    public ObservableCollection<AudioDeviceChoice> AudioDevices { get; } = new();

    [ObservableProperty] private string _syncAudioApp = "";
    [ObservableProperty] private string _syncAudioDeviceId = "";
    [ObservableProperty] private double _syncAudioNoiseGate = 0.05;
    [ObservableProperty] private bool _syncAudioAutoGain = true;
    [ObservableProperty] private bool _syncAudioAutomaticNoiseGate = true;
    [ObservableProperty] private AudioResponse _syncAudioResponse = AudioResponse.Balanced;
    [ObservableProperty] private bool _syncBeatCycleColors;
    [ObservableProperty] private double _syncBeatRestBrightness = 1;
    [ObservableProperty] private bool _syncAudioUseWhite;
    [ObservableProperty] private double _syncAudioWhiteKelvin = 2700;
    [ObservableProperty] private bool _syncBeatColorTransition;
    [ObservableProperty] private LightState _syncBeatStartSelection = LightSelection.Rgb(new(0, 0, 0));
    [ObservableProperty] private LightState _syncBeatTargetSelection = LightSelection.Rgb(new(255, 0, 90));
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncBrightnessLabel))] private bool _syncAudioFollowBrightness;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncAudioSignalText))] private double _syncAudioLevel;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncAudioSignalText))] private bool _syncAudioSignalDetected;
    public IReadOnlyList<AudioResponseChoice> SyncAudioResponses { get; } =
    [
        new(AudioResponse.Calm, "Ruhig – sanfte Übergänge"),
        new(AudioResponse.Balanced, "Ausgewogen"),
        new(AudioResponse.Vivid, "Lebendig – schnelle Reaktionen"),
    ];
    public string SyncAudioSignalText => !SyncRunning ? "Starten, um die Quelle zu prüfen"
        : !SyncAudioSignalDetected ? "Kein messbares Signal – Wiedergabe und Gerät prüfen"
        : "Audiosignal erkannt";

    public bool SyncAppSelected => SyncIsAudio && SyncAudioSource == AudioSourceKind.Application;
    public bool SyncEndpointSelected => SyncAudioSource != AudioSourceKind.Application;

    partial void OnSyncAudioSourceChanged(AudioSourceKind value)
    {
        OnPropertyChanged(nameof(SyncAppSelected));
        OnPropertyChanged(nameof(SyncEndpointSelected));
        if (value == AudioSourceKind.Application) RefreshAudioApps();
        else
        {
            if (!_loadingSync) SyncAudioDeviceId = "";
            RefreshAudioDevices();
        }
    }

    [RelayCommand]
    private void RefreshAudioDevices()
    {
        var keep = SyncAudioDeviceId ?? "";
        try
        {
            var devices = NAudioSource.ListDevices(SyncAudioSource);
            AudioDevices.Clear();
            AudioDevices.Add(new("", "Windows-Standardgerät"));
            foreach (var device in devices) AudioDevices.Add(device);
            if (keep.Length > 0 && !devices.Any(d => d.Id == keep))
                AudioDevices.Add(new(keep, "Gespeichertes Gerät nicht verfügbar"));
            SyncAudioDeviceId = keep;
        }
        catch (Exception ex) { SyncStatus = $"Audiogeräte konnten nicht geladen werden: {ex.Message}"; }
    }

    [RelayCommand]
    private void RefreshAudioApps()
    {
        var keep = SyncAudioApp;
        var apps = LiLO.Core.Audio.AudioApplications.List().ToList();
        if (!string.IsNullOrEmpty(keep) && apps.All(a => !a.ProcessName.Equals(keep, StringComparison.OrdinalIgnoreCase)))
            apps.Insert(0, new(keep, $"{keep} (läuft nicht)", false));
        AudioApps.Clear();
        foreach (var a in apps) AudioApps.Add(a);
        SyncAudioApp = keep;
    }

    public ObservableCollection<LampChoice> SyncLamps { get; } = new();

    public ObservableCollection<MonitorChoice> SyncMonitors { get; } = new();

    public IReadOnlyList<ColorModeChoice> SyncColorModes { get; } =
    [
        new(LiLO.Core.Ambilight.ZoneColorMode.Average, "Durchschnittsfarbe"),
        new(LiLO.Core.Ambilight.ZoneColorMode.Dominant, "Dominante Farbe (z. B. Teamfarbe)"),
    ];

    [ObservableProperty] private int _syncMonitor;
    [ObservableProperty] private LiLO.Core.Ambilight.ZoneColorMode _syncColorMode;
    [ObservableProperty] private double _syncMinSaturation;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncBrightnessLabel))] private bool _syncFollowBrightness = true;
    [ObservableProperty] private double _syncMinBrightness = 1;
    [ObservableProperty] private double _syncDarkThreshold = 4;
    [ObservableProperty] private LiLO.Core.Ambilight.DarkBehavior _syncDark;

    public IReadOnlyList<DarkChoice> SyncDarkChoices { get; } =
    [
        new(LiLO.Core.Ambilight.DarkBehavior.Dim, "Minimal dimmen (Farbe halten)"),
        new(LiLO.Core.Ambilight.DarkBehavior.Off, "Lampe ausschalten"),
        new(LiLO.Core.Ambilight.DarkBehavior.Hold, "Letzten Zustand halten"),
    ];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncRectText))] private LiLO.Core.Ambilight.NormalizedRect _syncRect = LiLO.Core.Ambilight.NormalizedRect.Full;

    public bool SyncIsCustomArea => SyncMode == "amb-custom";
    public bool SyncCanAdjustSmoothing => SyncMode != "amb-gaming";
    public bool SyncShowSmoothing => SyncIsAmbilight && SyncCanAdjustSmoothing;
    public string SyncRectText => $"X {SyncRect.X:P0}, Y {SyncRect.Y:P0}, Breite {SyncRect.Width:P0}, Höhe {SyncRect.Height:P0}";

    [RelayCommand]
    private void RefreshMonitors()
    {
        var keep = SyncMonitor;
        SyncMonitors.Clear();
        foreach (var m in Monitors.List()) SyncMonitors.Add(new MonitorChoice(m.Index, m.Label));
        SyncMonitor = SyncMonitors.Any(m => m.Index == keep)
            ? keep
            : Monitors.Resolve(-1)?.Index ?? 0;
    }

    [RelayCommand]
    private void PickSyncZone()
    {
        if (_dialogs.PickZone(SyncMonitor, SyncRect) is { } rect) SyncRect = rect;
    }

    [ObservableProperty] private string _syncMode = "amb-full";
    [ObservableProperty] private string _syncLampId = "";
    [ObservableProperty] private AudioSourceKind _syncAudioSource = AudioSourceKind.Loopback;
    [ObservableProperty] private int _syncFps = 15;
    [ObservableProperty] private double _syncSmoothing = 50;
    [ObservableProperty] private double _syncSensitivity = 1;
    [ObservableProperty] private int _syncBrightness = 100;
    [ObservableProperty] private string _syncStatus = "Gestoppt";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncIdle))] [NotifyPropertyChangedFor(nameof(SyncToggleText))] [NotifyPropertyChangedFor(nameof(SyncAudioSignalText))] private bool _syncRunning;

    public string SyncToggleText => SyncRunning ? "Stoppen" : "Starten";

    [RelayCommand]
    private async Task ToggleSyncAsync()
    {
        if (SyncRunning) await StopSyncAsync();
        else await StartSyncAsync();
    }

    public bool SyncIdle => !SyncRunning;

    [ObservableProperty] private double _syncSaturation = 100;
    [ObservableProperty] private bool _syncCustomColors;
    public ObservableCollection<ColorSlot> SyncColors { get; } = new();
    private bool _fillingColors;

    private ColorTrio _levelColors = ColorTrio.LevelDefault, _spectrumColors = ColorTrio.SpectrumDefault, _beatColors = ColorTrio.BeatDefault, _pulseColors = ColorTrio.BeatDefault;
    private bool _loadingSync;

    public bool SyncIsAudio => SyncMode.StartsWith("audio");
    public bool SyncIsBeatPulse => SyncMode == "audio-pulse";
    public bool SyncIsBeat => SyncMode is "audio-beat" or "audio-pulse";
    public bool SyncCanUseBeatColors => !SyncAudioUseWhite;
    public bool SyncCanUsePalette => !SyncAudioUseWhite && !(SyncIsBeat && SyncBeatColorTransition);
    public bool SyncHasRegularAudioColors => SyncIsAudio && !SyncIsBeatPulse;
    public bool SyncShowAudioPalette => SyncHasRegularAudioColors && !SyncAudioUseWhite && !(SyncIsBeat && SyncBeatColorTransition);
    public bool SyncShowPulseColors => SyncIsBeatPulse && !SyncAudioUseWhite && !SyncBeatColorTransition;
    public bool SyncShowBeatColors => SyncIsBeat && !SyncAudioUseWhite;
    public bool SyncIsAmbilight => !SyncIsAudio;
    public string SyncBrightnessLabel => SyncIsBeatPulse ? "Impulshelligkeit" : (SyncIsAmbilight ? SyncFollowBrightness : SyncAudioFollowBrightness) ? "Maximale Helligkeit" : "Feste Helligkeit";
    public bool SyncShowManualGain => !SyncAudioAutoGain;
    public bool SyncCanEditColorCount => SyncMode != "audio-spectrum";
    public bool SyncCanAddColor => SyncCanUsePalette && SyncCanEditColorCount && SyncColors.Count < ColorTrio.MaxColors;

    private string ColorLabel(int index, int count) => SyncMode switch
    {
        "audio-spectrum" => index switch { 0 => "Bass", 1 => "Mitten", _ => "Höhen" },
        "audio-level" => index == 0 ? "Leise" : index == count - 1 ? "Laut" : count == 3 ? "Mittel" : $"Stufe {index + 1}",
        _ => $"Farbe {index + 1}",
    };

    private void RefreshColorSlots()
    {
        for (var i = 0; i < SyncColors.Count; i++) SyncColors[i].Label = ColorLabel(i, SyncColors.Count);
        OnPropertyChanged(nameof(SyncCanEditColorCount));
        OnPropertyChanged(nameof(SyncCanAddColor));
    }

    private void FillColors(IReadOnlyList<LightState> colors)
    {
        _fillingColors = true;
        try
        {
            foreach (var s in SyncColors) s.PropertyChanged -= OnColorSlotChanged;
            SyncColors.Clear();
            foreach (var c in colors)
            {
                var slot = new ColorSlot { Selection = c };
                slot.PropertyChanged += OnColorSlotChanged;
                SyncColors.Add(slot);
            }
        }
        finally { _fillingColors = false; }
        RefreshColorSlots();
    }

    private void OnColorSlotChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColorSlot.Selection)) PushLiveSettings();
    }

    private void PushLiveSettings()
    {
        if (SyncRunning && !_fillingColors && !_loadingSync) _sync.UpdateLiveSettings(BuildSyncSettings());
    }

    [RelayCommand]
    private void AddSyncColor()
    {
        if (!SyncCanAddColor) return;
        var last = SyncColors.LastOrDefault()?.Selection ?? LightSelection.Rgb(new RgbColor(255, 255, 255));
        var next = last.Rgb is { } rgb ? LightSelection.Rgb(RgbColor.FromHsv((rgb.ToHsv().Hue + 60) % 360, 100, 100), last.Brightness ?? 100) : last;
        var slot = new ColorSlot { Selection = next };
        slot.PropertyChanged += OnColorSlotChanged;
        SyncColors.Add(slot);
        RefreshColorSlots();
        PushLiveSettings();
    }

    [RelayCommand]
    private void RemoveSyncColor(ColorSlot? slot)
    {
        if (slot is null || SyncColors.Count <= 1 || !SyncCanEditColorCount) return;
        slot.PropertyChanged -= OnColorSlotChanged;
        SyncColors.Remove(slot);
        RefreshColorSlots();
        PushLiveSettings();
    }

    public ObservableCollection<SyncProfile> SyncProfiles { get; } = new();
    [ObservableProperty] private SyncProfile? _selectedSyncProfile;

    private ColorTrio CurrentTrio => ColorTrio.FromSelections(SyncColors.Select(s => s.Selection).ToList());

    private void StoreTrio(string mode)
    {
        switch (mode)
        {
            case "audio-level": _levelColors = CurrentTrio; break;
            case "audio-spectrum": _spectrumColors = CurrentTrio; break;
            case "audio-beat": _beatColors = CurrentTrio; break;
            case "audio-pulse": _pulseColors = CurrentTrio; break;
        }
    }

    private void LoadTrio(string mode)
    {
        var t = mode switch { "audio-level" => _levelColors, "audio-beat" => _beatColors, "audio-pulse" => _pulseColors, _ => _spectrumColors };
        var choices = t.ToSelections();
        FillColors(mode == "audio-spectrum"
            ? [choices[0], choices[Math.Min(1, choices.Count - 1)], choices[Math.Min(2, choices.Count - 1)]]
            : choices);
    }

    partial void OnSyncModeChanged(string? oldValue, string newValue)
    {
        if (!_loadingSync && oldValue is not null) StoreTrio(oldValue);
        LoadTrio(newValue);
        OnPropertyChanged(nameof(SyncIsAudio));
        OnPropertyChanged(nameof(SyncIsBeatPulse));
        OnPropertyChanged(nameof(SyncIsBeat));
        OnPropertyChanged(nameof(SyncCanUsePalette));
        OnPropertyChanged(nameof(SyncCanAddColor));
        OnPropertyChanged(nameof(SyncHasRegularAudioColors));
        OnPropertyChanged(nameof(SyncShowAudioPalette));
        OnPropertyChanged(nameof(SyncShowPulseColors));
        OnPropertyChanged(nameof(SyncShowBeatColors));
        OnPropertyChanged(nameof(SyncIsAmbilight));
        OnPropertyChanged(nameof(SyncAppSelected));
        OnPropertyChanged(nameof(SyncBrightnessLabel));
        OnPropertyChanged(nameof(SyncIsCustomArea));
        OnPropertyChanged(nameof(SyncCanAdjustSmoothing));
        OnPropertyChanged(nameof(SyncShowSmoothing));
    }

    partial void OnSyncAudioUseWhiteChanged(bool value)
    {
        OnPropertyChanged(nameof(SyncCanUseBeatColors));
        OnPropertyChanged(nameof(SyncCanUsePalette));
        OnPropertyChanged(nameof(SyncCanAddColor));
        OnPropertyChanged(nameof(SyncShowAudioPalette));
        OnPropertyChanged(nameof(SyncShowPulseColors));
        OnPropertyChanged(nameof(SyncShowBeatColors));
    }

    partial void OnSyncBeatColorTransitionChanged(bool value)
    {
        OnPropertyChanged(nameof(SyncCanUsePalette));
        OnPropertyChanged(nameof(SyncCanAddColor));
        OnPropertyChanged(nameof(SyncShowAudioPalette));
        OnPropertyChanged(nameof(SyncShowPulseColors));
    }

    partial void OnSyncAudioAutoGainChanged(bool value) =>
        OnPropertyChanged(nameof(SyncShowManualGain));

    partial void OnSelectedSyncProfileChanged(SyncProfile? value)
    {
        if (value is not null) ApplySyncSettings(value.Settings);
    }

    private static string ModeKey(SyncSettings s) => s.Kind == SyncKind.Audio
        ? s.AudioMode switch { AudioVisualMode.Level => "audio-level", AudioVisualMode.Beat => "audio-beat", AudioVisualMode.BeatPulse => "audio-pulse", _ => "audio-spectrum" }
        : s.Gaming ? "amb-gaming" : "amb-" + s.Area.ToString().ToLowerInvariant();

    private void ApplySyncSettings(SyncSettings s)
    {
        _loadingSync = true;
        try
        {
            _levelColors = s.LevelColors;
            _spectrumColors = s.SpectrumColors;
            _beatColors = s.BeatColors;
            _pulseColors = s.BeatPulseColors;
            SyncLampId = s.DeviceId;
            SyncFps = s.Fps;
            SyncSmoothing = s.Smoothing * 100;
            SyncSensitivity = s.Sensitivity;
            SyncBrightness = s.Brightness;
            SyncSaturation = s.Saturation * 100;
            SyncCustomColors = s.CustomColors;
            SyncMonitor = s.Monitor >= 0 ? s.Monitor : Monitors.Resolve(-1)?.Index ?? 0;
            SyncRect = s.CustomRect.Clamped();
            SyncColorMode = s.ColorMode;
            SyncMinSaturation = s.MinSaturation * 100;
            SyncFollowBrightness = s.FollowBrightness;
            SyncMinBrightness = s.MinBrightness;
            SyncDarkThreshold = s.DarkThreshold;
            SyncDark = s.Dark;
            SyncAudioApp = s.AudioApp;
            SyncAudioSource = s.AudioSource;
            SyncAudioDeviceId = s.AudioDeviceId ?? "";
            SyncAudioNoiseGate = s.AudioNoiseGate * 100;
            SyncAudioAutoGain = s.AudioAutoGain;
            SyncAudioAutomaticNoiseGate = s.AudioAutomaticNoiseGate;
            SyncAudioResponse = s.AudioResponse;
            SyncAudioFollowBrightness = s.AudioFollowBrightness;
            SyncBeatCycleColors = s.BeatCycleColors;
            SyncBeatRestBrightness = s.BeatRestBrightness;
            SyncAudioUseWhite = s.AudioUseWhite;
            SyncAudioWhiteKelvin = s.AudioWhiteKelvin;
            SyncBeatColorTransition = s.BeatColorTransition;
            SyncBeatStartSelection = s.BeatStartSelection ?? LightSelection.Rgb(s.BeatStartColor);
            SyncBeatTargetSelection = s.BeatTargetSelection ?? LightSelection.Rgb(s.BeatTargetColor);
            if (SyncEndpointSelected) RefreshAudioDevices();
            var mode = ModeKey(s);
            if (mode == SyncMode) LoadTrio(mode); else SyncMode = mode;
        }
        finally { _loadingSync = false; }
    }

    private void LoadSyncProfiles()
    {
        SyncProfiles.Clear();
        foreach (var p in _config.Current.SyncProfiles) SyncProfiles.Add(p);
    }

    private async Task StoreSyncProfilesAsync(Action<List<SyncProfile>> change, string? select)
    {
        await _config.UpdateAsync(c => change(c.SyncProfiles));
        LoadSyncProfiles();
        SelectedSyncProfile = select is null ? null : SyncProfiles.FirstOrDefault(p => p.Name == select);
    }

    [RelayCommand]
    private async Task SaveSyncProfileAsync()
    {
        var name = _dialogs.Prompt("Ambilight-/Musik-Profil speichern", "Name des Profils (aktuelle Einstellungen)", SelectedSyncProfile?.Name ?? "")?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var profile = new SyncProfile(name, BuildSyncSettings());
        await StoreSyncProfilesAsync(l =>
        {
            var i = l.FindIndex(p => PresetService.SameName(p.Name, name));
            if (i >= 0) l[i] = profile; else l.Add(profile);
        }, name);
    }

    [RelayCommand]
    private async Task DuplicateSyncProfileAsync()
    {
        if (SelectedSyncProfile is not { } p) return;
        var name = p.Name + " (Kopie)";
        for (var n = 2; SyncProfiles.Any(x => PresetService.SameName(x.Name, name)); n++) name = $"{p.Name} (Kopie {n})";
        await StoreSyncProfilesAsync(l => l.Add(p with { Name = name }), name);
    }

    [RelayCommand]
    private async Task DeleteSyncProfileAsync()
    {
        if (SelectedSyncProfile is not { } p || !_dialogs.Confirm($"Profil '{p.Name}' löschen?")) return;
        await StoreSyncProfilesAsync(l => l.RemoveAll(x => x.Name == p.Name), null);
    }
    private void InitSync()
    {
        ApplySyncSettings(_config.Current.Settings.Sync);
        RefreshMonitors();
        LoadSyncProfiles();

        Devices.CollectionChanged += (_, _) => RefreshSyncLamps();
        PropertyChanged += (_, e) =>
        {
            if (SyncRunning && e.PropertyName is nameof(SyncBrightness) or nameof(SyncSmoothing) or nameof(SyncSaturation)
                or nameof(SyncMinSaturation) or nameof(SyncFollowBrightness) or nameof(SyncMinBrightness)
                or nameof(SyncDarkThreshold) or nameof(SyncDark) or nameof(SyncSensitivity) or nameof(SyncAudioAutoGain)
                or nameof(SyncAudioNoiseGate) or nameof(SyncAudioFollowBrightness) or nameof(SyncAudioAutomaticNoiseGate)
                or nameof(SyncAudioResponse) or nameof(SyncBeatCycleColors) or nameof(SyncBeatRestBrightness)
                or nameof(SyncAudioUseWhite) or nameof(SyncAudioWhiteKelvin) or nameof(SyncBeatColorTransition) or nameof(SyncCustomColors)
                or nameof(SyncBeatStartSelection) or nameof(SyncBeatTargetSelection))
                _sync.UpdateLiveSettings(BuildSyncSettings());
        };
        RefreshSyncLamps();
        _sync.StatusChanged += (text, running) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => {
                SyncStatus = text;
                SyncRunning = running;
                if (running) SetActive($"{text} – {SyncModeName()}");
                else if (ActiveText.StartsWith("Ambilight") || ActiveText.StartsWith("Musik")) SetActive("Manuell");
            });
        _sync.AudioLevelChanged += level =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                SyncAudioLevel = LiLO.Core.Audio.AudioAnalysis.RmsToLevel(level) * 100;
                SyncAudioSignalDetected = level > 0.0000001;
            });
    }

    private string SyncModeName() => SyncMode switch
    {
        "amb-full" => "ganzer Bildschirm",
        "amb-gaming" => "Gaming",
        "amb-top" => "oben",
        "amb-bottom" => "unten",
        "amb-left" => "links",
        "amb-right" => "rechts",
        "amb-zones" => "Zonen",
        "amb-custom" => "eigener Bereich",
        "audio-level" => "Pegel",
        "audio-beat" => "Beat",
        "audio-pulse" => "Beat-Ausschlag",
        _ => "Frequenzen",
    };

    private void RefreshSyncLamps()
    {
        var keep = SyncLampId;
        SyncLamps.Clear();
        SyncLamps.Add(new LampChoice("", "Alle kompatiblen Lampen"));
        foreach (var d in Devices.Where(d => d.Device is IMusicCapable)) SyncLamps.Add(new LampChoice(d.Id, d.Name));
        SyncLampId = SyncLamps.Any(l => l.Id == keep) ? keep : "";
    }

    private SyncSettings BuildSyncSettings()
    {
        StoreTrio(SyncMode);
        var kind = SyncMode.StartsWith("audio") ? SyncKind.Audio : SyncKind.Ambilight;
        var area = SyncMode switch
        {
            "amb-top" => AmbilightArea.Top,
            "amb-bottom" => AmbilightArea.Bottom,
            "amb-left" => AmbilightArea.Left,
            "amb-right" => AmbilightArea.Right,
            "amb-zones" => AmbilightArea.Zones,
            "amb-custom" => AmbilightArea.Custom,
            _ => AmbilightArea.Full,
        };
        return new SyncSettings
        {
            Kind = kind,
            DeviceId = SyncLampId ?? "",
            Brightness = SyncBrightness,
            Area = area,
            Gaming = SyncMode == "amb-gaming",
            Fps = SyncFps,
            Smoothing = SyncSmoothing / 100,
            AudioSource = SyncAudioSource,
            AudioApp = SyncAudioApp ?? "",
            AudioDeviceId = SyncAudioDeviceId ?? "",
            AudioMode = SyncMode switch { "audio-level" => AudioVisualMode.Level, "audio-beat" => AudioVisualMode.Beat, "audio-pulse" => AudioVisualMode.BeatPulse, _ => AudioVisualMode.Spectrum },
            Sensitivity = SyncSensitivity,
            AudioNoiseGate = SyncAudioNoiseGate / 100,
            AudioAutoGain = SyncAudioAutoGain,
            AudioAutomaticNoiseGate = SyncAudioAutomaticNoiseGate,
            AudioResponse = SyncAudioResponse,
            AudioFollowBrightness = SyncAudioFollowBrightness,
            BeatRestBrightness = (int)Math.Round(SyncBeatRestBrightness),
            BeatCycleColors = SyncBeatCycleColors,
            BeatPulseColors = _pulseColors,
            AudioUseWhite = SyncAudioUseWhite,
            AudioWhiteKelvin = (int)Math.Round(SyncAudioWhiteKelvin),
            BeatColorTransition = SyncBeatColorTransition,
            BeatStartColor = LightSelection.Preview(SyncBeatStartSelection),
            BeatTargetColor = LightSelection.Preview(SyncBeatTargetSelection),
            BeatStartSelection = SyncBeatStartSelection,
            BeatTargetSelection = SyncBeatTargetSelection,
            Saturation = SyncSaturation / 100,
            Monitor = SyncMonitor,
            CustomRect = SyncRect,
            ColorMode = SyncColorMode,
            MinSaturation = SyncMinSaturation / 100,
            FollowBrightness = SyncFollowBrightness,
            MinBrightness = (int)Math.Round(SyncMinBrightness),
            DarkThreshold = SyncDarkThreshold,
            Dark = SyncDark,
            CustomColors = SyncCustomColors,
            LevelColors = _levelColors,
            SpectrumColors = _spectrumColors,
            BeatColors = _beatColors,
        };
    }

    [RelayCommand]
    private async Task StartSyncAsync()
    {
        try
        {
            if (SyncMode.StartsWith("audio") && SyncAudioSource == AudioSourceKind.Application && string.IsNullOrEmpty(SyncAudioApp))
            {
                SyncStatus = "Bitte zuerst eine Anwendung auswählen.";
                return;
            }
            SyncStatus = "Starte …";
            var settings = BuildSyncSettings();
            await _config.UpdateAsync(c => c.Settings = c.Settings with { Sync = settings });
            var label = settings.Kind == SyncKind.Ambilight ? "Ambilight" : "Musik-Modus";
            _layers.RemoveAll(l => l.Kind == LayerKind.Sync);
            await PushLayerAsync(new LightLayer(LayerKind.Sync, label,
                async () =>
                {
                    await _sync.StartAsync(settings);
                    SetActive(label);
                    RefreshRules();
                },
                () => _sync.StopAsync()));
        }
        catch (Exception ex)
        {
            SyncStatus = $"Start fehlgeschlagen: {ex.Message}";
            SyncRunning = false;
        }
    }

    [RelayCommand]
    private async Task StopSyncAsync()
    {
        var settings = BuildSyncSettings();
        if (TopLayer(LayerKind.Sync) is { } layer) await PopLayerAsync(layer);
        else await _sync.StopAsync();
        _layers.RemoveAll(l => l.Kind == LayerKind.Sync);
        await _config.UpdateAsync(c => c.Settings = c.Settings with { Sync = settings });
        await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
        if (_layers.Count == 0) SetActive("Manuell");
    }
}
