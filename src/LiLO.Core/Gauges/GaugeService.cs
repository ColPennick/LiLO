using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LiLO.Core.Devices;
using LiLO.Core.Persistence;
using LiLO.Core.Scenes;

namespace LiLO.Core.Gauges;

public sealed record ColorStop(double Position, RgbColor Color)
{
    public LightState? Selection { get; init; }
}

/// <summary>Maps a system metric continuously onto a color gradient shown on the lamp.</summary>
public sealed record GaugeRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Enabled { get; init; }
    public string Metric { get; init; } = "cpu";

    /// <summary>Metric values at the start and end of the gradient. Min greater than Max inverts the mapping.</summary>
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public List<ColorStop> Stops { get; init; } = DefaultStops();
    public int Brightness { get; init; } = 100;

    /// <summary>Empty = all lamps.</summary>
    public string DeviceId { get; init; } = "";
    public int IntervalSeconds { get; init; } = 3;

    public static List<ColorStop> DefaultStops() =>
    [
        new(0, new RgbColor(0, 255, 0)),
        new(0.5, new RgbColor(255, 200, 0)),
        new(1, new RgbColor(255, 0, 0)),
    ];

    public RgbColor ColorFor(double value) => GaugeMath.Evaluate(Stops, GaugeMath.Normalize(value, Min, Max));
}

public static class GaugeMath
{
    public static double Normalize(double value, double min, double max) =>
        min == max ? 0 : Math.Clamp((value - min) / (max - min), 0, 1);

    public static RgbColor Evaluate(IReadOnlyList<ColorStop> stops, double t)
    {
        if (stops.Count == 0) return new RgbColor(255, 255, 255);
        var s = stops.OrderBy(x => x.Position).ToList();
        if (t <= s[0].Position) return s[0].Color;
        for (var i = 1; i < s.Count; i++)
        {
            if (t > s[i].Position) continue;
            var (a, b) = (s[i - 1], s[i]);
            var f = b.Position == a.Position ? 1 : (t - a.Position) / (b.Position - a.Position);
            byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * f);
            return new RgbColor(L(a.Color.R, b.Color.R), L(a.Color.G, b.Color.G), L(a.Color.B, b.Color.B));
        }

        return s[^1].Color;
    }

    public static LightState EvaluateSelection(IReadOnlyList<ColorStop> stops, double t)
    {
        if (stops.Count == 0) return LightSelection.Rgb(new RgbColor(255, 255, 255));
        var sorted = stops.OrderBy(s => s.Position).ToList();
        static LightState Selection(ColorStop s) => s.Selection ?? LightSelection.Rgb(s.Color);
        if (t <= sorted[0].Position) return Selection(sorted[0]);
        for (var i = 1; i < sorted.Count; i++)
        {
            if (t > sorted[i].Position) continue;
            var a = sorted[i - 1];
            var b = sorted[i];
            var f = b.Position == a.Position ? 1 : (t - a.Position) / (b.Position - a.Position);
            return LightSelection.Interpolate(Selection(a), Selection(b), f);
        }
        return Selection(sorted[^1]);
    }
}

/// <summary>
/// Runs the single enabled gauge: samples its metric and sends one set_rgb per interval
/// (stays well under the 60 commands/minute limit). The lamp state from before is restored on stop.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class GaugeService
{
    private readonly ConfigurationContext _config;
    private readonly IDeviceRegistry _registry;
    private readonly ILogger _logger;
    private readonly MetricSampler _sampler = new();

    public GaugeService(ConfigurationContext config, IDeviceRegistry registry, ILogger<GaugeService>? logger = null)
    {
        _config = config;
        _registry = registry;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Latest value per rule id (null = metric unavailable).</summary>
    public event Action<string, double?>? Sampled;

    public async Task RunAsync(CancellationToken ct)
    {
        Active? active = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var rule = _config.Current.Gauges.FirstOrDefault(g => g.Enabled);
                if (active is not null && rule?.Id != active.Rule.Id)
                {
                    await StopAsync(active).ConfigureAwait(false);
                    active = null;
                }
                if (rule is null) continue;

                active ??= await StartAsync(rule, ct).ConfigureAwait(false);
                active.Rule = rule;

                var now = Environment.TickCount64;
                var extended = rule.Stops.Any(s => s.Selection is { } choice
                    && (choice.Power == false || choice.ColorTemperature is not null || (choice.Brightness ?? 100) != 100));
                var interval = Math.Max(extended ? 3 : 2, rule.IntervalSeconds);
                if (now - active.LastSent < interval * 1000L - 200) continue;

                var value = _sampler.Read(rule.Metric);
                Sampled?.Invoke(rule.Id, value);
                if (value is null) continue;

                if (extended)
                {
                    var selection = GaugeMath.EvaluateSelection(rule.Stops, GaugeMath.Normalize(value.Value, rule.Min, rule.Max));
                    if (selection.Power != false)
                        selection = selection with { Brightness = Math.Clamp((int)Math.Round((selection.Brightness ?? 100) * Math.Clamp(rule.Brightness, 1, 100) / 100.0), 1, 100) };
                    if (selection == active.LastSelection) continue;
                    var previous = active.LastSelection;
                    active.LastSent = now;
                    active.LastSelection = selection;
                    active.LastColor = null;
                    await SendAsync(active, async d =>
                    {
                        if (selection.Power == false)
                        {
                            if (previous?.Power != false) await d.SetPowerAsync(false, null, ct).ConfigureAwait(false);
                            return;
                        }
                        if (previous?.Power == false) await d.SetPowerAsync(true, null, ct).ConfigureAwait(false);
                        if (selection.ColorTemperature is { } kelvin && (previous?.ColorTemperature != kelvin || previous?.Power == false))
                            await d.SetColorTemperatureAsync(kelvin, TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
                        else if (selection.Rgb is { } rgb && (previous?.Rgb != rgb || previous?.Power == false))
                            await d.SetRgbAsync(rgb, TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
                        if (previous?.Brightness != selection.Brightness || previous?.Power == false)
                            await d.SetBrightnessAsync(selection.Brightness ?? 100, TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    continue;
                }
                if (active.LastSelection is { } previousSelection)
                    await SendAsync(active, async d =>
                    {
                        if (previousSelection.Power == false) await d.SetPowerAsync(true, null, ct).ConfigureAwait(false);
                        if (previousSelection.Brightness != rule.Brightness) await d.SetBrightnessAsync(Math.Clamp(rule.Brightness, 1, 100), null, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                active.LastSelection = null;
                var color = rule.ColorFor(value.Value);
                if (active.LastColor is { } last && Distance(last, color) < 4) continue;
                active.LastSent = now;
                active.LastColor = color;
                await SendAsync(active, d => d.SetRgbAsync(color, TimeSpan.FromSeconds(interval), ct)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (active is not null) await StopAsync(active).ConfigureAwait(false);
        }
    }

    private static int Distance(RgbColor a, RgbColor b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private async Task<Active> StartAsync(GaugeRule rule, CancellationToken ct)
    {
        var target = new DeviceTarget { DeviceIds = rule.DeviceId.Length == 0 ? _registry.Devices.Select(d => d.Id).ToList() : [rule.DeviceId] };
        var saved = new Dictionary<ILightDevice, LightState>();
        foreach (var d in _registry.Resolve(target))
        {
            try
            {
                saved[d] = (await d.GetStateAsync(ct).ConfigureAwait(false)).ToLightState();
                await d.SetPowerAsync(true, TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false);
                await d.SetBrightnessAsync(Math.Clamp(rule.Brightness, 1, 100), null, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Gauge '{Rule}': lamp not reachable", rule.Name);
            }
        }
        return new Active(rule, saved);
    }

    private async Task StopAsync(Active a)
    {
        foreach (var (device, state) in a.Saved)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await device.ApplyAsync(state, TimeSpan.FromMilliseconds(500), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "Gauge restore failed"); }
        }
    }

    private async Task SendAsync(Active a, Func<ILightDevice, Task> send)
    {
        await Task.WhenAll(a.Saved.Keys.Select(async d =>
        {
            try { await send(d).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogDebug(ex, "Gauge send failed"); }
        })).ConfigureAwait(false);
    }

    private sealed class Active
    {
        public Active(GaugeRule rule, Dictionary<ILightDevice, LightState> saved) { Rule = rule; Saved = saved; }
        public GaugeRule Rule { get; set; }
        public Dictionary<ILightDevice, LightState> Saved { get; }
        public long LastSent { get; set; }
        public RgbColor? LastColor { get; set; }
        public LightState? LastSelection { get; set; }
    }
}
