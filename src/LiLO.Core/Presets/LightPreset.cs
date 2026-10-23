using System.Collections.ObjectModel;
using LiLO.Core.Devices;
using LiLO.Core.Persistence;

namespace LiLO.Core.Presets;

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

