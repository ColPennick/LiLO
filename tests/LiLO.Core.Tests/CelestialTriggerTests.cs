using LiLO.Core.Triggers;

namespace LiLO.Core.Tests;

public class CelestialTriggerTests
{
    [Fact]
    public void BerlinEventsAndShortIntervalUseUtcInstants()
    {
        var start = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.FromHours(2));
        var events = CelestialTriggerSource.GetEvents(52.52, 13.405, start, start.AddDays(1)).ToList();
        var sunrise = Assert.Single(events, e => e.State == "sunrise").Time;
        var sunset = Assert.Single(events, e => e.State == "sunset").Time;
        Assert.InRange(sunrise, start.AddHours(4).AddMinutes(45), start.AddHours(4).AddMinutes(53));
        Assert.InRange(sunset, start.AddHours(21).AddMinutes(15), start.AddHours(21).AddMinutes(23));
        Assert.Single(events, e => e.State == "moonrise");
        Assert.Single(events, e => e.State == "moonset");
        Assert.Single(CelestialTriggerSource.GetEvents(52.52, 13.405, sunrise.AddSeconds(-10), sunrise.AddSeconds(10)),
            e => e.State == "sunrise");
    }

    [Fact]
    public void PolarDayHasNoSunriseOrSunset()
    {
        var start = new DateTimeOffset(2025, 6, 21, 0, 0, 0, TimeSpan.Zero);
        Assert.DoesNotContain(CelestialTriggerSource.GetEvents(69.65, 18.96, start, start.AddDays(1)),
            e => e.State is "sunrise" or "sunset");
    }
}
