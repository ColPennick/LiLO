using Yeelight.Core.Devices;

namespace Yeelight.App.ViewModels;

public sealed class DeviceViewModel : LightControlViewModel, IDisposable
{
    private readonly Action<DeviceState> _onState;

    public DeviceViewModel(ILightDevice device)
    {
        Device = device;
        _onState = s => App.Current.Dispatcher.Invoke(() => ApplyState(s));
        device.StateChanged += _onState;
    }

    public ILightDevice Device { get; }
    public string Id => Device.Info.Id;
    public string Name => Device.Info.Name;
    public string Host => Device.Info.Host;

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
