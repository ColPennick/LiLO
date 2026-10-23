using System.Windows;
using Yeelight.App.Views;
using Yeelight.Core.Devices;
using Yeelight.Core.Effects;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.App.Services;

public interface IDialogService
{
    string? Prompt(string title, string label, string initial = "");
    (string Name, IReadOnlyList<string> DeviceIds)? EditGroup(IReadOnlyList<DeviceInfo> devices, DeviceGroup? existing);
    bool Confirm(string message);
    ColorFlow? EditFlow(ColorFlow? existing);
    TriggerRule? EditTrigger(RuleEditorContext ctx, TriggerRule? existing);
    ScheduleRule? EditSchedule(RuleEditorContext ctx, ScheduleRule? existing);
    Yeelight.Core.Gauges.GaugeRule? EditGauge(IReadOnlyList<DeviceInfo> devices, Yeelight.Core.Gauges.GaugeRule? existing);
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

    public Yeelight.Core.Gauges.GaugeRule? EditGauge(IReadOnlyList<DeviceInfo> devices, Yeelight.Core.Gauges.GaugeRule? existing)
    {
        var dlg = new GaugeEditWindow(devices, existing) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public ColorFlow? EditFlow(ColorFlow? existing)
    {
        var dlg = new FlowEditWindow(existing) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public TriggerRule? EditTrigger(RuleEditorContext ctx, TriggerRule? existing)
    {
        var dlg = RuleEditWindow.ForTrigger(ctx, existing);
        dlg.Owner = Owner;
        return dlg.ShowDialog() == true ? dlg.TriggerResult : null;
    }

    public ScheduleRule? EditSchedule(RuleEditorContext ctx, ScheduleRule? existing)
    {
        var dlg = RuleEditWindow.ForSchedule(ctx, existing);
        dlg.Owner = Owner;
        return dlg.ShowDialog() == true ? dlg.ScheduleResult : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(Owner, message, "Yeelight Control", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}

