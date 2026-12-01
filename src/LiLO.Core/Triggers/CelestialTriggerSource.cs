using CosineKitty;
using LiLO.Core.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LiLO.Core.Triggers;

public sealed class CelestialTriggerSource : ITriggerSource
{
    private readonly ConfigurationContext _config;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private static readonly (string State, Body Body, Direction Direction)[] Events =
    [
        ("sunrise", Body.Sun, Direction.Rise),
        ("sunset", Body.Sun, Direction.Set),
        ("moonrise", Body.Moon, Direction.Rise),
        ("moonset", Body.Moon, Direction.Set),
    ];

    public CelestialTriggerSource(ConfigurationContext config, TimeProvider? time = null, ILogger<CelestialTriggerSource>? logger = null)
    {
        _config = config;
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    public string Name => "Sonne und Mond";

    public static IEnumerable<(string State, DateTimeOffset Time)> GetEvents(
        double latitude, double longitude, DateTimeOffset from, DateTimeOffset to)
    {
        if (!double.IsFinite(latitude) || latitude is < -90 or > 90 ||
            !double.IsFinite(longitude) || longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(latitude), "Ungültige Standortkoordinaten.");
        if (to <= from) yield break;

        var observer = new Observer(latitude, longitude, 0);
        foreach (var e in Events)
        {
            for (var start = from; start < to;)
            {
                var end = start.AddDays(Math.Min((to - start).TotalDays, 2));
                var result = Astronomy.SearchRiseSet(e.Body, observer, e.Direction,
                    new AstroTime(start.UtcDateTime), (end - start).TotalDays + 0.001, 0);
                if (result is null) { start = end; continue; }
                var at = new DateTimeOffset(result.ToUtcDateTime());
                if (at > end) { start = end; continue; }
                if (at > from) yield return (e.State, at);
                start = at.AddSeconds(1);
            }
        }
    }

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        var last = _time.GetUtcNow();
        (double?, double?) location = (null, null);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), _time);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            var now = _time.GetUtcNow();
            var settings = _config.Current.Settings;
            var current = (settings.Latitude, settings.Longitude);
            if (current != location || now < last || now - last > TimeSpan.FromMinutes(5))
            {
                location = current;
                last = now;
                continue;
            }
            if (current is (double lat, double lon))
            {
                if (double.IsFinite(lat) && lat is >= -90 and <= 90 && double.IsFinite(lon) && lon is >= -180 and <= 180)
                {
                    foreach (var item in GetEvents(lat, lon, last, now).OrderBy(e => e.Time))
                        await publish(TriggerEvent.Create("celestial", ("state", item.State))).ConfigureAwait(false);
                }
                else _logger.LogWarning("Ungültige Standortkoordinaten für Sonne und Mond.");
            }
            last = now;
        }
    }
}
