using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Yeelight.Core.Devices;
using Yeelight.Core.Effects;
using Yeelight.Core.Scenes;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.App.Views;

public sealed record RuleEditorContext(IReadOnlyList<DeviceInfo> Devices, IReadOnlyList<Scene> Scenes, IReadOnlyList<ColorFlow> Flows);

public partial class RuleEditWindow : Window
{
    /// <summary>Trigger types offered in the editor: key, label, parameter label (null = none).</summary>
    public static readonly (string Key, string Label, string? Param)[] TriggerKinds =
    [
        ("network-offline", "Internet weg", null),
        ("network-online", "Internet wieder da", null),
        ("cpu", "CPU-Last über Schwelle", "Schwelle in %"),
        ("ram", "RAM-Belegung über Schwelle", "Schwelle in %"),
        ("process", "Programm gestartet", "Programmname (ohne .exe)"),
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
            w.ParamBox.Text = existing.Type switch
            {
                "cpu" or "ram" => existing.Threshold.ToString(CultureInfo.InvariantCulture),
                "process" => existing.Match.GetValueOrDefault("name", ""),
                _ => "",
            };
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

    public static string KeyOf(TriggerRule r) =>
        r.Type == "network" ? $"network-{r.Match.GetValueOrDefault("state", "offline")}" : r.Type;

    private string SelectedKind => TypeBox.SelectedValue as string ?? "network-offline";

    private void Type_Changed(object sender, SelectionChangedEventArgs e)
    {
        var param = TriggerKinds.FirstOrDefault(k => k.Key == SelectedKind).Param;
        ParamLabel.Text = param ?? "";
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
            var kind = SelectedKind;
            var rule = new TriggerRule { Id = _id, Name = name, Enabled = _enabled, Type = kind, Action = action, CooldownSeconds = cooldown };
            switch (kind)
            {
                case "network-offline":
                case "network-online":
                    rule = rule with { Type = "network", Match = new() { ["state"] = kind["network-".Length..] } };
                    break;
                case "cpu":
                case "ram":
                    if (!int.TryParse(ParamBox.Text, out var th) || th is < 1 or > 100) { Warn("Schwelle muss 1–100 sein."); return; }
                    rule = rule with { Threshold = th };
                    break;
                case "process":
                    var proc = ParamBox.Text.Trim();
                    if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) proc = proc[..^4];
                    if (proc.Length == 0) { Warn("Bitte einen Programmnamen angeben."); return; }
                    rule = rule with { Match = new() { ["name"] = proc } };
                    break;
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

    private void Warn(string message) => MessageBox.Show(this, message, "Yeelight Control");
}
