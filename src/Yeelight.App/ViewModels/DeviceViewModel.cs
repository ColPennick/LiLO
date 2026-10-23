using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yeelight.Core.Devices;

namespace Yeelight.App.ViewModels;

public sealed partial class DeviceViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);
    private readonly ILightDevice _device;
    private CancellationTokenSource? _pending;
    private bool _refreshing;

    public DeviceViewModel(ILightDevice device)
    {
        _device = device;
        _device.StateChanged += s => App.Current.Dispatcher.Invoke(() => Apply(s));
    }

    public string Name => _device.Info.Name;
    public string Host => _device.Info.Host;

    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private double _brightness = 100;
    [ObservableProperty] private double _kelvin = 4000;
    [ObservableProperty] private string _status = "…";

    public async Task RefreshAsync()
    {
        try
        {
            Apply(await _device.GetStateAsync());
            Status = "Online";
        }
        catch (Exception)
        {
            Status = "Nicht erreichbar";
        }
    }

    private void Apply(DeviceState s)
    {
        _refreshing = true;
        try
        {
            IsOn = s.IsOn;
            Brightness = s.Brightness;
            if (s.ColorTemperature > 0) Kelvin = s.ColorTemperature;
        }
        finally { _refreshing = false; }
    }

    partial void OnIsOnChanged(bool value) => Send(() => _device.SetPowerAsync(value, TimeSpan.FromMilliseconds(300)), immediate: true);
    partial void OnBrightnessChanged(double value) => Send(() => _device.SetBrightnessAsync((int)value, TimeSpan.FromMilliseconds(200)));
    partial void OnKelvinChanged(double value) => Send(() => _device.SetColorTemperatureAsync((int)value, TimeSpan.FromMilliseconds(200)));

    [RelayCommand]
    private void SetColor(string rgb)
    {
        var p = rgb.Split(',').Select(byte.Parse).ToArray();
        Send(() => _device.SetRgbAsync(new RgbColor(p[0], p[1], p[2]), TimeSpan.FromMilliseconds(300)), immediate: true);
    }

    // Slider drags produce many changes; only the latest one is sent, which also protects the 60 cmd/min limit.
    private async void Send(Func<Task> command, bool immediate = false)
    {
        if (_refreshing) return;
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        try
        {
            if (!immediate) await Task.Delay(Debounce, cts.Token);
            await command();
            Status = "Online";
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            Status = "Fehler beim Senden";
        }
    }
}
