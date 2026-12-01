using LiLO.Core.Effects;
using LiLO.Core.Protocol;

namespace LiLO.Core.Devices;

public sealed class GoveeDevice(DeviceInfo info, GoveeLanClient client) : ILightDevice
{
    public DeviceInfo Info { get; } = info;
    public event Action<DeviceState>? StateChanged;

    public async Task<DeviceState> GetStateAsync(CancellationToken ct = default)
    {
        var state = await client.GetStateAsync(Info.Host, ct).ConfigureAwait(false);
        StateChanged?.Invoke(state);
        return state;
    }

    public Task SetPowerAsync(bool on, TimeSpan? transition = null, CancellationToken ct = default) =>
        client.SendAsync(Info.Host, "turn", new { value = on ? 1 : 0 }, ct);

    public Task SetBrightnessAsync(int percent, TimeSpan? transition = null, CancellationToken ct = default) =>
        client.SendAsync(Info.Host, "brightness", new { value = Math.Clamp(percent, 1, 100) }, ct);

    public Task SetColorTemperatureAsync(int kelvin, TimeSpan? transition = null, CancellationToken ct = default)
    {
        if (kelvin <= 0) throw new ArgumentOutOfRangeException(nameof(kelvin));
        return client.SendAsync(Info.Host, "colorwc", new { color = new { r = 0, g = 0, b = 0 }, colorTemInKelvin = kelvin }, ct);
    }

    public Task SetRgbAsync(RgbColor color, TimeSpan? transition = null, CancellationToken ct = default) =>
        client.SendAsync(Info.Host, "colorwc", new { color = new { r = color.R, g = color.G, b = color.B }, colorTemInKelvin = 0 }, ct);

    public Task SetHsvAsync(int hue, int saturation, TimeSpan? transition = null, CancellationToken ct = default) =>
        SetRgbAsync(RgbColor.FromHsv(hue, saturation, 100), transition, ct);

    public async Task ApplyAsync(LightState state, TimeSpan? transition = null, CancellationToken ct = default)
    {
        if (state.Power == false) { await SetPowerAsync(false, transition, ct).ConfigureAwait(false); return; }
        if (state.Power == true) await SetPowerAsync(true, transition, ct).ConfigureAwait(false);
        if (state.Rgb is { } rgb) await SetRgbAsync(rgb, transition, ct).ConfigureAwait(false);
        else if (state.ColorTemperature is { } kelvin) await SetColorTemperatureAsync(kelvin, transition, ct).ConfigureAwait(false);
        if (state.Brightness is { } brightness) await SetBrightnessAsync(brightness, transition, ct).ConfigureAwait(false);
    }

    public Task StartFlowAsync(ColorFlow flow, CancellationToken ct = default) =>
        Task.FromException(new NotSupportedException("LiLO-Animationen werden über Govee-LAN nicht unterstützt."));

    public Task StopFlowAsync(CancellationToken ct = default) =>
        Task.FromException(new NotSupportedException("LiLO-Animationen werden über Govee-LAN nicht unterstützt."));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
