using LiLO.Core.Devices;
using LiLO.Core.Scenes;

namespace LiLO.Core.Effects;

public enum EffectKind { None, Blink, Pulse }

/// <summary>What to do to lamps: set a state, load a scene and/or play a temporary effect.</summary>
public sealed record LightAction
{
    public DeviceTarget Target { get; init; } = new();
    public LightState? State { get; init; }
    public string? SceneId { get; init; }
    /// <summary>Name of an animation (color flow) to start on the target lamps.</summary>
    public string? FlowName { get; init; }
    public int TransitionMs { get; init; } = 500;
    public EffectKind Effect { get; init; } = EffectKind.None;
    public RgbColor EffectColor { get; init; } = new(255, 255, 255);
    public int? EffectColorTemperature { get; init; }
    public LightState? EffectSelection { get; init; }
    public int EffectCount { get; init; } = 3;
}

public interface IEffectService
{
    Task PlayAsync(IReadOnlyList<ILightDevice> devices, EffectKind kind, RgbColor color, int count, int? colorTemperature = null, CancellationToken ct = default, LightState? selection = null);
}

/// <summary>Plays a short effect and restores the previous lamp state afterwards.</summary>
public sealed class EffectService : IEffectService
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(500);

    public async Task PlayAsync(IReadOnlyList<ILightDevice> devices, EffectKind kind, RgbColor color, int count, int? colorTemperature = null, CancellationToken ct = default, LightState? selection = null)
    {
        if (kind == EffectKind.None || devices.Count == 0) return;
        selection ??= colorTemperature is { } k ? LightSelection.White(k) : LightSelection.Rgb(color);
        await Task.WhenAll(devices.Select(d => PlayOneAsync(d, kind, selection, Math.Clamp(count, 1, 20), ct))).ConfigureAwait(false);
    }

    private static async Task PlayOneAsync(ILightDevice device, EffectKind kind, LightState selection, int count, CancellationToken ct)
    {
        var previous = (await device.GetStateAsync(ct).ConfigureAwait(false)).ToLightState();
        try
        {
            await device.ApplyAsync(selection.Power == false ? LightSelection.Off() : selection with { Power = true, Brightness = 1 }, null, ct).ConfigureAwait(false);
            for (var i = 0; i < count; i++)
            {
                if (selection.Power == false) { await Task.Delay(Period, ct).ConfigureAwait(false); continue; }
                var rise = kind == EffectKind.Blink ? (TimeSpan?)null : Period / 2;
                await device.SetBrightnessAsync(Math.Clamp(selection.Brightness ?? 100, 1, 100), rise, ct).ConfigureAwait(false);
                await Task.Delay(Period / 2, ct).ConfigureAwait(false);
                await device.SetBrightnessAsync(1, rise, ct).ConfigureAwait(false);
                await Task.Delay(Period / 2, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await device.ApplyAsync(previous, TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
        }
    }
}

public interface IActionExecutor
{
    Task ExecuteAsync(LightAction action, CancellationToken ct = default);
}

public sealed class ActionExecutor : IActionExecutor
{
    private readonly IDeviceRegistry _devices;
    private readonly ISceneService _scenes;
    private readonly IEffectService _effects;
    private readonly AnimationService _animations;

    public ActionExecutor(IDeviceRegistry devices, ISceneService scenes, IEffectService effects, AnimationService animations)
    {
        _devices = devices;
        _scenes = scenes;
        _effects = effects;
        _animations = animations;
    }

    public async Task ExecuteAsync(LightAction action, CancellationToken ct = default)
    {
        var transition = TimeSpan.FromMilliseconds(action.TransitionMs);
        if (action.SceneId is not null)
            await _scenes.ApplyAsync(action.SceneId, transition, ct).ConfigureAwait(false);

        // An empty target means all known lamps.
        var devices = action.Target.DeviceIds.Count == 0 && action.Target.GroupIds.Count == 0
            ? _devices.Devices.Select(i => _devices.GetDevice(i.Id)).OfType<ILightDevice>().ToList()
            : _devices.Resolve(action.Target);
        if (action.State is not null)
            await Task.WhenAll(devices.Select(d => d.ApplyAsync(action.State, transition, ct))).ConfigureAwait(false);

        if (action.FlowName is not null)
        {
            var flow = _animations.Items.FirstOrDefault(f => f.Name == action.FlowName);
            if (flow is not null) await _animations.StartAsync(flow, devices, ct).ConfigureAwait(false);
        }

        await _effects.PlayAsync(devices, action.Effect, action.EffectColor, action.EffectCount, action.EffectColorTemperature, ct, action.EffectSelection).ConfigureAwait(false);
    }
}

