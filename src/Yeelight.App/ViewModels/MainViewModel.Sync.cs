using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yeelight.Core.Audio;
using Yeelight.Core.Sync;

namespace Yeelight.App.ViewModels;

public sealed record SyncModeChoice(string Key, string Label);
public sealed record LampChoice(string Id, string Name);
public sealed record AudioSourceChoice(AudioSourceKind Kind, string Label);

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
        new("amb-zones", "Ambilight – Zonen (Lampen: links, rechts, oben, unten)"),
        new("amb-gaming", "Ambilight – Gaming (30 FPS, minimal geglättet)"),
        new("audio-level", "Musik – Pegel (grün → gelb → rot)"),
        new("audio-spectrum", "Musik – Frequenzen (Bass rot, Mitten grün, Höhen blau)"),
        new("audio-beat", "Musik – Beat-Impulse"),
    ];

    public IReadOnlyList<AudioSourceChoice> AudioSources { get; } =
        [new(AudioSourceKind.Loopback, "Windows-Wiedergabe (Spotify, YouTube, Spiele, Discord …)"), new(AudioSourceKind.Microphone, "Mikrofon"), new(AudioSourceKind.Application, "Benutzerdefinierte Anwendung …")];

    public ObservableCollection<Yeelight.Core.Audio.AudioApplication> AudioApps { get; } = new();

    [ObservableProperty] private string _syncAudioApp = "";

    public bool SyncAppSelected => SyncAudioSource == AudioSourceKind.Application;

    partial void OnSyncAudioSourceChanged(AudioSourceKind value)
    {
        OnPropertyChanged(nameof(SyncAppSelected));
        if (value == AudioSourceKind.Application) RefreshAudioApps();
    }

    [RelayCommand]
    private void RefreshAudioApps()
    {
        var keep = SyncAudioApp;
        var apps = Yeelight.Core.Audio.AudioApplications.List().ToList();
        if (!string.IsNullOrEmpty(keep) && apps.All(a => !a.ProcessName.Equals(keep, StringComparison.OrdinalIgnoreCase)))
            apps.Insert(0, new(keep, $"{keep} (läuft nicht)", false));
        AudioApps.Clear();
        foreach (var a in apps) AudioApps.Add(a);
        SyncAudioApp = keep;
    }

    public ObservableCollection<LampChoice> SyncLamps { get; } = new();

    [ObservableProperty] private string _syncMode = "amb-full";
    [ObservableProperty] private string _syncLampId = "";
    [ObservableProperty] private AudioSourceKind _syncAudioSource = AudioSourceKind.Loopback;
    [ObservableProperty] private int _syncFps = 15;
    [ObservableProperty] private double _syncSmoothing = 50;
    [ObservableProperty] private double _syncSensitivity = 1;
    [ObservableProperty] private int _syncBrightness = 100;
    [ObservableProperty] private string _syncStatus = "Gestoppt";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SyncIdle))] private bool _syncRunning;

    public bool SyncIdle => !SyncRunning;

    private void InitSync()
    {
        var s = _config.Current.Settings.Sync;
        SyncLampId = s.DeviceId;
        SyncFps = s.Fps;
        SyncSmoothing = s.Smoothing * 100;
        SyncSensitivity = s.Sensitivity;
        SyncBrightness = s.Brightness;
        SyncAudioApp = s.AudioApp;
        SyncAudioSource = s.AudioSource;
        SyncMode = s.Kind == SyncKind.Audio
            ? s.AudioMode switch { AudioVisualMode.Level => "audio-level", AudioVisualMode.Beat => "audio-beat", _ => "audio-spectrum" }
            : s.Gaming ? "amb-gaming" : "amb-" + s.Area.ToString().ToLowerInvariant();

        Devices.CollectionChanged += (_, _) => RefreshSyncLamps();
        RefreshSyncLamps();
        _sync.StatusChanged += (text, running) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { SyncStatus = text; SyncRunning = running; });
    }

    private void RefreshSyncLamps()
    {
        var keep = SyncLampId;
        SyncLamps.Clear();
        SyncLamps.Add(new LampChoice("", "Alle Lampen"));
        foreach (var d in Devices) SyncLamps.Add(new LampChoice(d.Id, d.Name));
        SyncLampId = SyncLamps.Any(l => l.Id == keep) ? keep : "";
    }

    private SyncSettings BuildSyncSettings()
    {
        var kind = SyncMode.StartsWith("audio") ? SyncKind.Audio : SyncKind.Ambilight;
        var area = SyncMode switch
        {
            "amb-top" => AmbilightArea.Top,
            "amb-bottom" => AmbilightArea.Bottom,
            "amb-left" => AmbilightArea.Left,
            "amb-right" => AmbilightArea.Right,
            "amb-zones" => AmbilightArea.Zones,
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
            AudioMode = SyncMode switch { "audio-level" => AudioVisualMode.Level, "audio-beat" => AudioVisualMode.Beat, _ => AudioVisualMode.Spectrum },
            Sensitivity = SyncSensitivity,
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
            await _sync.StartAsync(settings);
            RefreshRules();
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
        await _sync.StopAsync();
        await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
    }
}
