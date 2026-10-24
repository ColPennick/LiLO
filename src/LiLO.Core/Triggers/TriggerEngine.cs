using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LiLO.Core.Effects;
using LiLO.Core.Persistence;

namespace LiLO.Core.Triggers;

public sealed record TriggerEvent(string Type, IReadOnlyDictionary<string, string> Data)
{
    public static TriggerEvent Create(string type, params (string Key, string Value)[] data) =>
        new(type, data.ToDictionary(d => d.Key, d => d.Value));
}

/// <summary>IF part of a rule: event type plus required key/value pairs.</summary>
public sealed record TriggerRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Enabled { get; init; } = true;
    public required string Type { get; init; }
    public Dictionary<string, string> Match { get; init; } = new();
    public int CooldownSeconds { get; init; } = 5;

    /// <summary>For numeric events (cpu, ram): fires when the event value reaches this percentage.</summary>
    public int Threshold { get; init; }

    /// <summary>With a threshold: fire when the value is at or below it (e.g. battery low) instead of at or above.</summary>
    public bool Below { get; init; }
    public LightAction Action { get; init; } = new();

    public bool Matches(TriggerEvent e) =>
        Enabled
        && string.Equals(Type, e.Type, StringComparison.OrdinalIgnoreCase)
        && (Threshold <= 0 || (e.Data.TryGetValue("value", out var val) && double.TryParse(val, System.Globalization.CultureInfo.InvariantCulture, out var num) && (Below ? num <= Threshold : num >= Threshold)))
        && Match.All(m => e.Data.TryGetValue(m.Key, out var v) && string.Equals(v, m.Value, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Plugin point: Discord, mail, CPU/RAM monitors, process watchers, ... each publish events.</summary>
public interface ITriggerSource
{
    string Name { get; }
    Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct);
}

public sealed class TriggerEngine
{
    private readonly ConfigurationContext _config;
    private readonly IActionExecutor _executor;
    private readonly IReadOnlyList<ITriggerSource> _sources;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<string, DateTimeOffset> _lastFired = new();
    private readonly object _gate = new();

    public TriggerEngine(ConfigurationContext config, IActionExecutor executor, IEnumerable<ITriggerSource> sources,
        TimeProvider? time = null, ILogger<TriggerEngine>? logger = null)
    {
        _config = config;
        _executor = executor;
        _sources = sources.ToList();
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public Task RunAsync(CancellationToken ct) =>
        Task.WhenAll(_sources.Select(s => RunSourceAsync(s, ct)));

    private async Task RunSourceAsync(ITriggerSource source, CancellationToken ct)
    {
        try { await source.RunAsync(e => HandleAsync(e, ct), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Trigger source {Source} stopped", source.Name);
        }
    }

    public async Task HandleAsync(TriggerEvent e, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        foreach (var rule in _config.Current.TriggerRules.Where(r => r.Matches(e)))
        {
            lock (_gate)
            {
                if (_lastFired.TryGetValue(rule.Id, out var last) && now - last < TimeSpan.FromSeconds(rule.CooldownSeconds)) continue;
                _lastFired[rule.Id] = now;
            }
            LiLO.Core.Activity.ActivityHub.Report(LiLO.Core.Activity.ActivityKind.Trigger, $"Trigger „{rule.Name}“");
            try { await _executor.ExecuteAsync(rule.Action, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Trigger '{Rule}' failed", rule.Name);
            }
        }
    }
}

/// <summary>Publishes type "network" with state=online|offline when connectivity changes.</summary>
public sealed class NetworkAvailabilityTriggerSource : ITriggerSource
{
    public string Name => "Network";

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        void Handler(object? s, NetworkAvailabilityEventArgs e) =>
            _ = publish(TriggerEvent.Create("network", ("state", e.IsAvailable ? "online" : "offline")));

        NetworkChange.NetworkAvailabilityChanged += Handler;
        try { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally { NetworkChange.NetworkAvailabilityChanged -= Handler; }
    }
}

