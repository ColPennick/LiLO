using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LiLO.Core.Devices;
using LiLO.Core.Effects;
using LiLO.Core.Scenes;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;

namespace LiLO.App.Views;

public sealed record RuleEditorContext(IReadOnlyList<DeviceInfo> Devices, IReadOnlyList<Scene> Scenes, IReadOnlyList<ColorFlow> Flows);

public partial class RuleEditWindow : Window
{
    /// <summary>Trigger kinds offered in the editor. Param: "num:label" = threshold, "text:label" = text match, null = none.</summary>
    public static readonly (string Key, string Label, string? Param, string Type, string? State, bool Below)[] TriggerKinds =
    [
        ("network-offline", "Internet weg", null, "network", "offline", false),
        ("network-online", "Internet wieder da", null, "network", "online", false),
        ("cpu", "CPU-Last über Schwelle", "num:Schwelle in %", "cpu", null, false),
        ("ram", "RAM-Belegung über Schwelle", "num:Schwelle in %", "ram", null, false),
        ("disk", "Systemlaufwerk voll über Schwelle", "num:Schwelle in %", "disk", null, false),
        ("battery-low", "Akku unter Schwelle", "num:Schwelle in %", "battery", null, true),
        ("power-battery", "Auf Akkubetrieb gewechselt", null, "power", "battery", false),
        ("power-ac", "Netzteil angeschlossen", null, "power", "ac", false),
        ("session-locked", "Windows gesperrt", null, "session", "locked", false),
        ("session-unlocked", "Windows entsperrt", null, "session", "unlocked", false),
        ("system-resume", "Aus Standby aufgewacht", null, "system", "resume", false),
        ("idle", "Inaktiv seit Schwelle", "num:Minuten ohne Eingabe", "idle", null, false),
        ("idle-return", "Nach Inaktivität zurück", null, "idle-return", null, false),
        ("process", "Programm gestartet", "text:Programmname (ohne .exe)", "process", null, false),
        ("process-stopped", "Programm beendet", "text:Programmname (ohne .exe)", "process-stopped", null, false),
        ("download", "Download abgeschlossen", null, "download", null, false),
        ("sunrise", "Sonnenaufgang", null, "celestial", "sunrise", false),
        ("sunset", "Sonnenuntergang", null, "celestial", "sunset", false),
        ("moonrise", "Mondaufgang", null, "celestial", "moonrise", false),
        ("moonset", "Monduntergang", null, "celestial", "moonset", false),
    ];

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    private static readonly string[] DayNames = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    private readonly bool _isTrigger;
    private readonly string _id;
    private readonly bool _enabled;
    private readonly List<CheckBox> _dayBoxes = new();

    private RuleEditWindow(bool isTrigger, RuleEditorContext ctx, string? id, string? name, bool enabled, LightAction? action)
    {
        InitializeComponent();
        _isTrigger = isTrigger;
        _id = id ?? Guid.NewGuid().ToString("N");
        _enabled = enabled;
        Title = isTrigger ? "Trigger bearbeiten" : "Zeitplan bearbeiten";
        NameBox.Text = name ?? "";
        TriggerPanel.Visibility = isTrigger ? Visibility.Visible : Visibility.Collapsed;
        SchedulePanel.Visibility = isTrigger ? Visibility.Collapsed : Visibility.Visible;
        Action.Initialize(ctx.Devices, ctx.Scenes, ctx.Flows, action);
    }

    public TriggerRule? TriggerResult { get; private set; }
    public ScheduleRule? ScheduleResult { get; private set; }

    public static RuleEditWindow ForTrigger(RuleEditorContext ctx, TriggerRule? existing)
    {
        var w = new RuleEditWindow(true, ctx, existing?.Id, existing?.Name, existing?.Enabled ?? true, existing?.Action);
        w.TypeBox.ItemsSource = TriggerKinds.Select(k => new KeyValuePair<string, string>(k.Key, k.Label)).ToList();
        w.TypeBox.SelectedValue = existing is null ? "network-offline" : KeyOf(existing);
        w.CooldownBox.Text = (existing?.CooldownSeconds ?? 60).ToString(CultureInfo.InvariantCulture);
        if (existing is not null)
        {
            var param = TriggerKinds.First(k => k.Key == KeyOf(existing)).Param;
            w.ParamBox.Text = param switch
            {
                not null when param.StartsWith("num:") => existing.Threshold.ToString(CultureInfo.InvariantCulture),
                not null => existing.Match.GetValueOrDefault("name", ""),
                _ => "",
            };
        }
        return w;
    }

    public static RuleEditWindow ForSchedule(RuleEditorContext ctx, ScheduleRule? existing)
    {
        var w = new RuleEditWindow(false, ctx, existing?.Id, existing?.Name, existing?.Enabled ?? true, existing?.Action);
        w.TimeBox.Text = (existing?.Time ?? new TimeOnly(20, 0)).ToString("HH:mm", CultureInfo.InvariantCulture);
        for (var i = 0; i < Week.Length; i++)
        {
            var cb = new CheckBox { Content = DayNames[i], Margin = new Thickness(0, 0, 8, 0), IsChecked = existing?.Days.Contains(Week[i]) ?? false };
            w._dayBoxes.Add(cb);
            w.DaysPanel.Children.Add(cb);
        }
        return w;
    }

    public static string KeyOf(TriggerRule r)
    {
        var state = r.Match.GetValueOrDefault("state");
        return (TriggerKinds.FirstOrDefault(k => k.Type == r.Type && k.State == state && k.Below == r.Below).Key
            ?? TriggerKinds.FirstOrDefault(k => k.Type == r.Type).Key) ?? r.Type;
    }

    private string SelectedKind => TypeBox.SelectedValue as string ?? "network-offline";

    private void Type_Changed(object sender, SelectionChangedEventArgs e)
    {
        var param = TriggerKinds.FirstOrDefault(k => k.Key == SelectedKind).Param;
        ParamLabel.Text = param?[(param.IndexOf(':') + 1)..] ?? "";
        ParamLabel.Visibility = ParamBox.Visibility = param is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { Warn("Bitte einen Namen angeben."); return; }
        var action = Action.Build(out var error);
        if (action is null) { Warn(error!); return; }

        if (_isTrigger)
        {
            if (!int.TryParse(CooldownBox.Text, out var cooldown) || cooldown < 0) { Warn("Ungültige Pause."); return; }
            var kind = TriggerKinds.First(k => k.Key == SelectedKind);
            var rule = new TriggerRule { Id = _id, Name = name, Enabled = _enabled, Type = kind.Type, Action = action, CooldownSeconds = cooldown, Below = kind.Below };
            if (kind.State is not null) rule = rule with { Match = new() { ["state"] = kind.State } };
            if (kind.Param is { } p && p.StartsWith("num:"))
            {
                var max = kind.Type == "idle" ? 1440 : 100;
                if (!int.TryParse(ParamBox.Text, out var th) || th < 1 || th > max) { Warn($"Wert muss 1–{max} sein."); return; }
                rule = rule with { Threshold = th };
            }
            else if (kind.Param is not null)
            {
                var proc = ParamBox.Text.Trim();
                if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) proc = proc[..^4];
                if (proc.Length == 0) { Warn("Bitte einen Programmnamen angeben."); return; }
                rule = rule with { Match = new() { ["name"] = proc } };
            }
            TriggerResult = rule;
        }
        else
        {
            if (!TimeOnly.TryParseExact(TimeBox.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            {
                Warn("Uhrzeit im Format HH:mm angeben.");
                return;
            }
            ScheduleResult = new ScheduleRule
            {
                Id = _id,
                Name = name,
                Enabled = _enabled,
                Time = time,
                Action = action,
                Days = Week.Where((_, i) => _dayBoxes[i].IsChecked == true).ToList(),
            };
        }
        DialogResult = true;
    }

    private void Warn(string message) => MessageBox.Show(this, message, "LiLO");
}
