using Yeelight.App.Views;
using Yeelight.Core.Effects;
using Yeelight.Core.Scenes;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.App.Services;

/// <summary>Row shown in the trigger and scheduler lists.</summary>
public sealed record RuleRow(object Source, string Name, bool Enabled, string When, string Then)
{
    public string Title => Enabled ? Name : $"{Name} (aus)";
    public string ToggleLabel => Enabled ? "Ausschalten" : "Einschalten";
}

public static class RuleDescriber
{
    public static RuleRow Describe(TriggerRule r, IReadOnlyList<Scene> scenes) =>
        new(r, r.Name, r.Enabled, When(r), Then(r.Action, scenes));

    public static RuleRow Describe(ScheduleRule r, IReadOnlyList<Scene> scenes)
    {
        var days = r.Days.Count == 0 ? "täglich" : string.Join(", ", r.Days.Select(d => System.Globalization.CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.GetAbbreviatedDayName(d)));
        return new(r, r.Name, r.Enabled, $"{r.Time:HH\\:mm} Uhr, {days}", Then(r.Action, scenes));
    }

    public static RuleRow Describe(Yeelight.Core.Gauges.GaugeRule g)
    {
        var m = Yeelight.Core.Gauges.MetricCatalog.All.FirstOrDefault(x => x.Key == g.Metric);
        var colors = string.Join(" → ", g.Stops.OrderBy(s => s.Position).Select(s => s.Color.ToHex()));
        var range = $"{g.Min:0.##}–{g.Max:0.##} {m?.Unit}";
        return new(g, g.Name, g.Enabled, $"{m?.Label ?? g.Metric} ({range})", $"Farbverlauf {colors}, alle {g.IntervalSeconds} s");
    }

    private static string When(TriggerRule r)
    {
        var kind = RuleEditWindow.TriggerKinds.First(k => k.Key == RuleEditWindow.KeyOf(r));
        if (kind.Param is null) return kind.Label;
        return kind.Param.StartsWith("num:")
            ? $"{kind.Label}: {r.Threshold}{(kind.Type == "idle" ? " min" : " %")}"
            : $"{kind.Label}: {r.Match.GetValueOrDefault("name")}";
    }

    private static string Then(LightAction a, IReadOnlyList<Scene> scenes)
    {
        var target = a.Target.DeviceIds.Count == 0 ? "alle Lampen" : "ausgewählte Lampe";
        if (a.SceneId is not null) return $"Szene „{scenes.FirstOrDefault(s => s.Id == a.SceneId)?.Name ?? "?"}“ laden";
        if (a.FlowName is not null) return $"Animation „{a.FlowName}“ ({target})";
        if (a.Effect != EffectKind.None) return $"{(a.Effect == EffectKind.Blink ? "Blinken" : "Pulsieren")} {a.EffectColor.ToHex()} ×{a.EffectCount} ({target})";
        if (a.State is { } s)
        {
            if (s.Power == false) return $"Ausschalten ({target})";
            if (s.Rgb is { } c) return $"Farbe {c.ToHex()} ({target})";
            if (s.ColorTemperature is { } k) return $"{k} K ({target})";
            return $"Einschalten ({target})";
        }
        return "–";
    }
}
