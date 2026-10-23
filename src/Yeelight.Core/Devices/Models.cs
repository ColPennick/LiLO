using System.Text.Json.Serialization;

namespace Yeelight.Core.Devices;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public int ToInt() => (R << 16) | (G << 8) | B;

    public static RgbColor FromInt(int value) =>
        new((byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF));

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? text, out RgbColor color)
    {
        color = default;
        var t = text?.Trim().TrimStart('#');
        if (t is not { Length: 6 } ||
            !int.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var v))
            return false;
        color = FromInt(v);
        return true;
    }

    /// <summary>Hue 0-359, saturation 0-100, value 0-100.</summary>
    public (int Hue, int Saturation, int Value) ToHsv()
    {
        double r = R / 255.0, g = G / 255.0, b = B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * (((b - r) / d) + 2);
            else h = 60 * (((r - g) / d) + 4);
            if (h < 0) h += 360;
        }
        var s = max == 0 ? 0 : d / max;
        return ((int)Math.Round(h) % 360, (int)Math.Round(s * 100), (int)Math.Round(max * 100));
    }

    public static RgbColor FromHsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        double s = Math.Clamp(saturation, 0, 100) / 100, v = Math.Clamp(value, 0, 100) / 100;
        var c = v * s;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}

public enum ColorMode { Unknown = 0, Rgb = 1, ColorTemperature = 2, Hsv = 3 }

public sealed record DeviceState(
    bool IsOn,
    int Brightness,
    ColorMode ColorMode,
    int ColorTemperature,
    RgbColor Rgb,
    int Hue,
    int Saturation);

/// <summary>Persisted device description.</summary>
public sealed record DeviceInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Host { get; init; }
    public int Port { get; init; } = 55443;
    public string Model { get; init; } = "unknown";
    public IReadOnlyList<string> SupportedMethods { get; init; } = Array.Empty<string>();

    [JsonIgnore]
    public bool SupportsColor => SupportedMethods.Count == 0 || SupportedMethods.Contains("set_rgb");
}

public sealed record DeviceGroup
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public IReadOnlyList<string> DeviceIds { get; init; } = Array.Empty<string>();
}

/// <summary>Target state of a lamp. Null members are left unchanged.</summary>
public sealed record LightState
{
    public bool? Power { get; init; }
    public int? Brightness { get; init; }
    public int? ColorTemperature { get; init; }
    public RgbColor? Rgb { get; init; }
}
