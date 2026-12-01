using System.Windows;
using LiLO.Core.Devices;

namespace LiLO.App.Views;

public partial class LightColorWindow : Window
{
    public LightColorWindow(LightState selection)
    {
        InitializeComponent();
        Editor.Selection = selection;
    }

    public LightState? Result { get; private set; }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!Editor.IsInputValid) { MessageBox.Show(this, "Bitte gültige Werte eingeben.", Title); return; }
        Result = Editor.Selection;
        DialogResult = true;
    }
}
