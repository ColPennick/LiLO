using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Discovery;
using LiLO.Core.Effects;
using LiLO.Core.Persistence;
using LiLO.Core.Presets;
using LiLO.Core.Protocol;
using LiLO.Core.Scenes;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;
using LiLO.Core.Gauges;
using LiLO.App.Views;

namespace LiLO.App.ViewModels;

public sealed record ThemeChoice(string Key, string Display);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDeviceRegistry _registry;
    private readonly IDeviceDiscovery _discovery;
    private readonly GoveeLanClient _govee;
    private readonly WindowsLampArrayService _lampArrays;
    private readonly ISceneService _scenes;
    private readonly IDialogService _dialogs;
    private readonly AnimationService _animations;
    private readonly ConfigurationContext _config;

    public MainViewModel(IDeviceRegistry registry, IDeviceDiscovery discovery, ISceneService scenes, IDialogService dialogs,
        PresetService presets, AnimationService animations, ConfigurationContext config, LiLO.Core.Sync.SyncService sync,
        GoveeLanClient govee, WindowsLampArrayService lampArrays)
    {
        _registry = registry;
        _discovery = discovery;
        _govee = govee;
        _lampArrays = lampArrays;
        _scenes = scenes;
        _dialogs = dialogs;
        _presets = presets;
        _animations = animations;
        _config = config;
        _theme = config.Current.Settings.Theme;
        _sync = sync;
        InitSync();
        InitSettings();
        LiLO.Core.Activity.ActivityHub.Occurred += e =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnActivity(e));
        LightControlViewModel.Activity += (text, color) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => SetActive(text, color));
    }

    [ObservableProperty] private string _activeText = "Manuell";
    private readonly Queue<DateTimeOffset> _externalHits = new();
    private bool _externalSeen;

    private void OnActivity(LiLO.Core.Activity.ActivityEntry e)
    {
        if (e.Kind == LiLO.Core.Activity.ActivityKind.External)
        {
            // A single hit can be a false positive; two within two minutes indicate another client.
            _externalHits.Enqueue(e.At);
            while (_externalHits.Count > 0 && e.At - _externalHits.Peek() > TimeSpan.FromMinutes(2)) _externalHits.Dequeue();
            if (_externalHits.Count >= 2) _externalSeen = true;
        }
        else
            SetActive($"{e.Text} (automatisch)", e.Color);
    }
    [ObservableProperty] private System.Windows.Media.Brush? _activeBrush;
    [ObservableProperty] private bool _animationRunning;

    private void SetActive(string text, RgbColor? color = null)
    {
        ActiveText = text;
        ActiveBrush = color is { } c ? Swatches.Solid(c) : null;
        AnimationRunning = text.StartsWith("Animation „", StringComparison.Ordinal);
    }

    private readonly PresetService _presets;

    public ObservableCollection<ColorFlow> Animations => _animations.Items;
    public IReadOnlyList<ThemeChoice> Themes { get; } =
        [new("System", "System"), new("Light", "Hell"), new("Dark", "Dunkel")];

    [ObservableProperty] private string _theme;

    [ObservableProperty] private bool _autostart = AutostartService.IsEnabled();

    partial void OnAutostartChanged(bool value)
    {
        try { AutostartService.Set(value); }
        catch (Exception ex) { StatusText = $"Autostart nicht änderbar: {ex.Message}"; }
    }

    partial void OnThemeChanged(string value)
    {
        ThemeService.Apply(value);
        _ = _config.UpdateAsync(c => c.Settings = c.Settings with { Theme = value });
    }

    public ObservableCollection<RuleRow> TriggerRows { get; } = new();
    public ObservableCollection<RuleRow> ScheduleRows { get; } = new();
    public ObservableCollection<RuleRow> GaugeRows { get; } = new();

    [RelayCommand]
    private async Task NewGaugeAsync()
    {
        if (_dialogs.EditGauge(_registry.Devices, null) is not { } g) return;
        await _config.UpdateAsync(c => Upsert(c.Gauges, g, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task EditGaugeAsync(RuleRow row)
    {
        if (_dialogs.EditGauge(_registry.Devices, (GaugeRule)row.Source) is not { } g) return;
        await _config.UpdateAsync(c => Upsert(c.Gauges, g, x => x.Id));
        RefreshRules();
    }

    // Only one gauge runs at a time, so enabling one disables the others.
    [RelayCommand]
    private async Task ToggleGaugeAsync(RuleRow row)
    {
        var g = (GaugeRule)row.Source;
        var enable = !g.Enabled;
        await _config.UpdateAsync(c =>
        {
            for (var i = 0; i < c.Gauges.Count; i++)
                c.Gauges[i] = c.Gauges[i] with { Enabled = enable && c.Gauges[i].Id == g.Id };
        });
        RefreshRules();
    }

    [RelayCommand]
    private async Task DeleteGaugeAsync(RuleRow row)
    {
        var g = (GaugeRule)row.Source;
        if (!_dialogs.Confirm($"Live-Anzeige '{g.Name}' löschen?")) return;
        await _config.UpdateAsync(c => c.Gauges.RemoveAll(x => x.Id == g.Id));
        RefreshRules();
    }

    private RuleEditorContext EditorContext() =>
        new(_registry.Devices, _scenes.Scenes, _animations.Items.ToList());

    private void RefreshRules()
    {
        TriggerRows.Clear();
        foreach (var r in _config.Current.TriggerRules) TriggerRows.Add(RuleDescriber.Describe(r, _scenes.Scenes));
        ScheduleRows.Clear();
        GaugeRows.Clear();
        foreach (var g in _config.Current.Gauges) GaugeRows.Add(RuleDescriber.Describe(g));
        foreach (var r in _config.Current.ScheduleRules.OrderBy(r => r.Time)) ScheduleRows.Add(RuleDescriber.Describe(r, _scenes.Scenes));
    }

    private static void Upsert<T>(List<T> list, T item, Func<T, string> id)
    {
        var i = list.FindIndex(x => id(x) == id(item));
        if (i >= 0) list[i] = item; else list.Add(item);
    }

    [RelayCommand]
    private async Task NewTriggerAsync()
    {
        if (_dialogs.EditTrigger(EditorContext(), null) is not { } r) return;
        await _config.UpdateAsync(c => Upsert(c.TriggerRules, r, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task EditTriggerAsync(RuleRow row)
    {
        if (_dialogs.EditTrigger(EditorContext(), (TriggerRule)row.Source) is not { } r) return;
        await _config.UpdateAsync(c => Upsert(c.TriggerRules, r, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task ToggleTriggerAsync(RuleRow row)
    {
        var r = (TriggerRule)row.Source;
        await _config.UpdateAsync(c => Upsert(c.TriggerRules, r with { Enabled = !r.Enabled }, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task DeleteTriggerAsync(RuleRow row)
    {
        var r = (TriggerRule)row.Source;
        if (!_dialogs.Confirm($"Trigger '{r.Name}' löschen?")) return;
        await _config.UpdateAsync(c => c.TriggerRules.RemoveAll(x => x.Id == r.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task NewScheduleAsync()
    {
        if (_dialogs.EditSchedule(EditorContext(), null) is not { } r) return;
        await _config.UpdateAsync(c => Upsert(c.ScheduleRules, r, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task EditScheduleAsync(RuleRow row)
    {
        if (_dialogs.EditSchedule(EditorContext(), (ScheduleRule)row.Source) is not { } r) return;
        await _config.UpdateAsync(c => Upsert(c.ScheduleRules, r, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task ToggleScheduleAsync(RuleRow row)
    {
        var r = (ScheduleRule)row.Source;
        await _config.UpdateAsync(c => Upsert(c.ScheduleRules, r with { Enabled = !r.Enabled }, x => x.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task DeleteScheduleAsync(RuleRow row)
    {
        var r = (ScheduleRule)row.Source;
        if (!_dialogs.Confirm($"Zeitplan '{r.Name}' löschen?")) return;
        await _config.UpdateAsync(c => c.ScheduleRules.RemoveAll(x => x.Id == r.Id));
        RefreshRules();
    }

    [RelayCommand]
    private async Task NewAnimationAsync()
    {
        if (_dialogs.EditFlow(null) is { } flow) await SaveAnimationAsync(flow);
    }

    [RelayCommand]
    private async Task EditAnimationAsync(ColorFlow flow)
    {
        if (_dialogs.EditFlow(flow) is not { } edited) return;
        // Built-in animations are copied under their (possibly changed) name instead of being overwritten.
        if (flow.IsBuiltIn && edited.Name == flow.Name) edited = edited with { Name = flow.Name + " (Kopie)" };
        else if (!flow.IsBuiltIn && edited.Name != flow.Name) await _animations.DeleteAsync(flow);
        await SaveAnimationAsync(edited);
    }

    private async Task SaveAnimationAsync(ColorFlow flow)
    {
        await _animations.SaveAsync(flow);
        StatusText = $"Animation '{flow.Name}' gespeichert.";
    }

    [RelayCommand]
    private async Task DeleteAnimationAsync(ColorFlow flow)
    {
        if (!flow.IsBuiltIn && _dialogs.Confirm($"Animation '{flow.Name}' löschen?")) await _animations.DeleteAsync(flow);
    }

    [ObservableProperty] private double _animationSpeed = 1;
    [ObservableProperty] private double _animationSpeedSlider = 1;
    private bool _syncingSpeed;

    partial void OnAnimationSpeedChanged(double value)
    {
        if (_syncingSpeed) return;
        _syncingSpeed = true;
        AnimationSpeedSlider = Math.Clamp(value, 0.1, 5);
        _syncingSpeed = false;
    }

    partial void OnAnimationSpeedSliderChanged(double value)
    {
        if (_syncingSpeed) return;
        _syncingSpeed = true;
        AnimationSpeed = Math.Round(value, 2);
        _syncingSpeed = false;
    }

    [RelayCommand]
    private async Task StartAnimationAsync(ColorFlow flow)
    {
        try
        {
            var speed = Math.Clamp(AnimationSpeed <= 0 ? 1 : AnimationSpeed, 0.05, 50);
            var playing = flow with { Speed = flow.Speed * speed };
            // Only one animation at a time: older animation layers are dropped, the lamp-side flow is replaced by the new one.
            _layers.RemoveAll(l => l.Kind == LayerKind.Animation);
            var layer = new LightLayer(LayerKind.Animation, flow.Name,
                async () =>
                {
                    await _animations.StartAsync(playing, AllDevices());
                    SetActive($"Animation „{flow.Name}“");
                },
                () => _animations.StopAsync(AllDevices()));
            await PushLayerAsync(layer);
            StatusText = $"Animation '{flow.Name}' läuft (Tempo {speed:0.##}×).";
        }
        catch (Exception ex) { StatusText = $"Animation fehlgeschlagen: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task StopAnimationAsync()
    {
        try
        {
            if (TopLayer(LayerKind.Animation) is { } layer) await PopLayerAsync(layer);
            else await _animations.StopAsync(AllDevices());
            _layers.RemoveAll(l => l.Kind == LayerKind.Animation);
            await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
            StatusText = "Animation gestoppt.";
            if (_layers.Count == 0) SetActive("Manuell");
        }
        catch (Exception ex) { StatusText = $"Stoppen fehlgeschlagen: {ex.Message}"; }
    }

    private List<ILightDevice> AllDevices() =>
        _registry.Devices.Select(i => _registry.GetDevice(i.Id)).OfType<ILightDevice>().ToList();

    public ObservableCollection<DeviceViewModel> Devices { get; } = new();
    public ObservableCollection<GroupViewModel> Groups { get; } = new();
    public ObservableCollection<Scene> Scenes { get; } = new();
    public bool HasScenes => Scenes.Count > 0;

    [ObservableProperty] private string _manualHost = "";
    [ObservableProperty] private string _statusText = "";

    public async Task InitializeAsync()
    {
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        // Reuse view models whose live device is unchanged so event subscriptions do not leak.
        var existing = Devices.ToDictionary(d => d.Id);
        var fresh = new List<DeviceViewModel>();
        var added = new List<DeviceViewModel>();
        foreach (var info in _registry.Devices)
        {
            var device = _registry.GetDevice(info.Id);
            if (device is null) continue;
            if (existing.TryGetValue(info.Id, out var vm) && ReferenceEquals(vm.Device, device))
                existing.Remove(info.Id);
            else
            {
                vm = new DeviceViewModel(device, _presets, _dialogs);
                added.Add(vm);
            }
            fresh.Add(vm);
        }
        foreach (var stale in existing.Values) stale.Dispose();

        Devices.Clear();
        foreach (var d in fresh) Devices.Add(d);

        Groups.Clear();
        foreach (var g in _registry.Groups) Groups.Add(new GroupViewModel(g, _registry, _presets, _dialogs));

        Scenes.Clear();
        foreach (var s in _scenes.Scenes) Scenes.Add(s);
        OnPropertyChanged(nameof(HasScenes));
        RefreshRules();

        await Task.WhenAll(added.Select(d => d.RefreshAsync()).Concat(Groups.Select(g => g.RefreshAsync())));
    }

    [RelayCommand]
    private async Task DiscoverAsync()
    {
        StatusText = "Suche läuft …";
        try
        {
            var found = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(3));
            foreach (var d in found)
            {
                // Keep a user-chosen name when the lamp is already known.
                var known = _registry.Devices.FirstOrDefault(x => x.Id == d.Id);
                await _registry.AddOrUpdateAsync(known is null ? d : d with { Name = known.Name });
            }
            StatusText = found.Count == 0
                ? "Keine Geräte gefunden (Multicast ggf. blockiert – manuell hinzufügen)."
                : $"{found.Count} Gerät(e) gefunden.";
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"Suche fehlgeschlagen: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task AddManualAsync()
    {
        var host = ManualHost.Trim();
        if (host.Length == 0) return;
        await _registry.AddOrUpdateAsync(new DeviceInfo { Id = $"manual-{host}", Name = $"Yeelight {host}", Host = host });
        ManualHost = "";
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task DiscoverGoveeAsync()
    {
        var host = ManualHost.Trim();
        System.Net.IPAddress? address = null;
        if (host.Length > 0 && (!System.Net.IPAddress.TryParse(host, out address) ||
                                address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
        {
            StatusText = "Für die Govee-Suche eine IPv4-Adresse eingeben oder das Feld leer lassen.";
            return;
        }
        StatusText = "Govee-LAN-Suche läuft …";
        try
        {
            var found = await _govee.DiscoverAsync(TimeSpan.FromSeconds(4), address);
            foreach (var device in found)
            {
                var known = _registry.Devices.FirstOrDefault(x => x.Id == device.Id);
                await _registry.AddOrUpdateAsync(known is null ? device : device with { Name = known.Name });
            }
            StatusText = found.Count == 0
                ? "Keine Govee-LAN-Antwort. LAN-Steuerung, Netzwerk und Firewall prüfen."
                : $"{found.Count} Govee-LAN-Gerät(e) gefunden; Funktionen geräteabhängig.";
            await ReloadAsync();
        }
        catch (Exception ex) { StatusText = $"Govee-LAN-Suche fehlgeschlagen: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task RenameDeviceAsync(DeviceViewModel vm)
    {
        var name = _dialogs.Prompt("Lampe umbenennen", "Neuer Name", vm.Name);
        if (name is null) return;
        await _registry.AddOrUpdateAsync(vm.Device.Info with { Name = name });
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task RemoveDeviceAsync(DeviceViewModel vm)
    {
        if (!_dialogs.Confirm($"'{vm.Name}' aus der Liste entfernen?")) return;
        await _registry.RemoveAsync(vm.Id);
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        if (_registry.Devices.Count == 0) { StatusText = "Zuerst Lampen hinzufügen."; return; }
        if (_dialogs.EditGroup(_registry.Devices, null) is not { } r) return;
        await _registry.SaveGroupAsync(new DeviceGroup { Id = Guid.NewGuid().ToString("N"), Name = r.Name, DeviceIds = r.DeviceIds });
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task EditGroupAsync(GroupViewModel vm)
    {
        if (_dialogs.EditGroup(_registry.Devices, vm.Group) is not { } r) return;
        await _registry.SaveGroupAsync(vm.Group with { Name = r.Name, DeviceIds = r.DeviceIds });
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task DeleteGroupAsync(GroupViewModel vm)
    {
        if (!_dialogs.Confirm($"Gruppe '{vm.Name}' löschen?")) return;
        await _registry.RemoveGroupAsync(vm.Group.Id);
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task SaveSceneAsync()
    {
        if (Devices.Count == 0) { StatusText = "Keine Lampen vorhanden."; return; }
        var name = _dialogs.Prompt("Szene speichern", "Name der Szene (aktueller Zustand aller Lampen)");
        if (name is null) return;
        try
        {
            await _scenes.CaptureAsync(name, Devices.Select(d => d.Id));
            StatusText = $"Szene '{name}' gespeichert.";
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"Szene konnte nicht gespeichert werden: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ApplySceneAsync(Scene scene)
    {
        await _scenes.ApplyAsync(scene.Id, TimeSpan.FromMilliseconds(500));
        SetActive($"Szene „{scene.Name}“");
        await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
    }

    [RelayCommand]
    private async Task DeleteSceneAsync(Scene scene)
    {
        if (!_dialogs.Confirm($"Szene '{scene.Name}' löschen?")) return;
        await _scenes.DeleteAsync(scene.Id);
        await ReloadAsync();
    }

    [RelayCommand]
    private Task AllOnAsync() => SetAllAsync(true);

    [RelayCommand]
    private Task AllOffAsync() => SetAllAsync(false);

    private async Task SetAllAsync(bool on)
    {
        await Task.WhenAll(_registry.Devices.Select(i => _registry.GetDevice(i.Id)).OfType<ILightDevice>().Select(async d =>
        {
            try { await d.SetPowerAsync(on, TimeSpan.FromMilliseconds(300)); }
            catch (Exception) { }
        }));
        await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
    }
}

