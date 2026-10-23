using System.Windows;
using LiLO.App.Views;
using LiLO.Core.Devices;
using LiLO.Core.Effects;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;

namespace LiLO.App.Services;

public interface IDialogService
{
    string? Prompt(string title, string label, string initial = "");
    (string Name, IReadOnlyList<string> DeviceIds)? EditGroup(IReadOnlyList<DeviceInfo> devices, DeviceGroup? existing);
    bool Confirm(string message);
    void Info(string message);
    LiLO.Core.Presets.LightPreset? EditProfile(LiLO.Core.Presets.LightPreset? existing);
    LiLO.Core.Ambilight.NormalizedRect? PickZone(int monitorIndex, LiLO.Core.Ambilight.NormalizedRect current);
    string? PickOpenFile(string title, string filter);
    string? PickSaveFile(string title, string filter, string fileName);
    ColorFlow? EditFlow(ColorFlow? existing);
    TriggerRule? EditTrigger(RuleEditorContext ctx, TriggerRule? existing);
    ScheduleRule? EditSchedule(RuleEditorContext ctx, ScheduleRule? existing);
    LiLO.Core.Gauges.GaugeRule? EditGauge(IReadOnlyList<DeviceInfo> devices, LiLO.Core.Gauges.GaugeRule? existing);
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

    public LiLO.Core.Gauges.GaugeRule? EditGauge(IReadOnlyList<DeviceInfo> devices, LiLO.Core.Gauges.GaugeRule? existing)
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

    public void Info(string message) => MessageBox.Show(Owner, message, "LiLO", MessageBoxButton.OK, MessageBoxImage.Information);

    public LiLO.Core.Ambilight.NormalizedRect? PickZone(int monitorIndex, LiLO.Core.Ambilight.NormalizedRect current)
    {
        var monitor = Monitors.Resolve(monitorIndex);
        if (monitor is null) return null;

        // Minimize LiLO so the screenshot shows the actual screen content.
        var owner = Owner;
        var state = owner?.WindowState ?? WindowState.Normal;
        if (owner is not null) owner.WindowState = WindowState.Minimized;
        System.Threading.Thread.Sleep(400);
        var shot = ZonePickerWindow.Screenshot(monitor);
        if (owner is not null) owner.WindowState = state;

        var dlg = new ZonePickerWindow(shot, monitor, current) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public LiLO.Core.Presets.LightPreset? EditProfile(LiLO.Core.Presets.LightPreset? existing)
    {
        var dlg = new ProfileEditWindow(existing) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public string? PickOpenFile(string title, string filter)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string? PickSaveFile(string title, string filter, string fileName)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = title, Filter = filter, FileName = fileName };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public bool Confirm(string message) =>
        MessageBox.Show(Owner, message, "LiLO", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}

