using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LiLO.Core.Effects;
using LiLO.Core.Persistence;

namespace LiLO.Core.Scheduling;

public sealed record ScheduleRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool Enabled { get; init; } = true;
    public TimeOnly Time { get; init; }

    /// <summary>Empty means every day.</summary>
    public List<DayOfWeek> Days { get; init; } = new();
    public LightAction Action { get; init; } = new();
}

public sealed class SchedulerService
{
    private readonly ConfigurationContext _config;
    private readonly IActionExecutor _executor;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public SchedulerService(ConfigurationContext config, IActionExecutor executor, TimeProvider? time = null, ILogger<SchedulerService>? logger = null)
    {
        _config = config;
        _executor = executor;
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Rules that became due in the interval (from, to] in local time.</summary>
    public static IEnumerable<ScheduleRule> GetDue(IEnumerable<ScheduleRule> rules, DateTime from, DateTime to)
    {
        var list = rules.Where(r => r.Enabled).ToList();
        for (var day = from.Date; day <= to.Date; day = day.AddDays(1))
        {
            foreach (var rule in list)
            {
                if (rule.Days.Count > 0 && !rule.Days.Contains(day.DayOfWeek)) continue;
                var at = day + rule.Time.ToTimeSpan();
                if (at > from && at <= to) yield return rule;
            }
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var last = _time.GetLocalNow().DateTime;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), _time);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var now = _time.GetLocalNow().DateTime;
            // A backwards clock change (DST, manual) must not re-fire rules.
            if (now < last) { last = now; continue; }

            foreach (var rule in GetDue(_config.Current.ScheduleRules, last, now))
            {
                _logger.LogInformation("Schedule '{Rule}' fired", rule.Name);
                LiLO.Core.Activity.ActivityHub.Report(LiLO.Core.Activity.ActivityKind.Schedule, $"Zeitplan „{rule.Name}“");
                try { await _executor.ExecuteAsync(rule.Action, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Schedule '{Rule}' failed", rule.Name);
                }
            }
            last = now;
        }
    }
}
