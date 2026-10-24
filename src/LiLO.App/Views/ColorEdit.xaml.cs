using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LiLO.App.Services;
using LiLO.Core.Devices;

namespace LiLO.App.Views;

/// <summary>Color input with live swatch, free-form text (hex, RGB, HSV, names) and the Windows color dialog.</summary>
public partial class ColorEdit : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(RgbColor), typeof(ColorEdit),
        new FrameworkPropertyMetadata(new RgbColor(255, 255, 255), FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorEdit)d).ShowValue()));

    /// <summary>When set, text edits are only taken over via Enter or the apply button, never on focus loss.</summary>
    public static readonly DependencyProperty RequireConfirmProperty = DependencyProperty.Register(
        nameof(RequireConfirm), typeof(bool), typeof(ColorEdit),
        new PropertyMetadata(false, (d, e) => ((ColorEdit)d).Apply.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    private bool _updating;

    public ColorEdit()
    {
        InitializeComponent();
        ShowValue();
    }

    public bool RequireConfirm
    {
        get => (bool)GetValue(RequireConfirmProperty);
        set => SetValue(RequireConfirmProperty, value);
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => Commit();

    public RgbColor Value
    {
        get => (RgbColor)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private void ShowValue()
    {
        if (Box is null) return;
        _updating = true;
        Box.Text = Value.ToHex();
        Box.ClearValue(Control.BorderBrushProperty);
        Swatch.Background = Swatches.Solid(Value);
        _updating = false;
    }

    // Live preview while typing; the value itself is only taken over on Enter or when focus leaves.
    private void Box_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        if (ColorParser.TryParse(Box.Text, out var c))
        {
            Swatch.Background = Swatches.Solid(c);
            Box.ClearValue(Control.BorderBrushProperty);
        }
        else Box.BorderBrush = Brushes.IndianRed;
    }

    private void Commit()
    {
        if (ColorParser.TryParse(Box.Text, out var c)) Value = c;
        ShowValue();
    }

    private void Box_LostFocus(object sender, RoutedEventArgs e)
    {
        if (RequireConfirm)
        {
            // Keep the typed text when focus moves to the apply button; otherwise discard it.
            if (!Apply.IsKeyboardFocusWithin && !Apply.IsMouseOver) ShowValue();
        }
        else Commit();
    }

    private void Box_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Commit(); Box.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape) { ShowValue(); e.Handled = true; }
    }

    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        if (Pick(Window.GetWindow(this), Value) is { } c) Value = c;
    }

    /// <summary>Shows the Windows color dialog; returns null when cancelled.</summary>
    public static RgbColor? Pick(Window? owner, RgbColor initial)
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
