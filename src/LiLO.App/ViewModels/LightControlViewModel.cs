using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Presets;

namespace LiLO.App.ViewModels;

/// <summary>Shared control logic for a single lamp or a group of lamps.</summary>
public abstract partial class LightControlViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);
    private readonly PresetService _presetService;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _pending;
    private bool _suppress;
    private bool _colorMode;
    private bool IsColorMode
    {
        get => _colorMode;
        set
        {
            if (_colorMode == value) return;
            _colorMode = value;
        }
    }

    public bool ShowBrightness => IsOn;
    private RgbColor _currentRgb = new(255, 0, 0);

    protected LightControlViewModel(PresetService presets, IDialogService dialogs)
    {
        _presetService = presets;
        _dialogs = dialogs;
    }

    /// <summary>Raised when the user changes a lamp manually (text, optional color) so the header can show it.</summary>
    public static event Action<string, RgbColor?>? Activity;

    public ObservableCollection<LightPreset> Presets => _presetService.Items;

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
    protected virtual string CommandSuccessStatus => "Online";

    partial void OnIsOnChanged(bool value)
    {
        OnPropertyChanged(nameof(CurrentSelection));
        OnPropertyChanged(nameof(ShowBrightness));
        Send(d => d.SetPowerAsync(value, TimeSpan.FromMilliseconds(300)), immediate: true);
    }
    partial void OnBrightnessChanged(double value) { OnPropertyChanged(nameof(CurrentSelection)); Send(d => d.SetBrightnessAsync((int)value, TimeSpan.FromMilliseconds(200))); }
    partial void OnKelvinChanged(double value)
    {
        if (!_suppress) { IsColorMode = false; Activity?.Invoke($"Weiß {(int)value} K", LiLO.Core.Devices.ColorParser.FromKelvin((int)value)); }
        OnPropertyChanged(nameof(CurrentSelection));
        Send(d => d.SetColorTemperatureAsync((int)value, TimeSpan.FromMilliseconds(200)));
    }

    partial void OnHueChanged(double value) { SendHsv(); OnPropertyChanged(nameof(CurrentColor)); }
    partial void OnSaturationChanged(double value) { SendHsv(); OnPropertyChanged(nameof(CurrentColor)); }

    private void SendHsv()
    {
        if (!_suppress)
        {
            IsColorMode = true;
            _currentRgb = RgbColor.FromHsv(Hue, Saturation, 100);
            Activity?.Invoke("Farbe", _currentRgb);
        }
        OnPropertyChanged(nameof(CurrentSelection));
        var (h, s) = ((int)Hue, (int)Saturation);
        Send(d => d.SetHsvAsync(h, s, TimeSpan.FromMilliseconds(200)));
    }

    [RelayCommand]
    private async Task SavePresetAsync()
    {
        var name = _dialogs.Prompt("Preset speichern", "Name des Presets (aktuelle Einstellung)");
        if (name is null) return;
        var state = new LightState
        {
            Power = IsOn,
            Brightness = (int)Brightness,
            Rgb = _colorMode ? _currentRgb : null,
            ColorTemperature = _colorMode ? null : (int)Kelvin,
        };
        await _presetService.SaveAsync(new LightPreset(name, state));
    }

    [RelayCommand]
    private async Task EditPresetAsync(LightPreset preset)
    {
        var edited = _dialogs.EditProfile(preset);
        if (edited is not null) await _presetService.SaveAsync(edited, preset.Name);
    }

    [RelayCommand]
    private async Task DuplicatePresetAsync(LightPreset preset) => await _presetService.DuplicateAsync(preset);

    /// <summary>Current color as RGB (full value); setting it switches the lamp to that color.</summary>
    public RgbColor CurrentColor
    {
        get => _currentRgb;
        set
        {
            if (value.Equals(CurrentColor)) return;
            SetColor($"{value.R},{value.G},{value.B}");
        }
    }

    public LightState CurrentSelection
        {
            get => !IsOn ? LightSelection.Off()
                : _colorMode ? LightSelection.Rgb(_currentRgb, (int)Brightness) : LightSelection.White((int)Kelvin, (int)Brightness);
            set
            {
                if (value is null) return;
                Quiet(() =>
                {
                    IsOn = value.Power != false;
                    if (value.Brightness is { } b) Brightness = b;
                    if (value.ColorTemperature is { } k) Kelvin = k;
                    if (value.Rgb is { } rgb)
                    {
                        _currentRgb = rgb;
                        var hsv = rgb.ToHsv();
                        Hue = hsv.Hue;
                        Saturation = hsv.Saturation;
                    }
                });
                if (value.Power != false) IsColorMode = value.Rgb is not null;
                OnPropertyChanged(nameof(CurrentSelection));
                OnPropertyChanged(nameof(CurrentColor));
                Activity?.Invoke(LightSelection.Describe(value), LightSelection.Preview(value));
                Send(d => d.ApplyAsync(value, TimeSpan.FromMilliseconds(300)));
        }
    }

    [RelayCommand]
    private async Task DeletePresetAsync(LightPreset preset)
    {
        if (!preset.IsBuiltIn && _dialogs.Confirm($"Preset '{preset.Name}' löschen?"))
            await _presetService.DeleteAsync(preset);
    }

    [RelayCommand]
    private void SetColor(string rgb)
    {
        var p = rgb.Split(',').Select(byte.Parse).ToArray();
        var color = new RgbColor(p[0], p[1], p[2]);
        _currentRgb = color;
        var (h, s, _) = color.ToHsv();
        Quiet(() => { Hue = h; Saturation = s; IsOn = true; });
        IsColorMode = true;
        OnPropertyChanged(nameof(CurrentSelection));
        Activity?.Invoke("Farbe", color);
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
            IsOn = preset.State.Power != false;
            if (preset.State.Brightness is { } b) Brightness = b;
            if (preset.State.ColorTemperature is { } k) Kelvin = k;
            if (preset.State.Rgb is { } rgb)
            {
                _currentRgb = rgb;
                var hsv = rgb.ToHsv();
                Hue = hsv.Hue;
                Saturation = hsv.Saturation;
            }
        });
        IsColorMode = preset.State.Rgb is not null;
        OnPropertyChanged(nameof(CurrentSelection));
        Activity?.Invoke($"Preset „{preset.Name}“", Swatches.Of(preset.State));
        Send(d => d.ApplyAsync(preset.State, TimeSpan.FromMilliseconds(400)), immediate: true);
    }

    /// <summary>Updates properties from lamp state without sending commands back.</summary>
    protected void ApplyState(DeviceState s)
    {
        Quiet(() =>
        {
            IsOn = s.IsOn;
            Brightness = s.Brightness;
            if (s.ColorTemperature > 0) Kelvin = s.ColorTemperature;
            IsColorMode = s.ColorMode is ColorMode.Rgb or ColorMode.Hsv;
            if (_colorMode)
            {
                _currentRgb = s.Rgb;
                var (h, sat, _) = s.Rgb.ToHsv();
                (Hue, Saturation) = (h, sat);
            }
        });
        OnPropertyChanged(nameof(CurrentSelection));
        OnPropertyChanged(nameof(CurrentColor));
    }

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
            Status = await RunAsync(command) ? CommandSuccessStatus : "Nicht erreichbar";
        }
        catch (OperationCanceledException) { }
        catch (WindowsLampArrayUnavailableException ex)
        {
            Status = ex.Message;
        }
        catch (Exception)
        {
            Status = "Fehler beim Senden";
        }
    }
}
