using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Presets;

namespace LiLO.App.ViewModels;

public sealed class DeviceViewModel : LightControlViewModel, IDisposable
{
    private readonly Action<DeviceState> _onState;

    public DeviceViewModel(ILightDevice device, PresetService presets, IDialogService dialogs) : base(presets, dialogs)
    {
        Device = device;
        _onState = s => App.Current.Dispatcher.Invoke(() => ApplyState(s));
        device.StateChanged += _onState;
    }

    public ILightDevice Device { get; }
    public string Id => Device.Info.Id;
    public string Name => Device.Info.Name;
    public string Host => Device.Info.Manufacturer == "Windows Dynamic Lighting" ? Device.Info.Manufacturer : Device.Info.Host;
    public bool CanChangeAddress => Device.Info.Manufacturer != "Windows Dynamic Lighting";
    protected override string CommandSuccessStatus => Device is GoveeDevice ? "Gesendet (unbestätigt)" : "Online";

    public async Task RefreshAsync()
    {
        try
        {
            ApplyState(await Device.GetStateAsync());
            Status = "Online";
        }
        catch (Exception)
        {
            Status = "Nicht erreichbar";
        }
    }

    protected override async Task<bool> RunAsync(Func<ILightDevice, Task> action)
    {
        await action(Device);
        return true;
    }

    public void Dispose() => Device.StateChanged -= _onState;
}
