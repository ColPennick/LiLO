using System.ComponentModel;
using System.Windows;
using Yeelight.App.ViewModels;

namespace Yeelight.App;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    /// <summary>Set by the tray "Beenden" entry; otherwise closing only hides the window.</summary>
    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = ViewModel = viewModel;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
