using System.Collections.ObjectModel;
using Yeelight.Core.Devices;
using Yeelight.Core.Persistence;

namespace Yeelight.Core.Presets;

public sealed record LightPreset(string Name, LightState State, bool IsBuiltIn = false);

public static class BuiltInPresets
{
    public static IReadOnlyList<LightPreset> All { get; } =
    [
        new("Fokus", new LightState { Power = true, Brightness = 100, ColorTemperature = 6500 }, true),
        new("Lesen", new LightState { Power = true, Brightness = 100, ColorTemperature = 4000 }, true),
        new("Entspannen", new LightState { Power = true, Brightness = 60, ColorTemperature = 2700 }, true),
        new("Kino", new LightState { Power = true, Brightness = 20, ColorTemperature = 2200 }, true),
        new("Nachtlicht", new LightState { Power = true, Brightness = 5, ColorTemperature = 1700 }, true),
        new("Romantik", new LightState { Power = true, Brightness = 30, Rgb = new RgbColor(255, 40, 90) }, true),
    ];
}

/// <summary>Built-in plus user-saved presets. <see cref="Items"/> must be modified from the UI thread when bound.</summary>
public sealed class PresetService
{
    private readonly ConfigurationContext _config;

    public PresetService(ConfigurationContext config)
    {
        _config = config;
        Reload();
    }

    public ObservableCollection<LightPreset> Items { get; } = new();

    public void Reload()
    {
        Items.Clear();
        foreach (var p in BuiltInPresets.All) Items.Add(p);
        foreach (var p in _config.Current.UserPresets) Items.Add(p);
    }

    public async Task SaveAsync(LightPreset preset)
    {
        var p = preset with { IsBuiltIn = false };
        await _config.UpdateAsync(c =>
        {
            var i = c.UserPresets.FindIndex(x => x.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) c.UserPresets[i] = p; else c.UserPresets.Add(p);
        }).ConfigureAwait(true);
        Reload();
    }

    public async Task DeleteAsync(LightPreset preset)
    {
        if (preset.IsBuiltIn) return;
        await _config.UpdateAsync(c => c.UserPresets.RemoveAll(x => x.Name == preset.Name)).ConfigureAwait(true);
        Reload();
    }
}
