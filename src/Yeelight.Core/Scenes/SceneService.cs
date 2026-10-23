using Yeelight.Core.Devices;
using Yeelight.Core.Persistence;

namespace Yeelight.Core.Scenes;

public sealed record Scene
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public Dictionary<string, LightState> DeviceStates { get; init; } = new();
}

public interface ISceneService
{
    IReadOnlyList<Scene> Scenes { get; }
    Task SaveAsync(Scene scene, CancellationToken ct = default);
    Task DeleteAsync(string sceneId, CancellationToken ct = default);
    Task<Scene> CaptureAsync(string name, IEnumerable<string> deviceIds, CancellationToken ct = default);
    Task ApplyAsync(string sceneId, TimeSpan? transition = null, CancellationToken ct = default);
}

public sealed class SceneService : ISceneService
{
    private readonly ConfigurationContext _config;
    private readonly IDeviceRegistry _devices;

    public SceneService(ConfigurationContext config, IDeviceRegistry devices)
    {
        _config = config;
        _devices = devices;
    }

    public IReadOnlyList<Scene> Scenes => _config.Current.Scenes;

    public Task SaveAsync(Scene scene, CancellationToken ct = default) =>
        _config.UpdateAsync(c =>
        {
            var i = c.Scenes.FindIndex(s => s.Id == scene.Id);
            if (i >= 0) c.Scenes[i] = scene; else c.Scenes.Add(scene);
        }, ct);

    public Task DeleteAsync(string sceneId, CancellationToken ct = default) =>
        _config.UpdateAsync(c => c.Scenes.RemoveAll(s => s.Id == sceneId), ct);

    public async Task<Scene> CaptureAsync(string name, IEnumerable<string> deviceIds, CancellationToken ct = default)
    {
        var scene = new Scene { Id = Guid.NewGuid().ToString("N"), Name = name };
        foreach (var id in deviceIds)
        {
            var device = _devices.GetDevice(id);
            if (device is null) continue;
            scene.DeviceStates[id] = (await device.GetStateAsync(ct).ConfigureAwait(false)).ToLightState();
        }
        await SaveAsync(scene, ct).ConfigureAwait(false);
        return scene;
    }

    public async Task ApplyAsync(string sceneId, TimeSpan? transition = null, CancellationToken ct = default)
    {
        var scene = Scenes.FirstOrDefault(s => s.Id == sceneId)
                    ?? throw new KeyNotFoundException($"Scene '{sceneId}' not found");

        // Lamps are independent, so apply in parallel; one offline lamp must not block the others.
        var tasks = scene.DeviceStates.Select(async kv =>
        {
            if (_devices.GetDevice(kv.Key) is { } device)
                await device.ApplyAsync(kv.Value, transition, ct).ConfigureAwait(false);
        });
        await Task.WhenAll(tasks.Select(t => Safe(t))).ConfigureAwait(false);

        static async Task Safe(Task t) { try { await t.ConfigureAwait(false); } catch (Exception) { } }
    }
}

public static class DeviceStateExtensions
{
    public static LightState ToLightState(this DeviceState s) => new()
    {
        Power = s.IsOn,
        Brightness = s.Brightness,
        Rgb = s.ColorMode is ColorMode.Rgb or ColorMode.Hsv ? s.Rgb : null,
        ColorTemperature = s.ColorMode is ColorMode.Rgb or ColorMode.Hsv ? null : s.ColorTemperature,
    };
}
