using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LiLO.Core.Devices;
using LiLO.Core.Effects;

namespace LiLO.App.Views;

public sealed class FlowStepRow : System.ComponentModel.INotifyPropertyChanged
{
    private FlowStepKind _kind = FlowStepKind.Color;
    private string _value = "#FF0000";

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public FlowStepKind Kind { get => _kind; set { _kind = value; Changed(); } }
    public int DurationMs { get; set; } = 1000;
    public string Value { get => _value; set { _value = value; Changed(); } }
    public int Brightness { get; set; } = 100;

    public System.Windows.Media.Brush Preview =>
        Kind == FlowStepKind.Color && ColorParser.TryParse(Value, out var c) ? LiLO.App.Services.Swatches.Solid(c)
        : Kind == FlowStepKind.ColorTemperature && int.TryParse(Value, out var k) ? LiLO.App.Services.Swatches.Solid(ColorParser.FromKelvin(k))
        : System.Windows.Media.Brushes.Transparent;

    private void Changed()
    {
        PropertyChanged?.Invoke(this, new(nameof(Preview)));
        PropertyChanged?.Invoke(this, new(nameof(Value)));
        PropertyChanged?.Invoke(this, new(nameof(Kind)));
    }
}

public partial class FlowEditWindow : Window
{
    private readonly ObservableCollection<FlowStepRow> _rows = new();
    private readonly ColorFlow? _existing;

    public FlowEditWindow(ColorFlow? existing)
    {
        InitializeComponent();
        _existing = existing;
        KindColumn.ItemsSource = Enum.GetValues<FlowStepKind>();
        EndBox.ItemsSource = new[] { FlowEndAction.Recover, FlowEndAction.Stay, FlowEndAction.TurnOff };
        EndBox.SelectedItem = existing?.EndAction ?? FlowEndAction.Recover;
        NameBox.Text = existing?.Name ?? "";
        RepeatBox.Text = (existing?.Repeat ?? 0).ToString(CultureInfo.InvariantCulture);
        foreach (var s in existing?.Steps ?? [])
        {
            _rows.Add(new FlowStepRow
            {
                Kind = s.Kind,
                DurationMs = s.DurationMs,
                Value = s.Kind == FlowStepKind.Color ? RgbColor.FromInt(s.Value).ToHex() : s.Value.ToString(CultureInfo.InvariantCulture),
                Brightness = s.Brightness < 1 ? 100 : s.Brightness,
            });
        }
        Grid.ItemsSource = _rows;
    }

    public ColorFlow? Result { get; private set; }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not FlowStepRow row || row.Kind != FlowStepKind.Color) return;
        var initial = ColorParser.TryParse(row.Value, out var c) ? c : new RgbColor(255, 0, 0);
        if (ColorEdit.Pick(this, initial) is { } picked) row.Value = picked.ToHex();
    }

    private void AddStep_Click(object sender, RoutedEventArgs e) => _rows.Add(new FlowStepRow());

    private void RemoveStep_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is FlowStepRow r) _rows.Remove(r);
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (Grid.SelectedItem is not FlowStepRow r) return;
        var i = _rows.IndexOf(r);
        var j = i + delta;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        Grid.SelectedItem = r;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit(DataGridEditingUnit.Row, true);
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { MessageBox.Show(this, "Bitte einen Namen angeben."); return; }
        if (_rows.Count == 0) { MessageBox.Show(this, "Mindestens ein Schritt ist erforderlich."); return; }
        if (!int.TryParse(RepeatBox.Text, out var repeat) || repeat < 0) { MessageBox.Show(this, "Ungültige Wiederholungszahl."); return; }

        var steps = new List<FlowStep>();
        for (var i = 0; i < _rows.Count; i++)
        {
            var r = _rows[i];
            var bright = Math.Clamp(r.Brightness, 1, 100);
            switch (r.Kind)
            {
                case FlowStepKind.Color:
                    if (!ColorParser.TryParse(r.Value, out var c)) { MessageBox.Show(this, $"Schritt {i + 1}: ungültige Farbe '{r.Value}'."); return; }
                    steps.Add(FlowStep.Color(r.DurationMs, c, bright));
                    break;
                case FlowStepKind.ColorTemperature:
                    if (!int.TryParse(r.Value, out var k) || k is < 1700 or > 6500) { MessageBox.Show(this, $"Schritt {i + 1}: Kelvin muss 1700–6500 sein."); return; }
                    steps.Add(FlowStep.White(r.DurationMs, k, bright));
                    break;
                default:
                    steps.Add(FlowStep.Pause(r.DurationMs));
                    break;
            }
        }

        Result = new ColorFlow
        {
            Name = name,
            Repeat = repeat,
            EndAction = (FlowEndAction)EndBox.SelectedItem,
            Steps = steps,
        };
        DialogResult = true;
    }
}
