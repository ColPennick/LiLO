using System.Text.Json;
using System.Text.Json.Serialization;
using LiLO.Core.Devices;
using LiLO.Core.Effects;
using LiLO.Core.Gauges;
using LiLO.Core.Presets;
using LiLO.Core.Scenes;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;

namespace LiLO.Core.Persistence;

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
    public List<LiLO.Core.Sync.SyncProfile> SyncProfiles { get; init; } = new();
    public AppSettings Settings { get; set; } = new();
}

public sealed record AppSettings
{
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    /// <summary>System, Light or Dark.</summary>
    public string Theme { get; init; } = "System";

    /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
    public bool CloseToTray { get; init; } = true;

    public LiLO.Core.Sync.SyncSettings Sync { get; init; } = new();

    /// <summary>Order, visibility, custom names and separators chosen in layout mode, keyed by element name.</summary>
    public List<LayoutItem> Layout { get; init; } = new();
}

/// <summary>One tab or section entry of the user layout. Null title keeps the default name.</summary>
public sealed record LayoutItem(string Key, string? Title = null, bool Visible = true, bool SeparatorBefore = false);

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

    public static string DefaultPath { get; } = ResolveDefaultPath();

    private static string ResolveDefaultPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "LiLO");
        var legacy = Path.Combine(appData, "YeelightControl");
        try
        {
            if (!Directory.Exists(dir) && Directory.Exists(legacy))
            {
                Directory.CreateDirectory(dir);
                foreach (var file in Directory.GetFiles(legacy)) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return Path.Combine(dir, "config.json");
    }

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
