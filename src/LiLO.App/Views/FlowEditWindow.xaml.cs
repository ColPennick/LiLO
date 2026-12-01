using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Effects;

namespace LiLO.App.Views;

/// <summary>One animation step: a light selection (color, white, off) or a pause, plus its duration.</summary>
public sealed class FlowStepRow : INotifyPropertyChanged
{
    private LightState _selection = LightSelection.Rgb(new RgbColor(255, 255, 255), 100);
    private bool _isPause;
    private int _durationMs = 1000;
    private int _number;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LightState Selection
    {
        get => _selection;
        set { _selection = value; Raise(nameof(Selection), nameof(Strip)); }
    }

    public bool IsPause
    {
        get => _isPause;
        set { _isPause = value; Raise(nameof(IsPause), nameof(ShowColor), nameof(Strip)); }
    }

    public bool ShowColor => !IsPause;

    public int DurationMs
    {
        get => _durationMs;
        set { _durationMs = value; Raise(nameof(DurationMs), nameof(Strip)); }
    }

    public int Number
    {
        get => _number;
        set { _number = value; Raise(nameof(Number)); }
    }

    /// <summary>Color of this step in the preview bar.</summary>
    public Brush Strip => IsPause ? Brushes.DimGray : Swatches.Solid(LightSelection.Preview(Selection));

    public static FlowStepRow From(FlowStep s)
    {
        var brightness = s.Brightness < 1 ? 100 : s.Brightness;
        return s.Kind switch
        {
            FlowStepKind.Pause => new FlowStepRow { IsPause = true, DurationMs = s.DurationMs },
            FlowStepKind.Off => new FlowStepRow { Selection = LightSelection.Off(), DurationMs = s.DurationMs },
            FlowStepKind.ColorTemperature => new FlowStepRow { Selection = LightSelection.White(s.Value, brightness), DurationMs = s.DurationMs },
            _ => new FlowStepRow { Selection = LightSelection.Rgb(RgbColor.FromInt(s.Value), brightness), DurationMs = s.DurationMs },
        };
    }

    public FlowStep ToStep()
    {
        var duration = Math.Clamp(DurationMs, 50, 600000);
        if (IsPause) return FlowStep.Pause(duration);
        if (Selection.Power == false) return FlowStep.Off(duration);
        var brightness = Math.Clamp(Selection.Brightness ?? 100, 1, 100);
        return Selection.ColorTemperature is { } k
            ? FlowStep.White(duration, k, brightness)
            : FlowStep.Color(duration, Selection.Rgb ?? new RgbColor(255, 255, 255), brightness);
    }

    private void Raise(params string[] names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new(name));
    }
}

public partial class FlowEditWindow : Window
{
    private readonly ObservableCollection<FlowStepRow> _rows = new();

    public FlowEditWindow(ColorFlow? existing)
    {
        InitializeComponent();
        Title = existing is null ? "Animation erstellen"
            : existing.IsBuiltIn ? $"Vorlage „{existing.Name}“ bearbeiten"
            : $"Animation „{existing.Name}“ bearbeiten";
        EndBox.ItemsSource = new[]
        {
            new KeyValuePair<FlowEndAction, string>(FlowEndAction.Recover, "Vorherigen Zustand wiederherstellen"),
            new KeyValuePair<FlowEndAction, string>(FlowEndAction.Stay, "Letzten Zustand behalten"),
            new KeyValuePair<FlowEndAction, string>(FlowEndAction.TurnOff, "Lampen ausschalten"),
        };
        EndBox.SelectedValue = existing?.EndAction ?? FlowEndAction.Recover;
        // A built-in template is never overwritten: saving always creates a copy, so the name says so up front.
        NameBox.Text = existing is null ? "" : existing.IsBuiltIn ? $"{existing.Name} (Kopie)" : existing.Name;
        RepeatBox.Text = (existing?.Repeat ?? 0).ToString(CultureInfo.InvariantCulture);
        foreach (var s in existing?.Steps ?? []) AddRow(FlowStepRow.From(s));
        if (_rows.Count == 0) AddRow(new FlowStepRow { Selection = LightSelection.Rgb(new RgbColor(255, 0, 0), 100) });
        StepList.ItemsSource = _rows;
        RepeatBox.TextChanged += (_, _) => RebuildPreview();
        Renumber();
    }

    public ColorFlow? Result { get; private set; }

    private void AddRow(FlowStepRow row)
    {
        row.PropertyChanged += (_, _) => RebuildPreview();
        _rows.Add(row);
        Renumber();
    }

    private void Renumber()
    {
        for (var i = 0; i < _rows.Count; i++) _rows[i].Number = i + 1;
        RebuildPreview();
    }

    /// <summary>Proportional bar of all steps; the widths follow the durations.</summary>
    private void RebuildPreview()
    {
        if (PreviewBar is null) return;
        PreviewBar.ColumnDefinitions.Clear();
        PreviewBar.Children.Clear();
        for (var i = 0; i < _rows.Count; i++)
        {
            PreviewBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(50, _rows[i].DurationMs), GridUnitType.Star) });
            var cell = new Border { Background = _rows[i].Strip };
            Grid.SetColumn(cell, i);
            PreviewBar.Children.Add(cell);
        }
        var total = _rows.Sum(r => Math.Clamp(r.DurationMs, 50, 600000));
        var repeat = int.TryParse(RepeatBox.Text, out var n) && n > 0 ? $"{n}× wiederholt" : "endlos wiederholt";
        PreviewInfo.Text = $"Vorschau · ein Durchlauf {total / 1000.0:0.0} s · {_rows.Count} Schritte · {repeat}";
    }

    private void AddStep_Click(object sender, RoutedEventArgs e)
    {
        var last = _rows.LastOrDefault(r => !r.IsPause)?.Selection ?? LightSelection.Rgb(new RgbColor(255, 255, 255), 100);
        AddRow(new FlowStepRow { Selection = last, DurationMs = 1000 });
    }

    private void AddPause_Click(object sender, RoutedEventArgs e) => AddRow(new FlowStepRow { IsPause = true, DurationMs = 500 });

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is FlowStepRow row && _rows.Count > 1) { _rows.Remove(row); Renumber(); }
    }

    private void Up_Click(object sender, RoutedEventArgs e) => Move(sender, -1);
    private void Down_Click(object sender, RoutedEventArgs e) => Move(sender, 1);

    private void Move(object sender, int delta)
    {
        if (((FrameworkElement)sender).DataContext is not FlowStepRow row) return;
        var i = _rows.IndexOf(row);
        var j = i + delta;
        if (j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        Renumber();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { Warn("Bitte einen Namen angeben."); return; }
        if (!int.TryParse(RepeatBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var repeat) || repeat < 0)
        { Warn("Wiederholungen: ganze Zahl ab 0 (0 = endlos)."); return; }

        var steps = _rows.Select(r => r.ToStep()).ToList();
        // Lamp-side limit: animations with "aus" steps run on the app and need at least 3 s per step.
        if (steps.Any(s => s.Kind == FlowStepKind.Off) && steps.Any(s => s.DurationMs < 3000))
        { Warn("Animationen mit „aus“-Schritten brauchen mindestens 3000 ms pro Schritt (Lampen-Befehlslimit)."); return; }

        Result = new ColorFlow
        {
            Name = name,
            Repeat = repeat,
            EndAction = EndBox.SelectedValue is FlowEndAction end ? end : FlowEndAction.Recover,
            Steps = steps,
        };
        DialogResult = true;
    }

    private void Warn(string message)
    {
        HintText.Text = message;
        HintText.Foreground = Brushes.IndianRed;
    }
}
