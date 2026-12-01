using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using LiLO.Core.Devices;
using LiLO.Core.Effects;
using LiLO.Core.Gauges;
using LiLO.Core.Presets;
using LiLO.Core.Scenes;

namespace LiLO.App.Services;

/// <summary>Builds frozen brushes that visualise lamp colors in lists.</summary>
public static class Swatches
{
    public static Color ToColor(RgbColor c) => Color.FromRgb(c.R, c.G, c.B);

    public static RgbColor FromColor(Color c) => new(c.R, c.G, c.B);

    public static Brush Solid(RgbColor c)
    {
        var b = new SolidColorBrush(ToColor(c));
        b.Freeze();
        return b;
    }

    public static Brush Gradient(IReadOnlyList<(double Offset, RgbColor Color)> stops)
    {
        if (stops.Count == 0) return Brushes.Transparent;
        if (stops.Count == 1) return Solid(stops[0].Color);
        var b = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
        foreach (var (offset, color) in stops) b.GradientStops.Add(new GradientStop(ToColor(color), Math.Clamp(offset, 0, 1)));
        b.Freeze();
        return b;
    }

    public static RgbColor? Of(LightState s) => s.Rgb ?? (s.ColorTemperature is { } k ? ColorParser.FromKelvin(k) : null);

    public static Brush OfPreset(LightPreset p) => Of(p.State) is { } c ? Solid(c) : Brushes.Gray;

    public static Brush OfFlow(ColorFlow f)
    {
        var colors = f.Steps
            .Where(s => s.Kind != FlowStepKind.Pause)
            .Select(s => s.Kind == FlowStepKind.Color ? RgbColor.FromInt(s.Value) : s.Kind == FlowStepKind.Off ? new RgbColor(0, 0, 0) : ColorParser.FromKelvin(s.Value))
            .ToList();
        return Gradient(colors.Select((c, i) => (colors.Count == 1 ? 0 : i / (double)(colors.Count - 1), c)).ToList());
    }

    public static Brush OfGauge(GaugeRule g) =>
        Gradient(g.Stops.OrderBy(s => s.Position).Select(s => (s.Position, s.Selection is { } choice ? LightSelection.Preview(choice) : s.Color)).ToList());
}

/// <summary>LightPreset, ColorFlow or a color text to a brush for list swatches.</summary>
public sealed class SwatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        LightPreset p => Swatches.OfPreset(p),
        ColorFlow f => Swatches.OfFlow(f),
        RgbColor c => Swatches.Solid(c),
        string text when ColorParser.TryParse(text, out var c) => Swatches.Solid(c),
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>One brush per lamp in a scene, for the dots shown next to its name.</summary>
public sealed class SceneSwatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Scene s
            ? s.DeviceStates.Values.Select(st => Swatches.Of(st) is { } c ? Swatches.Solid(c) : Brushes.Gray).ToList()
            : Array.Empty<Brush>();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
