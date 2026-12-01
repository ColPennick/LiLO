using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiLO.App.Services;
using LiLO.Core.Persistence;

namespace LiLO.App.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<LayoutRow> LayoutRows { get; } = new();

    [ObservableProperty] private bool _layoutEditMode;

    /// <summary>Raised after a layout is saved so the window can rearrange its elements.</summary>
    public event Action? LayoutApplied;

    private void LoadLayoutRows(IReadOnlyList<LayoutItem> saved)
    {
        LayoutRows.Clear();
        var rows = new List<LayoutRow>();
        foreach (var item in saved)
        {
            if (LayoutRegistry.All.FirstOrDefault(e => e.Key == item.Key) is not { } entry) continue;
            if (rows.Any(r => r.Key == entry.Key)) continue;
            rows.Add(new LayoutRow(entry, item.Title, item.Visible, item.SeparatorBefore));
        }
        foreach (var (entry, index) in LayoutRegistry.All.Select((e, i) => (e, i)))
            if (rows.All(r => r.Key != entry.Key)) rows.Insert(Math.Min(index, rows.Count), new LayoutRow(entry, null, true, false));
        // Tabs stay ahead of sections; the relative order inside each group is kept.
        foreach (var row in rows.OrderBy(r => r.IsSection)) LayoutRows.Add(row);
    }

    [RelayCommand]
    private void MoveLayoutUp(LayoutRow row) => MoveLayout(row, -1);

    [RelayCommand]
    private void MoveLayoutDown(LayoutRow row) => MoveLayout(row, 1);

    private void MoveLayout(LayoutRow row, int delta)
    {
        var group = LayoutRows.Where(r => r.IsSection == row.IsSection).ToList();
        var target = group.IndexOf(row) + delta;
        if (target < 0 || target >= group.Count) return;
        LayoutRows.Move(LayoutRows.IndexOf(row), LayoutRows.IndexOf(group[target]));
    }

    [RelayCommand]
    private async Task ApplyLayoutAsync()
    {
        var items = LayoutRows.Select(r => new LayoutItem(
            r.Key,
            r.Title.Trim().Length == 0 || r.Title.Trim() == r.DefaultTitle ? null : r.Title.Trim(),
            r.Visible || !r.CanHide,
            r.IsSection && r.SeparatorBefore)).ToList();
        await _config.UpdateAsync(c => c.Settings = c.Settings with { Layout = items });
        LayoutApplied?.Invoke();
        SettingsStatus = "Layout übernommen.";
    }

    [RelayCommand]
    private async Task ResetLayoutAsync()
    {
        LoadLayoutRows([]);
        await ApplyLayoutAsync();
        SettingsStatus = "Standard-Layout wiederhergestellt.";
    }
}
