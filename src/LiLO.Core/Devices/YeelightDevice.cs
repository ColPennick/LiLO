using LiLO.Core.Effects;
using LiLO.Core.Protocol;

namespace LiLO.Core.Devices;

public interface ILightDevice : IAsyncDisposable
{
    DeviceInfo Info { get; }
    event Action<DeviceState>? StateChanged;
    Task<DeviceState> GetStateAsync(CancellationToken ct = default);
    Task SetPowerAsync(bool on, TimeSpan? transition = null, CancellationToken ct = default);
    Task SetBrightnessAsync(int percent, TimeSpan? transition = null, CancellationToken ct = default);
    Task SetColorTemperatureAsync(int kelvin, TimeSpan? transition = null, CancellationToken ct = default);
    Task SetRgbAsync(RgbColor color, TimeSpan? transition = null, CancellationToken ct = default);
    Task SetHsvAsync(int hue, int saturation, TimeSpan? transition = null, CancellationToken ct = default);
    Task ApplyAsync(LightState state, TimeSpan? transition = null, CancellationToken ct = default);
    Task StartFlowAsync(ColorFlow flow, CancellationToken ct = default);
    Task StopFlowAsync(CancellationToken ct = default);
}

public sealed class YeelightDevice : ILightDevice, IMusicCapable
{
    public const int MinKelvin = 1700;
    public const int MaxKelvin = 6500;
    private static readonly string[] StateProps = ["power", "bright", "ct", "rgb", "hue", "sat", "color_mode"];

    private readonly IYeelightConnection _connection;
    private DeviceState? _lastState;

    public YeelightDevice(DeviceInfo info, IYeelightConnection connection)
    {
        Info = info;
        _connection = connection;
        _connection.PropertiesChanged += OnProperties;
    }

    public DeviceInfo Info { get; }
    public event Action<DeviceState>? StateChanged;

    public async Task<DeviceState> GetStateAsync(CancellationToken ct = default)
    {
        var r = await _connection.SendAsync("get_prop", StateProps, ct).ConfigureAwait(false);
        if (r.Count < StateProps.Length) throw new YeelightException("Unexpected get_prop response");
        var props = StateProps.Zip(r).ToDictionary(p => p.First, p => p.Second);
        return _lastState = Parse(props, null);
    }

    public Task SetPowerAsync(bool on, TimeSpan? transition = null, CancellationToken ct = default) =>
        Send("set_power", [on ? "on" : "off", .. Effect(transition)], ct);

    public Task SetBrightnessAsync(int percent, TimeSpan? transition = null, CancellationToken ct = default) =>
        Send("set_bright", [Math.Clamp(percent, 1, 100), .. Effect(transition)], ct);

    public Task SetColorTemperatureAsync(int kelvin, TimeSpan? transition = null, CancellationToken ct = default) =>
        Send("set_ct_abx", [Math.Clamp(kelvin, MinKelvin, MaxKelvin), .. Effect(transition)], ct);

    public Task SetRgbAsync(RgbColor color, TimeSpan? transition = null, CancellationToken ct = default) =>
        Send("set_rgb", [color.ToInt(), .. Effect(transition)], ct);

    public Task SetHsvAsync(int hue, int saturation, TimeSpan? transition = null, CancellationToken ct = default) =>
        Send("set_hsv", [Math.Clamp(hue, 0, 359), Math.Clamp(saturation, 0, 100), .. Effect(transition)], ct);

    public async Task ApplyAsync(LightState state, TimeSpan? transition = null, CancellationToken ct = default)
    {
        if (state.Power == false)
        {
            await SetPowerAsync(false, transition, ct).ConfigureAwait(false);
            return;
        }
        if (state.Power == true) await SetPowerAsync(true, transition, ct).ConfigureAwait(false);
        if (state.Rgb is { } rgb) await SetRgbAsync(rgb, transition, ct).ConfigureAwait(false);
        else if (state.ColorTemperature is { } kelvin) await SetColorTemperatureAsync(kelvin, transition, ct).ConfigureAwait(false);
        if (state.Brightness is { } b) await SetBrightnessAsync(b, transition, ct).ConfigureAwait(false);
    }

    public async Task StartFlowAsync(ColorFlow flow, CancellationToken ct = default)
    {
        if (flow.Steps.Count == 0) throw new ArgumentException("Animation has no steps", nameof(flow));
        // start_cf only runs while the lamp is on.
        await SetPowerAsync(true, null, ct).ConfigureAwait(false);
        _flowRunning = true;
        await Send("start_cf", [flow.TotalCount, (int)flow.EndAction, flow.ToExpression()], ct).ConfigureAwait(false);
    }

    public Task StopFlowAsync(CancellationToken ct = default)
    {
        _flowRunning = false;
        return Send("stop_cf", [], ct);
    }

    public Task<MusicChannel> OpenMusicAsync(CancellationToken ct = default) => MusicChannel.OpenAsync(Info, _connection, ct);

    private long _lastLocal = Environment.TickCount64;
    private long _lastExternal;
    private volatile bool _flowRunning;

    private async Task Send(string method, object[] args, CancellationToken ct)
    {
        Volatile.Write(ref _lastLocal, Environment.TickCount64);
        var r = await _connection.SendAsync(method, args, ct).ConfigureAwait(false);
        if (r.Count == 0 || r[0] != "ok") throw new YeelightException($"'{method}' failed: {string.Join(",", r)}");
    }

    private static object[] Effect(TimeSpan? t) =>
        t is { } d && d >= TimeSpan.FromMilliseconds(30)
            ? ["smooth", (int)d.TotalMilliseconds]
            : ["sudden", 0];

    private void OnProperties(IReadOnlyDictionary<string, string> changed)
    {
        if (_lastState is null) return;
        // Changes we did not send ourselves (after transitions have settled) come from another client or the lamp itself.
        var now = Environment.TickCount64;
        if (!_flowRunning && !changed.ContainsKey("music_on") && now - Volatile.Read(ref _lastLocal) > 3000 && now - _lastExternal > 10000)
        {
            _lastExternal = now;
            LiLO.Core.Activity.ActivityHub.Report(LiLO.Core.Activity.ActivityKind.External, $"Externe Änderung an „{Info.Name}“");
        }
        _lastState = Parse(changed, _lastState);
        StateChanged?.Invoke(_lastState);
    }

    internal static DeviceState Parse(IReadOnlyDictionary<string, string> p, DeviceState? previous)
    {
        static int I(IReadOnlyDictionary<string, string> d, string k, int fallback) =>
            d.TryGetValue(k, out var v) && int.TryParse(v, out var i) ? i : fallback;

        var prev = previous ?? new DeviceState(false, 1, ColorMode.Unknown, 0, default, 0, 0);
        return new DeviceState(
            p.TryGetValue("power", out var power) ? power == "on" : prev.IsOn,
            I(p, "bright", prev.Brightness),
            (ColorMode)I(p, "color_mode", (int)prev.ColorMode),
            I(p, "ct", prev.ColorTemperature),
            p.ContainsKey("rgb") ? RgbColor.FromInt(I(p, "rgb", 0)) : prev.Rgb,
            I(p, "hue", prev.Hue),
            I(p, "sat", prev.Saturation));
    }

    public ValueTask DisposeAsync()
    {
        _connection.PropertiesChanged -= OnProperties;
        return _connection.DisposeAsync();
    }
}
