using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Yeelight.Core.Devices;
using Yeelight.Core.Persistence;
using Yeelight.Core.Scenes;

namespace Yeelight.Core.Gauges;

public sealed record ColorStop(double Position, RgbColor Color);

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
                var interval = Math.Max(2, rule.IntervalSeconds);
                if (now - active.LastSent < interval * 1000L - 200) continue;

                var value = _sampler.Read(rule.Metric);
                Sampled?.Invoke(rule.Id, value);
                if (value is null) continue;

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
    }
}
