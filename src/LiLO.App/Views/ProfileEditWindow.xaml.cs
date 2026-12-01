using System.Windows;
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
        ColorInput.Selection = state.Power == false ? LightSelection.Off()
            : state.ColorTemperature is { } k ? LightSelection.White(k, state.Brightness ?? 100)
            : LightSelection.Rgb(state.Rgb ?? new RgbColor(255, 40, 90), state.Brightness ?? 100);
        Title = existing is null ? "Neues Profil" : "Profil bearbeiten";
    }

    public LightPreset? Result { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Bitte einen Namen angeben.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!ColorInput.IsInputValid)
        {
            MessageBox.Show(this, "Bitte eine gültige Farbe, Kelvinzahl oder Aus eingeben.", Title);
            return;
        }
        Result = new LightPreset(name, ColorInput.Selection!);
        DialogResult = true;
    }
}
