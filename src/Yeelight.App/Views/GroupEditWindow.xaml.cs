using System.Windows;
using Yeelight.Core.Devices;

namespace Yeelight.App.Views;

public partial class GroupEditWindow : Window
{
    public sealed class Item
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public bool IsSelected { get; set; }
    }

    private readonly List<Item> _items;

    public GroupEditWindow(IReadOnlyList<DeviceInfo> devices, DeviceGroup? existing)
    {
        InitializeComponent();
        _items = devices.Select(d => new Item
        {
            Id = d.Id,
            Label = $"{d.Name} ({d.Host})",
            IsSelected = existing?.DeviceIds.Contains(d.Id) == true,
        }).ToList();
        List.ItemsSource = _items;
        NameBox.Text = existing?.Name ?? "";
        Loaded += (_, _) => NameBox.Focus();
    }

    public string GroupName => NameBox.Text.Trim();
    public IReadOnlyList<string> SelectedDeviceIds => _items.Where(i => i.IsSelected).Select(i => i.Id).ToList();

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (GroupName.Length == 0 || SelectedDeviceIds.Count == 0)
        {
            MessageBox.Show(this, "Bitte einen Namen eingeben und mindestens eine Lampe wählen.");
            return;
        }
        DialogResult = true;
    }
}
