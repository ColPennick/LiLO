using System.Security.Cryptography;
using System.Text;
using LiLO.Core.Devices;
using LiLO.Core.Effects;
using LiLO.Core.Scenes;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using Windows.UI;

namespace LiLO.App.Services;

public sealed class WindowsLampArrayService
{
    public async Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return Array.Empty<DeviceInfo>();

        var found = await DeviceInformation.FindAllAsync(LampArray.GetDeviceSelector());
        ct.ThrowIfCancellationRequested();
        return found.Select(device => new DeviceInfo
        {
            Id = "lamp-array-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(device.Id))).ToLowerInvariant(),
            Name = string.IsNullOrWhiteSpace(device.Name) ? "Windows-Lichtgerät" : device.Name,
            Host = device.Id,
            Manufacturer = "Windows Dynamic Lighting",
            Model = "HID LampArray",
            SupportedMethods = ["set_rgb", "set_hsv"],
        }).ToList();
    }

    public ILightDevice Create(DeviceInfo info) => new WindowsLampArrayDevice(info);
}

public sealed class WindowsLampArrayUnavailableException(string message) : InvalidOperationException(message);

internal sealed class WindowsLampArrayDevice : ILightDevice
{
    private readonly SemaphoreSlim _arrayGate = new(1, 1);
    private readonly SemaphoreSlim _flowGate = new(1, 1);
    private LampArray? _array;
    private DeviceState? _state;
    private CancellationTokenSource? _flowCancellation;
    private Task? _flowTask;

    public WindowsLampArrayDevice(DeviceInfo info) => Info = info;

    public DeviceInfo Info { get; }
    public event Action<DeviceState>? StateChanged;

    public async Task<DeviceState> GetStateAsync(CancellationToken ct = default)
    {
        var array = await GetArrayAsync(ct);
        var previous = _state ?? new DeviceState(true, 100, ColorMode.Rgb, 0, new RgbColor(255, 255, 255), 0, 0);
        return Publish(previous with
        {
            IsOn = array.IsEnabled,
            Brightness = Math.Clamp((int)Math.Round(array.BrightnessLevel * 100), 1, 100),
        });
    }

    public async Task SetPowerAsync(bool on, TimeSpan? transition = null, CancellationToken ct = default)
    {
        var array = await GetArrayAsync(ct);
        EnsureAvailable(array);
        array.IsEnabled = on;
        var state = _state ?? await GetStateAsync(ct);
        Publish(state with { IsOn = on });
    }

    public async Task SetBrightnessAsync(int percent, TimeSpan? transition = null, CancellationToken ct = default)
    {
        var array = await GetArrayAsync(ct);
        EnsureAvailable(array);
        var brightness = Math.Clamp(percent, 1, 100);
        array.BrightnessLevel = brightness / 100f;
        var state = _state ?? await GetStateAsync(ct);
        Publish(state with { IsOn = true, Brightness = brightness });
    }

    public async Task SetColorTemperatureAsync(int kelvin, TimeSpan? transition = null, CancellationToken ct = default)
    {
        var array = await GetArrayAsync(ct);
        EnsureAvailable(array);
        var temperature = Math.Clamp(kelvin, 1700, 6500);
        var color = ColorParser.FromKelvin(temperature);
        array.SetColor(ToWindowsColor(color));
        array.IsEnabled = true;
        var state = _state ?? await GetStateAsync(ct);
        Publish(state with
        {
            IsOn = true,
            ColorMode = ColorMode.ColorTemperature,
            ColorTemperature = temperature,
            Rgb = color,
            Hue = color.ToHsv().Hue,
            Saturation = color.ToHsv().Saturation,
        });
    }

    public async Task SetRgbAsync(RgbColor color, TimeSpan? transition = null, CancellationToken ct = default)
    {
        var array = await GetArrayAsync(ct);
        EnsureAvailable(array);
        array.SetColor(ToWindowsColor(color));
        array.IsEnabled = true;
        var hsv = color.ToHsv();
        var state = _state ?? await GetStateAsync(ct);
        Publish(state with
        {
            IsOn = true,
            ColorMode = ColorMode.Rgb,
            ColorTemperature = 0,
            Rgb = color,
            Hue = hsv.Hue,
            Saturation = hsv.Saturation,
        });
    }

    public Task SetHsvAsync(int hue, int saturation, TimeSpan? transition = null, CancellationToken ct = default) =>
        SetRgbAsync(RgbColor.FromHsv(hue, saturation, 100), transition, ct);

    public async Task ApplyAsync(LightState state, TimeSpan? transition = null, CancellationToken ct = default)
    {
        if (state.Power == false)
        {
            await SetPowerAsync(false, transition, ct);
            return;
        }

        if (state.Power == true) await SetPowerAsync(true, transition, ct);
        if (state.Rgb is { } rgb) await SetRgbAsync(rgb, transition, ct);
        else if (state.ColorTemperature is { } kelvin) await SetColorTemperatureAsync(kelvin, transition, ct);
        if (state.Brightness is { } brightness) await SetBrightnessAsync(brightness, transition, ct);
    }

    public async Task StartFlowAsync(ColorFlow flow, CancellationToken ct = default)
    {
        if (flow.Steps.Count == 0) throw new ArgumentException("Animation hat keine Schritte.", nameof(flow));
        await _flowGate.WaitAsync(ct);
        try
        {
            await StopFlowCoreAsync();
            EnsureAvailable(await GetArrayAsync(ct));
            var previous = (await GetStateAsync(ct)).ToLightState();
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _flowCancellation = cancellation;
            _flowTask = RunFlowAsync(flow, previous, cancellation.Token);
        }
        finally { _flowGate.Release(); }
    }

    public async Task StopFlowAsync(CancellationToken ct = default)
    {
        await _flowGate.WaitAsync(ct);
        try { await StopFlowCoreAsync(); }
        finally { _flowGate.Release(); }
    }

    private async Task RunFlowAsync(ColorFlow flow, LightState previous, CancellationToken ct)
    {
        var completed = false;
        try
        {
            var repetitions = 0;
            while (flow.Repeat <= 0 || repetitions++ < flow.Repeat)
            {
                foreach (var step in flow.Steps)
                {
                    var duration = TimeSpan.FromMilliseconds(Math.Max(50, step.DurationMs / Math.Clamp(flow.Speed, 0.05, 50)));
                    var selection = step.Kind switch
                    {
                        FlowStepKind.Color => LightSelection.Rgb(RgbColor.FromInt(step.Value), step.Brightness < 1 ? 100 : step.Brightness),
                        FlowStepKind.ColorTemperature => LightSelection.White(step.Value, step.Brightness < 1 ? 100 : step.Brightness),
                        FlowStepKind.Off => LightSelection.Off(),
                        _ => null,
                    };
                    if (selection is not null) await ApplyAsync(selection, duration, ct);
                    await Task.Delay(duration, ct);
                }
            }
            completed = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }

        if (!completed) return;
        if (flow.EndAction == FlowEndAction.Recover)
            await ApplyAsync(previous, TimeSpan.FromMilliseconds(300), CancellationToken.None);
        else if (flow.EndAction == FlowEndAction.TurnOff)
            await SetPowerAsync(false);
    }

    private async Task StopFlowCoreAsync()
    {
        var cancellation = _flowCancellation;
        var task = _flowTask;
        _flowCancellation = null;
        _flowTask = null;
        if (cancellation is null) return;
        cancellation.Cancel();
        if (task is not null) await task;
        cancellation.Dispose();
    }

    private async Task<LampArray> GetArrayAsync(CancellationToken ct)
    {
        if (_array is not null) return _array;
        await _arrayGate.WaitAsync(ct);
        try
        {
            _array ??= await LampArray.FromIdAsync(Info.Host);
            return _array;
        }
        finally { _arrayGate.Release(); }
    }

    private DeviceState Publish(DeviceState state)
    {
        _state = state;
        StateChanged?.Invoke(state);
        return state;
    }

    private static void EnsureAvailable(LampArray array)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && !array.IsAvailable)
            throw new WindowsLampArrayUnavailableException("Windows Dynamic Lighting hat LiLO die Gerätesteuerung nicht zugewiesen. Prüfe die Windows-Einstellungen oder bringe LiLO in den Vordergrund.");
    }

    private static Color ToWindowsColor(RgbColor color) => Color.FromArgb(255, color.R, color.G, color.B);

    public async ValueTask DisposeAsync()
    {
        await StopFlowAsync();
        _array = null;
        _arrayGate.Dispose();
        _flowGate.Dispose();
    }
}
