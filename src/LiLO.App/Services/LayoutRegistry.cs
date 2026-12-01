using CommunityToolkit.Mvvm.ComponentModel;

namespace LiLO.App.Services;

/// <summary>A tab or section that the layout mode can reorder, rename, hide or separate.</summary>
public sealed record LayoutEntry(string Key, string DefaultTitle, bool IsSection);

public static class LayoutRegistry
{
    /// <summary>Keys are the x:Name of the tab or section in MainWindow.xaml.</summary>
    public static IReadOnlyList<LayoutEntry> All { get; } =
    [
        new("TabUebersicht", "Übersicht", false),
        new("TabLampen", "Lampen", false),
        new("TabGruppen", "Gruppen", false),
        new("TabSzenen", "Szenen", false),
        new("TabProfile", "Profile", false),
        new("TabAnimationen", "Animationen", false),
        new("TabTrigger", "Trigger", false),
        new("TabSync", "Ambilight & Musik", false),
        new("TabLive", "Live-Anzeige", false),
        new("TabZeitplaene", "Zeitpläne", false),
        new("TabEinstellungen", "Einstellungen", false),
        new("TabInfo", "Info", false),
        new("SecAmbilight", "Ambilight-Einstellungen", true),
        new("SecAudio", "Musik-Einstellungen", true),
    ];

    /// <summary>The settings tab stays visible, otherwise the layout could not be changed back.</summary>
    public const string AlwaysVisibleTab = "TabEinstellungen";
}

/// <summary>One editable row of the layout list.</summary>
public sealed partial class LayoutRow : ObservableObject
{
    public LayoutRow(LayoutEntry entry, string? title, bool visible, bool separator)
    {
        Key = entry.Key;
        DefaultTitle = entry.DefaultTitle;
        IsSection = entry.IsSection;
        _title = title ?? entry.DefaultTitle;
        _visible = visible;
        _separatorBefore = separator;
    }

    public string Key { get; }
    public string DefaultTitle { get; }
    public bool IsSection { get; }
    public bool CanHide => Key != LayoutRegistry.AlwaysVisibleTab;

    [ObservableProperty] private string _title;
    [ObservableProperty] private bool _visible;
    [ObservableProperty] private bool _separatorBefore;
}
