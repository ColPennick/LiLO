using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yeelight.App.Services;
using Yeelight.Core.Devices;
using Yeelight.Core.Discovery;
using Yeelight.Core.Scenes;

namespace Yeelight.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDeviceRegistry _registry;
    private readonly IDeviceDiscovery _discovery;
    private readonly ISceneService _scenes;
    private readonly IDialogService _dialogs;

    public MainViewModel(IDeviceRegistry registry, IDeviceDiscovery discovery, ISceneService scenes, IDialogService dialogs)
    {
        _registry = registry;
        _discovery = discovery;
        _scenes = scenes;
        _dialogs = dialogs;
    }

    public ObservableCollection<DeviceViewModel> Devices { get; } = new();
    public ObservableCollection<GroupViewModel> Groups { get; } = new();
    public ObservableCollection<Scene> Scenes { get; } = new();

    [ObservableProperty] private string _manualHost = "";
    [ObservableProperty] private string _statusText = "";

    public async Task InitializeAsync() => await ReloadAsync();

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
                vm = new DeviceViewModel(device);
                added.Add(vm);
            }
            fresh.Add(vm);
        }
        foreach (var stale in existing.Values) stale.Dispose();

        Devices.Clear();
        foreach (var d in fresh) Devices.Add(d);

        Groups.Clear();
        foreach (var g in _registry.Groups) Groups.Add(new GroupViewModel(g, _registry));

        Scenes.Clear();
        foreach (var s in _scenes.Scenes) Scenes.Add(s);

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
