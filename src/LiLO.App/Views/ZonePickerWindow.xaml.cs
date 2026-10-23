using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LiLO.App.Services;
using LiLO.Core.Ambilight;

namespace LiLO.App.Views;

/// <summary>Shows a screenshot of a monitor and lets the user drag a rectangle on it.</summary>
public partial class ZonePickerWindow : Window
{
    private const double PreviewWidth = 720;
    private double _w = PreviewWidth, _h = 405;
    private Point _start;
    private bool _dragging;
    private NormalizedRect _rect;

    public NormalizedRect Result => _rect;

    public ZonePickerWindow(BitmapSource? screenshot, MonitorInfo monitor, NormalizedRect current)
    {
        InitializeComponent();
        _rect = current.Clamped();
        _h = Math.Max(120, PreviewWidth * monitor.Height / Math.Max(1, monitor.Width));
        Surface.Width = _w;
        Surface.Height = _h;
        Preview.Width = _w;
        Preview.Height = _h;
        Preview.Source = screenshot;
        UpdateSelection();
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _w), Math.Clamp(p.Y, 0, _h));

    private void Surface_Down(object sender, MouseButtonEventArgs e)
    {
        _start = Clamp(e.GetPosition(Surface));
        _dragging = true;
        Surface.CaptureMouse();
        SetFromPoints(_start, _start);
    }

    private void Surface_Move(object sender, MouseEventArgs e)
    {
        if (_dragging) SetFromPoints(_start, Clamp(e.GetPosition(Surface)));
    }

    private void Surface_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Surface.ReleaseMouseCapture();
        SetFromPoints(_start, Clamp(e.GetPosition(Surface)));
        if (_rect.Width < 0.005 || _rect.Height < 0.005)
        {
            // A click selects a small area around the point – handy for single status colors.
            var c = Clamp(e.GetPosition(Surface));
            _rect = new NormalizedRect(c.X / _w - 0.01, c.Y / _h - 0.015, 0.02, 0.03).Clamped();
            UpdateSelection();
        }
    }

    private void SetFromPoints(Point a, Point b)
    {
        var x = Math.Min(a.X, b.X) / _w;
        var y = Math.Min(a.Y, b.Y) / _h;
        _rect = new NormalizedRect(x, y, Math.Abs(a.X - b.X) / _w, Math.Abs(a.Y - b.Y) / _h).Clamped();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        Canvas.SetLeft(Selection, _rect.X * _w);
        Canvas.SetTop(Selection, _rect.Y * _h);
        Selection.Width = _rect.Width * _w;
        Selection.Height = _rect.Height * _h;
        Info.Text = $"Bereich: X {_rect.X:P0}, Y {_rect.Y:P0}, Breite {_rect.Width:P0}, Höhe {_rect.Height:P0}";
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _rect = NormalizedRect.Full;
        UpdateSelection();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_rect.Width < 0.002 || _rect.Height < 0.002) _rect = NormalizedRect.Full;
        DialogResult = true;
    }

    public static BitmapSource? Screenshot(MonitorInfo monitor)
    {
        using var bmp = Monitors.Grab(monitor, (int)PreviewWidth, null);
        if (bmp is null) return null;
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
