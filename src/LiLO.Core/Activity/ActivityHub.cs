using LiLO.Core.Devices;

namespace LiLO.Core.Activity;

public enum ActivityKind { Trigger, Schedule, External }

public sealed record ActivityEntry(DateTimeOffset At, ActivityKind Kind, string Text, RgbColor? Color = null);

/// <summary>
/// Process-wide feed of things that change lamps on their own (rules, schedules) or that LiLO did not cause
/// (other clients), so the UI can show what is currently in control.
/// </summary>
public static class ActivityHub
{
    public static event Action<ActivityEntry>? Occurred;

    public static void Report(ActivityKind kind, string text, RgbColor? color = null) =>
        Occurred?.Invoke(new ActivityEntry(DateTimeOffset.Now, kind, text, color));
}
