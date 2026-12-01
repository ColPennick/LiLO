using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiLO.App.Services;
using LiLO.App.ViewModels;

namespace LiLO.App;

/// <summary>One entry of the left navigation; Key is the x:Name of the tab.</summary>
public sealed record NavEntry(string Key, string Title);

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    /// <summary>Set by the tray "Beenden" entry; otherwise closing only hides the window.</summary>
    public bool AllowClose { get; set; }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = ViewModel = viewModel;
        Loaded += (_, _) => ApplyLayout();
        viewModel.LayoutApplied += ApplyLayout;
        viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.LayoutEditMode)) UpdateMoveMode(); };
        NavList.PreviewMouseLeftButtonDown += NavList_Down;
        NavList.PreviewMouseMove += NavList_Move;
        NavList.PreviewMouseLeftButtonUp += NavList_Up;
        viewModel.StartActiveRefresh();
    }

    private readonly Dictionary<string, Border> _sectionHosts = new();
    private readonly List<Separator> _separators = new();
    private Panel? _sectionPanel;
    private string? _dragTabKey;
    private string? _dragSectionKey;

    /// <summary>Brings tabs and sections into the order, visibility and names the user chose.</summary>
    private void ApplyLayout()
    {
        var rows = ViewModel.LayoutRows.ToList();
        ApplyTabs(rows.Where(r => !r.IsSection).ToList());
        ApplySections(rows.Where(r => r.IsSection).ToList());
        RebuildNav();
    }

    /// <summary>In move mode, tabs and sections are dragged where they are; the mode itself is saved with the layout.</summary>
    private void UpdateMoveMode()
    {
        var on = ViewModel.LayoutEditMode;
        NavList.Cursor = on ? Cursors.SizeNS : null;
        foreach (var host in _sectionHosts.Values) ApplyMoveVisual(host);
        ViewModel.StatusText = on
            ? "Verschiebemodus: Reiter links oder Bereiche am Ort ziehen. Die Anordnung wird beim Loslassen gespeichert."
            : ViewModel.StatusText;
    }

    private void ApplyMoveVisual(Border host)
    {
        var on = ViewModel.LayoutEditMode;
        host.BorderThickness = new Thickness(on ? 2 : 0);
        host.BorderBrush = on ? (Brush)FindResource("AccentFillColorDefaultBrush") : Brushes.Transparent;
        host.CornerRadius = new CornerRadius(8);
    }

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var current = start; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }

    /// <summary>Moves the row of <paramref name="fromKey"/> to the position of <paramref name="toKey"/>.</summary>
    private void MoveLayoutRow(string fromKey, string toKey)
    {
        var rows = ViewModel.LayoutRows;
        var from = rows.FirstOrDefault(r => r.Key == fromKey);
        var to = rows.FirstOrDefault(r => r.Key == toKey);
        if (from is null || to is null || from == to) return;
        rows.Move(rows.IndexOf(from), rows.IndexOf(to));
    }

    private void NavList_Down(object sender, MouseButtonEventArgs e)
    {
        if (!ViewModel.LayoutEditMode) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: NavEntry entry }) _dragTabKey = entry.Key;
        e.Handled = true;
    }

    private void NavList_Move(object sender, MouseEventArgs e)
    {
        if (_dragTabKey is null || e.LeftButton != MouseButtonState.Pressed) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { DataContext: NavEntry target } || target.Key == _dragTabKey) return;
        MoveLayoutRow(_dragTabKey, target.Key);
        ApplyLayout();
    }

    private void NavList_Up(object sender, MouseButtonEventArgs e)
    {
        if (_dragTabKey is null) return;
        _dragTabKey = null;
        ViewModel.ApplyLayoutCommand.Execute(null);
    }

    private void Section_Down(object sender, MouseButtonEventArgs e)
    {
        if (!ViewModel.LayoutEditMode || sender is not Border host || host.Tag is not string key) return;
        _dragSectionKey = key;
        host.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>Sections are reordered while dragged; the visual update happens on release, when the capture ends.</summary>
    private void Section_Move(object sender, MouseEventArgs e)
    {
        if (_dragSectionKey is null || e.LeftButton != MouseButtonState.Pressed || _sectionPanel is null) return;
        var y = Mouse.GetPosition(_sectionPanel).Y;
        foreach (var host in _sectionHosts.Values.Where(h => h.Parent == _sectionPanel))
        {
            var top = host.TranslatePoint(new Point(0, 0), _sectionPanel).Y;
            if (y < top || y >= top + host.ActualHeight || host.Tag is not string key) continue;
            MoveLayoutRow(_dragSectionKey, key);
            return;
        }
    }

    private void Section_Up(object sender, MouseButtonEventArgs e)
    {
        if (_dragSectionKey is null || sender is not Border host) return;
        _dragSectionKey = null;
        host.ReleaseMouseCapture();
        ApplyLayout();
        ViewModel.ApplyLayoutCommand.Execute(null);
    }

    private bool _navSyncing;

    /// <summary>The left navigation mirrors the visible tabs in their layout order.</summary>
    private void RebuildNav()
    {
        var visible = MainTabs.Items.OfType<TabItem>().Where(t => t.Visibility == Visibility.Visible).ToList();
        var current = (MainTabs.SelectedItem as TabItem)?.Name;
        var key = visible.Any(t => t.Name == current) ? current : visible.FirstOrDefault()?.Name;
        _navSyncing = true;
        try
        {
            NavList.ItemsSource = visible.Select(t => new NavEntry(t.Name, t.Header?.ToString() ?? t.Name)).ToList();
            NavList.SelectedItem = NavList.Items.OfType<NavEntry>().FirstOrDefault(e => e.Key == key);
            if (key is not null) MainTabs.SelectedItem = visible.First(t => t.Name == key);
        }
        finally { _navSyncing = false; }
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_navSyncing || NavList.SelectedItem is not NavEntry entry) return;
        SelectTab(entry.Key);
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Selection changes of inner controls (combo boxes, ...) bubble up here; only the tab itself counts.
        if (_navSyncing || e.OriginalSource != MainTabs || MainTabs.SelectedItem is not TabItem tab) return;
        _navSyncing = true;
        try { NavList.SelectedItem = NavList.Items.OfType<NavEntry>().FirstOrDefault(n => n.Key == tab.Name); }
        finally { _navSyncing = false; }
    }

    /// <summary>Buttons on the overview carry the tab key in Tag.</summary>
    private void OpenTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) SelectTab(key);
    }

    private void SelectTab(string key)
    {
        if (MainTabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Name == key) is { } tab) MainTabs.SelectedItem = tab;
    }

    private void ApplyTabs(List<LayoutRow> tabs)
    {
        for (var i = 0; i < tabs.Count; i++)
        {
            if (MainTabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Name == tabs[i].Key) is not { } item) continue;
            var current = MainTabs.Items.IndexOf(item);
            if (current != i)
            {
                MainTabs.Items.Remove(item);
                MainTabs.Items.Insert(i, item);
            }
            item.Header = tabs[i].Title;
            var visible = tabs[i].Visible || tabs[i].Key == LayoutRegistry.AlwaysVisibleTab;
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Sections are wrapped once in a Border that carries the user's visibility, so their own
    /// mode-dependent bindings keep working. Reordering and separators work on the wrappers.
    /// </summary>
    private void ApplySections(List<LayoutRow> sections)
    {
        var hosts = new List<(LayoutRow Row, Border Host)>();
        foreach (var row in sections)
        {
            if (!_sectionHosts.TryGetValue(row.Key, out var host))
            {
                if (FindName(row.Key) is not FrameworkElement element || element.Parent is not Panel parent) continue;
                var index = parent.Children.IndexOf(element);
                parent.Children.Remove(element);
                host = new Border { Child = element, Tag = row.Key };
                host.PreviewMouseLeftButtonDown += Section_Down;
                host.PreviewMouseMove += Section_Move;
                host.PreviewMouseLeftButtonUp += Section_Up;
                ApplyMoveVisual(host);
                parent.Children.Insert(index, host);
                _sectionHosts[row.Key] = host;
                _sectionPanel = parent;
            }
            host.Visibility = row.Visible ? Visibility.Visible : Visibility.Collapsed;
            hosts.Add((row, host));
        }
        if (hosts.Count == 0 || hosts[0].Host.Parent is not Panel panel) return;

        foreach (var separator in _separators) panel.Children.Remove(separator);
        _separators.Clear();
        var positions = hosts.Select(h => panel.Children.IndexOf(h.Host)).OrderBy(p => p).ToList();
        foreach (var (_, host) in hosts) panel.Children.Remove(host);

        var extra = 0;
        for (var i = 0; i < hosts.Count; i++)
        {
            var position = positions[i] + extra;
            if (hosts[i].Row.SeparatorBefore)
            {
                var separator = new Separator { Margin = new Thickness(0, 10, 0, 10) };
                panel.Children.Insert(position, separator);
                _separators.Add(separator);
                position++;
                extra++;
            }
            panel.Children.Insert(position, hosts[i].Host);
        }
    }

    private void Link_Navigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { }
        e.Handled = true;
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
