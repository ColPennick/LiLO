using System.Windows;
using LiLO.App.Services;
using LiLO.Core.Devices;
using LiLO.Core.Presets;

namespace LiLO.App.Views;

public partial class ProfileEditWindow : Window
{
    public ProfileEditWindow(LightPreset? existing)
    {
        InitializeComponent();
        var state = existing?.State ?? new LightState { Brightness = 100, Rgb = new RgbColor(255, 40, 90) };
        NameBox.Text = existing?.Name ?? "";
        ColorInput.Value = state.Rgb ?? new RgbColor(255, 40, 90);
        KelvinSlider.Value = Math.Clamp(state.ColorTemperature ?? 2700, 1700, 6500);
        BrightSlider.Value = Math.Clamp(state.Brightness ?? 100, 1, 100);
        (state.Rgb is null && state.ColorTemperature is not null ? WhiteRadio : ColorRadio).IsChecked = true;
        Title = existing is null ? "Neues Profil" : "Profil bearbeiten";
        UpdateLabels();
    }

    public LightPreset? Result { get; private set; }

    private void Kind_Changed(object sender, RoutedEventArgs e)
    {
        if (ColorPanel is null) return;
        var white = WhiteRadio.IsChecked == true;
        ColorPanel.Visibility = white ? Visibility.Collapsed : Visibility.Visible;
        WhitePanel.Visibility = white ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Kelvin_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();
    private void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateLabels();

    private void UpdateLabels()
    {
        if (KelvinLabel is null || BrightLabel is null || KelvinSwatch is null) return;
        KelvinLabel.Text = $"Farbtemperatur: {KelvinSlider.Value:0} K";
        KelvinSwatch.Background = Swatches.Solid(ColorParser.FromKelvin((int)KelvinSlider.Value));
        BrightLabel.Text = $"Helligkeit: {BrightSlider.Value:0} %";
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Bitte einen Namen angeben.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var white = WhiteRadio.IsChecked == true;
        Result = new LightPreset(name, new LightState
        {
            Power = true,
            Brightness = (int)BrightSlider.Value,
            Rgb = white ? null : ColorInput.Value,
            ColorTemperature = white ? (int)KelvinSlider.Value : null,
        });
        DialogResult = true;
    }
}
