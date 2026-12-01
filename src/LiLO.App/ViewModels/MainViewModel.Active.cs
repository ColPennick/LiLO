using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LiLO.App.ViewModels;

/// <summary>One running or enabled process, shown in the overview's "Aktiv" list.</summary>
public sealed record ActiveItem(string Kind, string Title, string Detail);

public sealed partial class MainViewModel
{
    public ObservableCollection<ActiveItem> ActiveItems { get; } = new();

    public bool NothingActive => ActiveItems.Count == 0;

    private DispatcherTimer? _activeTimer;

    /// <summary>Keeps the overview's list of active processes current.</summary>
    public void StartActiveRefresh()
    {
        if (_activeTimer is not null) return;
        _activeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activeTimer.Tick += (_, _) => RefreshActive();
        _activeTimer.Start();
        RefreshActive();
    }

    private void RefreshActive()
    {
        var items = new List<ActiveItem>();
        if (AnimationRunning) items.Add(new ActiveItem("Animation", ActiveText, "läuft über alle Lampen"));
        if (SyncRunning) items.Add(new ActiveItem(SyncIsAmbilight ? "Ambilight" : "Musik", SyncIsAmbilight ? "Bildschirm-Ambilight" : "Musik-Modus", SyncStatus));
        foreach (var t in TriggerRows.Where(r => r.Enabled)) items.Add(new ActiveItem("Trigger", t.Name, $"{t.When} → {t.Then}"));
        foreach (var s in ScheduleRows.Where(r => r.Enabled)) items.Add(new ActiveItem("Zeitplan", s.Name, $"{s.When} → {s.Then}"));
        foreach (var g in GaugeRows.Where(r => r.Enabled)) items.Add(new ActiveItem("Live-Anzeige", g.Name, g.When));
        if (_externalSeen) items.Add(new ActiveItem("Extern", "Änderungen außerhalb LiLO", "Mehrere Änderungen an einer Lampe erkannt"));
        foreach (var d in Devices.Where(d => d.IsOn)) items.Add(new ActiveItem("Lampe an", d.Name, $"Helligkeit {d.Brightness:0} %"));

        if (ActiveItems.SequenceEqual(items)) return;
        ActiveItems.Clear();
        foreach (var item in items) ActiveItems.Add(item);
        OnPropertyChanged(nameof(NothingActive));
    }
}
