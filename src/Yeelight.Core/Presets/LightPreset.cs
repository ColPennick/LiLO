using Yeelight.Core.Devices;

namespace Yeelight.Core.Presets;

public sealed record LightPreset(string Name, LightState State);

public static class BuiltInPresets
{
    public static IReadOnlyList<LightPreset> All { get; } =
    [
        new("Fokus", new LightState { Power = true, Brightness = 100, ColorTemperature = 6500 }),
        new("Lesen", new LightState { Power = true, Brightness = 100, ColorTemperature = 4000 }),
        new("Entspannen", new LightState { Power = true, Brightness = 60, ColorTemperature = 2700 }),
        new("Kino", new LightState { Power = true, Brightness = 20, ColorTemperature = 2200 }),
        new("Nachtlicht", new LightState { Power = true, Brightness = 5, ColorTemperature = 1700 }),
        new("Romantik", new LightState { Power = true, Brightness = 30, Rgb = new RgbColor(255, 40, 90) }),
    ];
}
