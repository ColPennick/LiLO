using System.Text.Json;
using System.Text.Json.Serialization;
using Yeelight.Core.Devices;
using Yeelight.Core.Effects;
using Yeelight.Core.Gauges;
using Yeelight.Core.Presets;
using Yeelight.Core.Scenes;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.Core.Persistence;

public sealed record AppConfiguration
{
    public int Version { get; init; } = 1;
    public List<DeviceInfo> Devices { get; init; } = new();
    public List<DeviceGroup> Groups { get; init; } = new();
    public List<Scene> Scenes { get; init; } = new();
    public List<ScheduleRule> ScheduleRules { get; init; } = new();
    public List<TriggerRule> TriggerRules { get; init; } = new();
    public List<LightPreset> UserPresets { get; init; } = new();
    public List<ColorFlow> Flows { get; init; } = new();
    public List<GaugeRule> Gauges { get; init; } = new();
    public AppSettings Settings { get; set; } = new();
}

public sealed record AppSettings
{
    /// <summary>System, Light or Dark.</summary>
    public string Theme { get; init; } = "System";

    public Yeelight.Core.Sync.SyncSettings Sync { get; init; } = new();
}

public interface IConfigurationStore
{
    Task<AppConfiguration> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppConfiguration configuration, CancellationToken ct = default);
}

/// <summary>JSON file store with atomic replace so a crash never leaves a truncated config.</summary>
public sealed class JsonConfigurationStore : IConfigurationStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public JsonConfigurationStore(string path) => _path = path;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YeelightControl", "config.json");

    public async Task<AppConfiguration> LoadAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path)) return new AppConfiguration();
            await using var fs = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<AppConfiguration>(fs, JsonOptions, ct).ConfigureAwait(false)
                   ?? new AppConfiguration();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(AppConfiguration configuration, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            await using (var fs = File.Create(tmp))
                await JsonSerializer.SerializeAsync(fs, configuration, JsonOptions, ct).ConfigureAwait(false);
            File.Move(tmp, _path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }
}
