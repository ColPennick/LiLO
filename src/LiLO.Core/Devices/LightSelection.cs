using System.Globalization;

namespace LiLO.Core.Devices;

/// <summary>Shared color, white-light, power and brightness selection, including the one-field text format.</summary>
public static class LightSelection
{
    public static LightState Rgb(RgbColor color, int brightness = 100) =>
        new() { Power = true, Rgb = color, Brightness = Math.Clamp(brightness, 1, 100) };

    public static LightState White(int kelvin, int brightness = 100) =>
        new() { Power = true, ColorTemperature = Math.Clamp(kelvin, 1700, 6500), Brightness = Math.Clamp(brightness, 1, 100) };

    public static LightState Off() => new() { Power = false };

    /// <summary>
    /// Recognises one input for every kind of light: "aus"/"off", a Kelvin value ("2700", "2700 K", 1700–6500),
    /// or any color accepted by <see cref="ColorParser"/> (hex, RGB, hsv(…), names).
    /// </summary>
    public static bool TryParse(string? text, out LightState selection, int brightness = 100)
    {
        selection = Off();
        var t = text?.Trim() ?? "";
        if (t.Length == 0) return false;
        if (t.Equals("aus", StringComparison.OrdinalIgnoreCase) || t.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            selection = Off();
            return true;
        }
        var hasKelvinSuffix = t.EndsWith('K') || t.EndsWith('k');
        var number = hasKelvinSuffix ? t[..^1].Trim() : t;
        if (int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kelvin) && number.All(char.IsDigit))
        {
            if (hasKelvinSuffix || kelvin is >= 1700 and <= 6500)
            {
                if (kelvin is < 1700 or > 6500) return false;
                selection = White(kelvin, brightness);
                return true;
            }
        }
        if (hasKelvinSuffix) return false;
        if (!ColorParser.TryParse(t, out var color)) return false;
        selection = Rgb(color, brightness);
        return true;
    }

    /// <summary>Text that <see cref="TryParse"/> reads back to the same selection (without brightness).</summary>
    public static string ToText(LightState selection) =>
        selection.Power == false ? "Aus"
        : selection.ColorTemperature is { } k ? $"{k} K"
        : (selection.Rgb ?? new RgbColor(255, 255, 255)).ToHex();

    public static LightState Interpolate(LightState start, LightState end, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        if (t <= 0) return start;
        if (t >= 1) return end;
        if (start.Power == false && end.Power == false) return Off();

        var fromBrightness = start.Power == false ? 0 : Math.Clamp(start.Brightness ?? 100, 1, 100);
        var toBrightness = end.Power == false ? 0 : Math.Clamp(end.Brightness ?? 100, 1, 100);
        var brightness = Math.Clamp((int)Math.Round(fromBrightness + (toBrightness - fromBrightness) * t), 1, 100);
        if (start.Power == false) return end with { Power = true, Brightness = brightness };
        if (end.Power == false) return start with { Power = true, Brightness = brightness };
        if (start.ColorTemperature is { } a && end.ColorTemperature is { } b)
            return White((int)Math.Round(a + (b - a) * t), brightness);
        if (start.Rgb is { } x && end.Rgb is { } y)
            return Rgb(ColorParser.Lerp([x, y], t), brightness);
        return (t < 0.5 ? start : end) with { Power = true, Brightness = brightness };
    }

    public static RgbColor Preview(LightState selection) =>
        selection.Power == false ? new RgbColor(0, 0, 0)
        : selection.Rgb ?? (selection.ColorTemperature is { } k ? ColorParser.FromKelvin(k) : new RgbColor(255, 255, 255));

    public static string Describe(LightState selection) =>
        selection.Power == false ? "Aus"
        : selection.ColorTemperature is { } k ? $"{k} K · {selection.Brightness ?? 100} %"
        : $"{(selection.Rgb ?? new RgbColor(255, 255, 255)).ToHex()} · {selection.Brightness ?? 100} %";
}
