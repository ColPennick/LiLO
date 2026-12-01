using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Presets;

namespace LiLO.App.ViewModels;

public sealed class GroupViewModel : LightControlViewModel
{
    private readonly IDeviceRegistry _registry;

    public GroupViewModel(DeviceGroup group, IDeviceRegistry registry, PresetService presets, IDialogService dialogs)
        : base(presets, dialogs)
    {
        Group = group;
        _registry = registry;
    }

    public DeviceGroup Group { get; }
    public string Name => Group.Name;
    public string Members => $"{Group.DeviceIds.Count} Lampe(n)";

    private DeviceTarget Target => new() { GroupIds = [Group.Id] };
    protected override string CommandSuccessStatus =>
        _registry.Resolve(Target).Any(d => d is GoveeDevice) ? "Gesendet (Govee unbestätigt)" : "Online";

    public async Task RefreshAsync()
    {
        foreach (var d in _registry.Resolve(Target))
        {
            try
            {
                ApplyState(await d.GetStateAsync());
                Status = "Online";
                return;
            }
            catch (Exception) { }
        }
        Status = "Nicht erreichbar";
    }

    protected override async Task<bool> RunAsync(Func<ILightDevice, Task> action)
    {
        var devices = _registry.Resolve(Target);
        if (devices.Count == 0) return false;
        var results = await Task.WhenAll(devices.Select(async d =>
        {
            try { await action(d); return true; }
            catch (Exception) { return false; }
        }));
        return results.All(r => r);
    }
}
