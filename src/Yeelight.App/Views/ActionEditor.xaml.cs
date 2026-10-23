using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Yeelight.Core.Devices;
using Yeelight.Core.Effects;
using Yeelight.Core.Scenes;

namespace Yeelight.App.Views;

public partial class ActionEditor : UserControl
{
    private static readonly KeyValuePair<string, string>[] Kinds =
    [
        new("scene", "Szene laden"), new("flow", "Animation starten"), new("color", "Farbe setzen"),
        new("white", "Weißlicht setzen"), new("blink", "Blinken"), new("pulse", "Pulsieren"),
        new("on", "Einschalten"), new("off", "Ausschalten"),
    ];

    public ActionEditor()
    {
        InitializeComponent();
        KindBox.ItemsSource = Kinds;
        KindBox.SelectedIndex = 0;
    }

    public void Initialize(IReadOnlyList<DeviceInfo> devices, IReadOnlyList<Scene> scenes, IReadOnlyList<ColorFlow> flows, LightAction? action)
    {
        TargetBox.ItemsSource = new[] { new KeyValuePair<string, string>("", "Alle Lampen") }
            .Concat(devices.Select(d => new KeyValuePair<string, string>(d.Id, d.Name))).ToList();
        SceneBox.ItemsSource = scenes;
        FlowBox.ItemsSource = flows;
        TargetBox.SelectedIndex = 0;
        if (scenes.Count > 0) SceneBox.SelectedIndex = 0;
        if (flows.Count > 0) FlowBox.SelectedIndex = 0;
        ColorBox.Text = "#FF0000";
        KelvinBox.Text = "2700";
        ExtraBox.Text = "100";

        if (action is not null) Load(action);
        UpdateVisibility();
    }

    private void Load(LightAction a)
    {
        TargetBox.SelectedValue = a.Target.DeviceIds.FirstOrDefault() ?? "";
        if (a.SceneId is not null) { KindBox.SelectedValue = "scene"; SceneBox.SelectedValue = a.SceneId; }
        else if (a.FlowName is not null) { KindBox.SelectedValue = "flow"; FlowBox.SelectedValue = a.FlowName; }
        else if (a.Effect != EffectKind.None)
        {
            KindBox.SelectedValue = a.Effect == EffectKind.Blink ? "blink" : "pulse";
            ColorBox.Text = a.EffectColor.ToHex();
            ExtraBox.Text = a.EffectCount.ToString(CultureInfo.InvariantCulture);
        }
        else if (a.State is { } s)
        {
            if (s.Power == false) KindBox.SelectedValue = "off";
            else if (s.Rgb is { } rgb) { KindBox.SelectedValue = "color"; ColorBox.Text = rgb.ToHex(); }
            else if (s.ColorTemperature is { } k) { KindBox.SelectedValue = "white"; KelvinBox.Text = k.ToString(CultureInfo.InvariantCulture); }
            else KindBox.SelectedValue = "on";
            if (s.Brightness is { } b) ExtraBox.Text = b.ToString(CultureInfo.InvariantCulture);
        }
    }

    private string Kind => KindBox.SelectedValue as string ?? "scene";

    private void Kind_Changed(object sender, SelectionChangedEventArgs e) => UpdateVisibility();

    private void UpdateVisibility()
    {
        if (SceneBox is null || ExtraBox is null) return;
        static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        var k = Kind;
        SceneBox.Visibility = SceneLabel.Visibility = V(k == "scene");
        FlowBox.Visibility = FlowLabel.Visibility = V(k == "flow");
        ColorBox.Visibility = ColorLabel.Visibility = V(k is "color" or "blink" or "pulse");
        KelvinBox.Visibility = KelvinLabel.Visibility = V(k == "white");
        ExtraBox.Visibility = ExtraLabel.Visibility = V(k is "color" or "white" or "blink" or "pulse" or "on");
        TargetBox.IsEnabled = k != "scene";
        ExtraLabel.Text = k is "blink" or "pulse" ? "Anzahl" : "Helligkeit %";
    }

    /// <summary>Returns the configured action, or null (with a message) when the input is invalid.</summary>
    public LightAction? Build(out string? error)
    {
        error = null;
        var id = TargetBox.SelectedValue as string ?? "";
        var target = new DeviceTarget { DeviceIds = id.Length == 0 ? [] : [id] };
        var extra = int.TryParse(ExtraBox.Text, out var n) ? n : -1;
        RgbColor color = default;
        if (Kind is "color" or "blink" or "pulse" && !RgbColor.TryParseHex(ColorBox.Text, out color))
        {
            error = "Ungültige Farbe (Format #RRGGBB).";
            return null;
        }
        if (Kind is "color" or "white" or "on" && extra is < 1 or > 100)
        {
            error = "Helligkeit muss 1–100 sein.";
            return null;
        }

        switch (Kind)
        {
            case "scene":
                if (SceneBox.SelectedValue is not string sid) { error = "Bitte eine Szene wählen (zuerst im Tab Szenen speichern)."; return null; }
                return new LightAction { SceneId = sid };
            case "flow":
                if (FlowBox.SelectedValue is not string fn) { error = "Bitte eine Animation wählen."; return null; }
                return new LightAction { Target = target, FlowName = fn };
            case "color":
                return new LightAction { Target = target, State = new LightState { Power = true, Rgb = color, Brightness = extra } };
            case "white":
                if (!int.TryParse(KelvinBox.Text, out var k) || k is < 1700 or > 6500) { error = "Kelvin muss 1700–6500 sein."; return null; }
                return new LightAction { Target = target, State = new LightState { Power = true, ColorTemperature = k, Brightness = extra } };
            case "on":
                return new LightAction { Target = target, State = new LightState { Power = true, Brightness = extra } };
            case "off":
                return new LightAction { Target = target, State = new LightState { Power = false } };
            default:
                return new LightAction
                {
                    Target = target,
                    Effect = Kind == "blink" ? EffectKind.Blink : EffectKind.Pulse,
                    EffectColor = color,
                    EffectCount = Math.Clamp(extra < 1 ? 3 : extra, 1, 20),
                };
        }
    }
}
