using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LiLO.Core.Devices;
using LiLO.Core.Gauges;

namespace LiLO.App.Views;

public partial class GaugeEditWindow : Window
{
    private sealed class StopRow : System.ComponentModel.INotifyPropertyChanged
    {
        private LightState _selection = LightSelection.Rgb(new RgbColor(255, 255, 255));
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public double Position { get; set; }
        public LightState Selection
        {
            get => _selection;
            set { _selection = value; PropertyChanged?.Invoke(this, new(nameof(Description))); PropertyChanged?.Invoke(this, new(nameof(Preview))); }
        }
        public string Description => LightSelection.Describe(Selection);
        public System.Windows.Media.Brush Preview => LiLO.App.Services.Swatches.Solid(LightSelection.Preview(Selection));
    }

    private sealed record DeviceChoice(string Id, string Name);

    private readonly ObservableCollection<StopRow> _stops = new();
    private readonly GaugeRule? _existing;
    private bool _loading = true;

    public GaugeRule? Result { get; private set; }

    public GaugeEditWindow(IReadOnlyList<DeviceInfo> devices, GaugeRule? existing)
    {
        InitializeComponent();
        _existing = existing;
        MetricBox.ItemsSource = MetricCatalog.All;
        DeviceBox.ItemsSource = new[] { new DeviceChoice("", "Alle Lampen") }.Concat(devices.Select(d => new DeviceChoice(d.Id, d.Name))).ToList();
        StopGrid.ItemsSource = _stops;

        var g = existing ?? new GaugeRule { Id = Guid.NewGuid().ToString("N"), Name = "Neue Live-Anzeige", Enabled = false };
        NameBox.Text = g.Name;
        MetricBox.SelectedItem = MetricCatalog.All.FirstOrDefault(m => m.Key == g.Metric) ?? MetricCatalog.All[0];
        DeviceBox.SelectedItem = ((IEnumerable<DeviceChoice>)DeviceBox.ItemsSource).FirstOrDefault(d => d.Id == g.DeviceId) ?? ((IEnumerable<DeviceChoice>)DeviceBox.ItemsSource).First();
        MinBox.Text = Fmt(g.Min);
        MaxBox.Text = Fmt(g.Max);
        BrightBox.Text = g.Brightness.ToString(CultureInfo.InvariantCulture);
        IntervalBox.Text = g.IntervalSeconds.ToString(CultureInfo.InvariantCulture);
        foreach (var s in g.Stops) _stops.Add(new StopRow { Position = Math.Round(s.Position * 100), Selection = s.Selection ?? LightSelection.Rgb(s.Color) });
        UnitText.Text = ((MetricInfo)MetricBox.SelectedItem).Unit;
        _loading = false;
    }

    private static string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static bool TryNum(string text, out double v) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private void Metric_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MetricBox.SelectedItem is not MetricInfo m) return;
        UnitText.Text = m.Unit;
        if (_loading) return;
        MinBox.Text = Fmt(m.DefaultMin);
        MaxBox.Text = Fmt(m.DefaultMax);
    }

    private void SetStops(params (double Pos, string Color)[] stops)
    {
        _stops.Clear();
        foreach (var (p, c) in stops)
            if (ColorParser.TryParse(c, out var color)) _stops.Add(new StopRow { Position = p, Selection = LightSelection.Rgb(color) });
    }

    private void PresetGreenRed_Click(object sender, RoutedEventArgs e) => SetStops((0, "#00FF00"), (50, "#FFC800"), (100, "#FF0000"));
    private void PresetBlueRed_Click(object sender, RoutedEventArgs e) => SetStops((0, "#0000FF"), (50, "#FF00FF"), (100, "#FF0000"));
    private void PickStop_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not StopRow row) return;
        if (ColorEdit.PickSelection(this, row.Selection) is { } picked) row.Selection = picked;
    }

    private void AddStop_Click(object sender, RoutedEventArgs e) => _stops.Add(new StopRow { Position = 100 });
    private void RemoveStop_Click(object sender, RoutedEventArgs e)
    {
        if (StopGrid.SelectedItem is StopRow r) _stops.Remove(r);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        StopGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { Warn("Bitte einen Namen angeben."); return; }
        if (!TryNum(MinBox.Text, out var min) || !TryNum(MaxBox.Text, out var max) || min == max) { Warn("Anfangs- und Endwert müssen verschiedene Zahlen sein."); return; }
        if (!int.TryParse(BrightBox.Text, out var bright) || bright is < 1 or > 100) { Warn("Helligkeit: 1–100."); return; }
        if (!int.TryParse(IntervalBox.Text, out var interval) || interval is < 2 or > 600) { Warn("Aktualisierung: 2–600 Sekunden (Lampen-Limit: 60 Befehle/Minute)."); return; }
        if (_stops.Count < 2) { Warn("Mindestens zwei Farbstopps nötig."); return; }

        var stops = new List<ColorStop>();
        foreach (var s in _stops)
        {
            stops.Add(new ColorStop(Math.Clamp(s.Position, 0, 100) / 100.0, LightSelection.Preview(s.Selection)) { Selection = s.Selection });
        }

        Result = (_existing ?? new GaugeRule { Id = Guid.NewGuid().ToString("N"), Name = "" }) with
        {
            Name = NameBox.Text.Trim(),
            Metric = ((MetricInfo)MetricBox.SelectedItem).Key,
            DeviceId = ((DeviceChoice)DeviceBox.SelectedItem).Id,
            Min = min,
            Max = max,
            Brightness = bright,
            IntervalSeconds = interval,
            Stops = stops,
        };
        DialogResult = true;
    }

    private void Warn(string msg) => MessageBox.Show(this, msg, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
}
