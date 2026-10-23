using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yeelight.Core.Devices;
using Yeelight.Core.Discovery;

namespace Yeelight.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDeviceRegistry _registry;
    private readonly IDeviceDiscovery _discovery;

    public MainViewModel(IDeviceRegistry registry, IDeviceDiscovery discovery)
    {
        _registry = registry;
        _discovery = discovery;
    }

    public ObservableCollection<DeviceViewModel> Devices { get; } = new();

    [ObservableProperty] private string _manualHost = "";
    [ObservableProperty] private string _statusText = "";

    public async Task InitializeAsync()
    {
        Reload();
        await Task.WhenAll(Devices.ToList().Select(d => d.RefreshAsync()));
    }

    private void Reload()
    {
        Devices.Clear();
        foreach (var info in _registry.Devices)
            if (_registry.GetDevice(info.Id) is { } device) Devices.Add(new DeviceViewModel(device));
    }

    [RelayCommand]
    private async Task DiscoverAsync()
    {
        StatusText = "Suche läuft …";
        try
        {
            var found = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(3));
            foreach (var d in found) await _registry.AddOrUpdateAsync(d);
            Reload();
            StatusText = found.Count == 0
                ? "Keine Geräte gefunden (Multicast ggf. blockiert – manuell hinzufügen)."
                : $"{found.Count} Gerät(e) gefunden.";
            await Task.WhenAll(Devices.ToList().Select(d => d.RefreshAsync()));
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
        Reload();
        await Task.WhenAll(Devices.ToList().Select(d => d.RefreshAsync()));
    }
}
