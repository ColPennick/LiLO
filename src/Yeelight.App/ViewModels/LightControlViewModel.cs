using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yeelight.Core.Devices;
using Yeelight.Core.Presets;

namespace Yeelight.App.ViewModels;

/// <summary>Shared control logic for a single lamp or a group of lamps.</summary>
public abstract partial class LightControlViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);
    private CancellationTokenSource? _pending;
    private bool _suppress;

    public IReadOnlyList<LightPreset> Presets => BuiltInPresets.All;

    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private double _brightness = 100;
    [ObservableProperty] private double _kelvin = 4000;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewBrush))]
    private double _hue;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewBrush))]
    private double _saturation = 100;
    [ObservableProperty] private string _status = "…";

    public Brush PreviewBrush
    {
        get
        {
            var c = RgbColor.FromHsv(Hue, Saturation, 100);
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>Runs <paramref name="action"/> on the underlying lamp(s). Returns false if any lamp failed.</summary>
    protected abstract Task<bool> RunAsync(Func<ILightDevice, Task> action);

    partial void OnIsOnChanged(bool value) => Send(d => d.SetPowerAsync(value, TimeSpan.FromMilliseconds(300)), immediate: true);
    partial void OnBrightnessChanged(double value) => Send(d => d.SetBrightnessAsync((int)value, TimeSpan.FromMilliseconds(200)));
    partial void OnKelvinChanged(double value) => Send(d => d.SetColorTemperatureAsync((int)value, TimeSpan.FromMilliseconds(200)));
    partial void OnHueChanged(double value) => SendHsv();
    partial void OnSaturationChanged(double value) => SendHsv();

    private void SendHsv()
    {
        var (h, s) = ((int)Hue, (int)Saturation);
        Send(d => d.SetHsvAsync(h, s, TimeSpan.FromMilliseconds(200)));
    }

    [RelayCommand]
    private void SetColor(string rgb)
    {
        var p = rgb.Split(',').Select(byte.Parse).ToArray();
        var color = new RgbColor(p[0], p[1], p[2]);
        var (h, s, _) = color.ToHsv();
        Quiet(() => { Hue = h; Saturation = s; IsOn = true; });
        Send(async d =>
        {
            await d.SetPowerAsync(true, TimeSpan.FromMilliseconds(200));
            await d.SetRgbAsync(color, TimeSpan.FromMilliseconds(300));
        }, immediate: true);
    }

    [RelayCommand]
    private void ApplyPreset(LightPreset preset)
    {
        Quiet(() =>
        {
            IsOn = true;
            if (preset.State.Brightness is { } b) Brightness = b;
            if (preset.State.ColorTemperature is { } k) Kelvin = k;
            if (preset.State.Rgb is { } rgb)
            {
                var hsv = rgb.ToHsv();
                Hue = hsv.Hue;
                Saturation = hsv.Saturation;
            }
        });
        Send(d => d.ApplyAsync(preset.State, TimeSpan.FromMilliseconds(400)), immediate: true);
    }

    /// <summary>Updates properties from lamp state without sending commands back.</summary>
    protected void ApplyState(DeviceState s) => Quiet(() =>
    {
        IsOn = s.IsOn;
        Brightness = s.Brightness;
        if (s.ColorTemperature > 0) Kelvin = s.ColorTemperature;
        if (s.ColorMode is ColorMode.Rgb or ColorMode.Hsv) (Hue, Saturation) = (s.Hue, s.Saturation);
    });

    protected void Quiet(Action change)
    {
        _suppress = true;
        try { change(); }
        finally { _suppress = false; }
    }

    // Slider drags produce many changes; only the latest is sent, which also protects the 60 cmd/min limit.
    private async void Send(Func<ILightDevice, Task> command, bool immediate = false)
    {
        if (_suppress) return;
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        try
        {
            if (!immediate) await Task.Delay(Debounce, cts.Token);
            Status = await RunAsync(command) ? "Online" : "Nicht erreichbar";
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            Status = "Fehler beim Senden";
        }
    }
}
