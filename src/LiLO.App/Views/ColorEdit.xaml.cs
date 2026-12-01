using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LiLO.App.Services;
using LiLO.Core.Devices;

namespace LiLO.App.Views;

/// <summary>
/// One input field for any light selection (color, Kelvin, off). The format is detected while typing and
/// invalid input is marked with a short hint instead of being discarded.
/// </summary>
public partial class ColorEdit : UserControl
{
    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(
        nameof(Selection), typeof(LightState), typeof(ColorEdit),
        new FrameworkPropertyMetadata(LightSelection.Rgb(new RgbColor(255, 255, 255)), FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorEdit)d).ShowState()));

    private const string Expected = "Erwartet: #RRGGBB, 255,128,0, hsv(330,80,100), Farbname, 2700 K oder Aus";

    private bool _loaded;
    private bool _updating;
    private bool _valueInvalid;
    private bool _brightnessInvalid;
    private bool PickerOpen => PickerHost.Visibility == Visibility.Visible;
    private bool _pickerSync;
    private int _lastBrightness = 100;
    private RgbColor _lastColor = new(255, 0, 0);
    private const double SvWidth = 272, SvHeight = 150, HueWidth = 272;

    private enum Drag { None, Sv, Hue }
    private Drag _dragging;
    private LightState _current = LightSelection.Rgb(new RgbColor(255, 255, 255));

    public ColorEdit()
    {
        InitializeComponent();
        _loaded = true;
        _current = Selection;
        SyncText();
        UpdatePicker();
    }

    public LightState Selection
    {
        get => (LightState)GetValue(SelectionProperty);
        set => SetValue(SelectionProperty, value);
    }

    /// <summary>False while the visible input cannot be parsed.</summary>
    public bool IsInputValid => !_valueInvalid && !_brightnessInvalid;

    private bool Ready => _loaded && !_updating;

    private void ShowState()
    {
        if (!_loaded) return;
        _current = Selection;
        SyncText();
        UpdatePicker();
    }

    /// <summary>Writes the current selection into the fields; a field the user is typing in is left alone.</summary>
    private void SyncText()
    {
        var previous = _updating;
        _updating = true;
        try
        {
            if (!ValueBox.IsKeyboardFocusWithin) ValueBox.Text = LightSelection.ToText(_current);
            if (!BrightnessBox.IsKeyboardFocusWithin) BrightnessBox.Text = (_current.Brightness ?? 100).ToString(CultureInfo.InvariantCulture);
            BrightnessBox.Visibility = _current.Power == false ? Visibility.Collapsed : Visibility.Visible;
            BrightnessLabel.Visibility = BrightnessBox.Visibility;
            PercentText.Visibility = BrightnessBox.Visibility;
            BrightnessSlider.Visibility = BrightnessBox.Visibility;
            BrightnessSlider.Value = _current.Brightness ?? 100;
            var preview = LightSelection.Preview(_current);
            Swatch.Background = Swatches.Solid(preview);
            Swatch.ToolTip = LightSelection.Describe(_current);
            _valueInvalid = false;
            _brightnessInvalid = false;
            ValueBox.ClearValue(Control.BorderBrushProperty);
            BrightnessBox.ClearValue(Control.BorderBrushProperty);
            HintText.Visibility = Visibility.Collapsed;
        }
        finally { _updating = previous; }
    }

    private void Commit(LightState next)
    {
        _current = next;
        if (next.Rgb is { } rgb) _lastColor = rgb;
        if (next.Power != false && next.Brightness is { } b) _lastBrightness = b;
        SetCurrentValue(SelectionProperty, next);
        SyncText();
        UpdatePicker();
    }

    private void Invalid(string hint)
    {
        _valueInvalid = true;
        HintText.Text = hint;
        HintText.Visibility = Visibility.Visible;
        ValueBox.BorderBrush = Brushes.IndianRed;
    }

    private void ValueBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!Ready) return;
        var brightness = _current.Brightness ?? 100;
        if (!LightSelection.TryParse(ValueBox.Text, out var parsed, brightness))
        {
            Invalid(Expected);
            return;
        }
        ValueBox.ClearValue(Control.BorderBrushProperty);
        Commit(parsed);
    }

    private void BrightnessSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!Ready || _current.Power == false) return;
        var b = (int)Math.Round(e.NewValue);
        if (b == _current.Brightness) return;
        Commit(_current with { Brightness = b });
    }

    private void BrightnessBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!Ready) return;
        if (!int.TryParse(BrightnessBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) || b is < 1 or > 100)
        {
            _brightnessInvalid = true;
            BrightnessBox.BorderBrush = Brushes.IndianRed;
            HintText.Text = "Helligkeit: ganze Zahl 1–100";
            HintText.Visibility = Visibility.Visible;
            return;
        }
        BrightnessBox.ClearValue(Control.BorderBrushProperty);
        _brightnessInvalid = false;
        if (_current.Power == false) return;
        Commit(_current with { Brightness = b });
    }

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (PickerOpen)
        {
            PickerHost.Visibility = Visibility.Collapsed;
            return;
        }
        UpdatePicker();
        PickerHost.Visibility = Visibility.Visible;
    }

    private void PickerClose_Click(object sender, RoutedEventArgs e) => PickerHost.Visibility = Visibility.Collapsed;

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string mode }) return;
        var brightness = _current.Brightness ?? _lastBrightness;
        switch (mode)
        {
            case "off": Commit(LightSelection.Off()); break;
            case "white": Commit(LightSelection.White(_current.ColorTemperature ?? 4000, brightness)); break;
            default: Commit(LightSelection.Rgb(_current.Rgb ?? _lastColor, brightness)); break;
        }
    }

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string hex } && LightSelection.TryParse(hex, out var selection, _lastBrightness))
            Commit(selection);
    }

    private void KelvinPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string kelvin })
            Commit(LightSelection.White(int.Parse(kelvin, CultureInfo.InvariantCulture), _current.Brightness ?? _lastBrightness));
    }

    private void Kelvin_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || _pickerSync || !PickerOpen || _current.Power == false || _current.Rgb is not null) return;
        Commit(LightSelection.White((int)e.NewValue, _current.Brightness ?? _lastBrightness));
    }

    private void PopupBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded || _pickerSync || !PickerOpen || _current.Power == false) return;
        Commit(_current with { Brightness = (int)e.NewValue });
    }

    private static void SetModeActive(Button button, bool active)
    {
        if (active) button.Background = (Brush)Application.Current.FindResource("AccentFillColorDefaultBrush");
        else button.ClearValue(Control.BackgroundProperty);
        button.Foreground = active ? Brushes.White : (Brush)Application.Current.FindResource("TextFillColorPrimaryBrush");
    }

    /// <summary>Brings the popup's controls in line with the current selection without sending changes back.</summary>
    private void UpdatePicker()
    {
        var previous = _pickerSync;
        _pickerSync = true;
        try
        {
            var off = _current.Power == false;
            var color = !off && _current.Rgb is not null;
            var brightness = _current.Brightness ?? _lastBrightness;
            SetModeActive(ModeColor, color);
            SetModeActive(ModeWhite, !off && !color);
            SetModeActive(ModeOff, off);
            ColorPanel.Visibility = color ? Visibility.Visible : Visibility.Collapsed;
            WhitePanel.Visibility = !off && !color ? Visibility.Visible : Visibility.Collapsed;
            BrightPanel.Visibility = off ? Visibility.Collapsed : Visibility.Visible;

            var rgb = _current.Rgb ?? _lastColor;
            var (hue, sat, val) = rgb.ToHsv();
            if (val < 1) val = 100;
            SvCanvas.Background = Swatches.Solid(RgbColor.FromHsv(hue, 100, 100));
            SvThumb.Fill = Swatches.Solid(rgb);
            Canvas.SetLeft(SvThumb, sat / 100 * SvWidth - 7);
            Canvas.SetTop(SvThumb, (1 - val / 100) * SvHeight - 7);
            Canvas.SetLeft(HueThumb, hue / 359 * HueWidth - 3);

            KelvinSlider.Value = _current.ColorTemperature ?? 4000;
            PopupBrightness.Value = brightness;
            PopupBrightText.Text = $"{brightness} %";
        }
        finally { _pickerSync = previous; }
    }

    private void Sv_Down(object sender, MouseButtonEventArgs e) { _dragging = Drag.Sv; SvCanvas.CaptureMouse(); SvFromPoint(e.GetPosition(SvCanvas)); }
    private void Sv_Move(object sender, MouseEventArgs e) { if (_dragging == Drag.Sv && e.LeftButton == MouseButtonState.Pressed) SvFromPoint(e.GetPosition(SvCanvas)); }
    private void Sv_Up(object sender, MouseButtonEventArgs e) { _dragging = Drag.None; SvCanvas.ReleaseMouseCapture(); }

    private void Hue_Down(object sender, MouseButtonEventArgs e) { _dragging = Drag.Hue; HueCanvas.CaptureMouse(); HueFromPoint(e.GetPosition(HueCanvas)); }
    private void Hue_Move(object sender, MouseEventArgs e) { if (_dragging == Drag.Hue && e.LeftButton == MouseButtonState.Pressed) HueFromPoint(e.GetPosition(HueCanvas)); }
    private void Hue_Up(object sender, MouseButtonEventArgs e) { _dragging = Drag.None; HueCanvas.ReleaseMouseCapture(); }

    private void SvFromPoint(Point p)
    {
        if (_pickerSync) return;
        var sat = Math.Clamp(p.X / SvWidth, 0, 1) * 100;
        var val = (1 - Math.Clamp(p.Y / SvHeight, 0, 1)) * 100;
        var (hue, _, _) = (_current.Rgb ?? _lastColor).ToHsv();
        Commit(LightSelection.Rgb(RgbColor.FromHsv(hue, sat, val), _current.Brightness ?? _lastBrightness));
    }

    private void HueFromPoint(Point p)
    {
        if (_pickerSync) return;
        var hue = Math.Clamp(p.X / HueWidth, 0, 1) * 359;
        var (_, sat, val) = (_current.Rgb ?? _lastColor).ToHsv();
        if (val < 1) val = 100;
        Commit(LightSelection.Rgb(RgbColor.FromHsv(hue, sat, val), _current.Brightness ?? _lastBrightness));
    }

    /// <summary>Shows the color dialog for the lamp's light selection.</summary>
    public static LightState? PickSelection(Window? owner, LightState initial)
    {
        var dialog = new LightColorWindow(initial);
        if (owner is not null) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    /// <summary>Shows the Windows color dialog; returns null when cancelled.</summary>
    public static RgbColor? PickColor(Window? owner, RgbColor initial)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb(initial.R, initial.G, initial.B),
        };
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(new Win32Owner(new WindowInteropHelper(owner).Handle));
        return result == System.Windows.Forms.DialogResult.OK ? new RgbColor(dialog.Color.R, dialog.Color.G, dialog.Color.B) : null;
    }

    private sealed class Win32Owner(IntPtr handle) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; } = handle;
    }
}
