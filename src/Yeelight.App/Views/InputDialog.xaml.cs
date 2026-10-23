using System.Windows;

namespace Yeelight.App.Views;

public partial class InputDialog : Window
{
    public InputDialog(string title, string label, string initial)
    {
        InitializeComponent();
        Title = title;
        Label.Text = label;
        Input.Text = initial;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    public string Value => Input.Text.Trim();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Value.Length == 0) return;
        DialogResult = true;
    }
}
