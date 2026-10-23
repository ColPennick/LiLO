using System.Globalization;

namespace LiLO.Core.Devices;

/// <summary>Parses user-typed colors: #RGB, #RRGGBB, RRGGBB, 0xRRGGBB, "r,g,b", rgb(r,g,b), hsv(h,s,v) and common color names.</summary>
public static class ColorParser
{
    private static readonly Dictionary<string, RgbColor> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rot"] = new(255, 0, 0), ["red"] = new(255, 0, 0),
        ["grün"] = new(0, 255, 0), ["gruen"] = new(0, 255, 0), ["green"] = new(0, 255, 0),
        ["blau"] = new(0, 0, 255), ["blue"] = new(0, 0, 255),
        ["gelb"] = new(255, 200, 0), ["yellow"] = new(255, 200, 0),
        ["orange"] = new(255, 100, 0),
        ["lila"] = new(160, 32, 240), ["violett"] = new(160, 32, 240), ["purple"] = new(160, 32, 240),
        ["pink"] = new(255, 40, 130), ["rosa"] = new(255, 105, 180),
        ["türkis"] = new(0, 255, 200), ["tuerkis"] = new(0, 255, 200), ["cyan"] = new(0, 255, 255),
        ["magenta"] = new(255, 0, 255),
        ["weiß"] = new(255, 255, 255), ["weiss"] = new(255, 255, 255), ["white"] = new(255, 255, 255),
    };

    public static bool TryParse(string? text, out RgbColor color)
    {
        color = default;
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return false;

        if (Names.TryGetValue(t, out color)) return true;

        var open = t.IndexOf('(');
        if (open > 0 && t.EndsWith(')'))
        {
            var fn = t[..open].Trim().ToLowerInvariant();
            var args = Numbers(t[(open + 1)..^1]);
            if (args is null || args.Length != 3) return false;
            return fn switch
            {
                "rgb" => TryRgb(args, out color),
                "hsv" => TryHsv(args, out color),
                _ => false,
            };
        }

        if (t.StartsWith("hsv", StringComparison.OrdinalIgnoreCase))
        {
            var args = Numbers(t[3..]);
            return args is { Length: 3 } && TryHsv(args, out color);
        }

        if (TryHex(t, out color)) return true;

        var parts = Numbers(t);
        return parts is { Length: 3 } && TryRgb(parts, out color);
    }

    private static bool TryHex(string t, out RgbColor color)
    {
        color = default;
        var hasPrefix = t.StartsWith('#') || t.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = t.StartsWith('#') ? t[1..] : t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? t[2..] : t;
        if (digits.Length == 3 && hasPrefix) digits = string.Concat(digits.Select(c => new string(c, 2)));
        if (digits.Length != 6 || !digits.All(Uri.IsHexDigit)) return false;
        color = RgbColor.FromInt(int.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return true;
    }

    private static double[]? Numbers(string text)
    {
        var parts = text.Split([',', ';', ' ', '\t', '°', '%'], StringSplitOptions.RemoveEmptyEntries);
        var result = new double[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i])) return null;
        return result;
    }

    private static bool TryRgb(double[] v, out RgbColor color)
    {
        color = default;
        if (v.Any(x => x is < 0 or > 255)) return false;
        color = new((byte)Math.Round(v[0]), (byte)Math.Round(v[1]), (byte)Math.Round(v[2]));
        return true;
    }

    private static bool TryHsv(double[] v, out RgbColor color)
    {
        color = default;
        if (v[0] is < 0 or > 360 || v[1] is < 0 or > 100 || v[2] is < 0 or > 100) return false;
        color = RgbColor.FromHsv(v[0], v[1], v[2]);
        return true;
    }

    /// <summary>Approximate sRGB color of a black-body radiator (1000–40000 K).</summary>
    public static RgbColor FromKelvin(int kelvin)
    {
        var t = Math.Clamp(kelvin, 1000, 40000) / 100.0;
        double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        static byte C(double x) => (byte)Math.Clamp(Math.Round(x), 0, 255);
        return new(C(r), C(g), C(b));
    }

    /// <summary>Blends colors with linear interpolation across evenly spaced stops; <paramref name="t"/> is 0..1.</summary>
    public static RgbColor Lerp(IReadOnlyList<RgbColor> stops, double t)
    {
        if (stops.Count == 0) return default;
        if (stops.Count == 1) return stops[0];
        var pos = Math.Clamp(t, 0, 1) * (stops.Count - 1);
        var i = Math.Min((int)pos, stops.Count - 2);
        var f = pos - i;
        static byte Mix(byte a, byte b, double f) => (byte)Math.Round(a + (b - a) * f);
        return new(Mix(stops[i].R, stops[i + 1].R, f), Mix(stops[i].G, stops[i + 1].G, f), Mix(stops[i].B, stops[i + 1].B, f));
    }

    /// <summary>Scales color saturation around the luminance; 1 keeps the color, 0 gives gray, above 1 boosts.</summary>
    public static RgbColor Saturate(RgbColor c, double factor)
    {
        if (Math.Abs(factor - 1) < 0.01) return c;
        var gray = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        static byte C(double x) => (byte)Math.Clamp(Math.Round(x), 0, 255);
        return new(C(gray + (c.R - gray) * factor), C(gray + (c.G - gray) * factor), C(gray + (c.B - gray) * factor));
    }
}
