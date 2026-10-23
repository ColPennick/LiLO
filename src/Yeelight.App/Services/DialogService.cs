using System.Windows;
using Yeelight.App.Views;
using Yeelight.Core.Devices;
using Yeelight.Core.Effects;

namespace Yeelight.App.Services;

public interface IDialogService
{
    string? Prompt(string title, string label, string initial = "");
    (string Name, IReadOnlyList<string> DeviceIds)? EditGroup(IReadOnlyList<DeviceInfo> devices, DeviceGroup? existing);
    bool Confirm(string message);
    ColorFlow? EditFlow(ColorFlow? existing);
}

public sealed class DialogService : IDialogService
{
    private static Window? Owner => Application.Current.MainWindow;

    public string? Prompt(string title, string label, string initial = "")
    {
        var dlg = new InputDialog(title, label, initial) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    }

    public (string Name, IReadOnlyList<string> DeviceIds)? EditGroup(IReadOnlyList<DeviceInfo> devices, DeviceGroup? existing)
    {
        var dlg = new GroupEditWindow(devices, existing) { Owner = Owner };
        return dlg.ShowDialog() == true ? (dlg.GroupName, dlg.SelectedDeviceIds) : null;
    }

    public ColorFlow? EditFlow(ColorFlow? existing)
    {
        var dlg = new FlowEditWindow(existing) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(Owner, message, "Yeelight Control", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}
