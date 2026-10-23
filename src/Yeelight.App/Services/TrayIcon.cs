using System.Drawing;
using System.Windows.Forms;
using Yeelight.App.ViewModels;

namespace Yeelight.App.Services;

/// <summary>Notification-area icon: left click shows the window, menu offers all on/off and exit.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;

    private static Icon LoadIcon()
    {
        var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
        return info is null ? SystemIcons.Application : new Icon(info.Stream, SystemInformation.SmallIconSize);
    }

    public TrayIcon(MainWindow window, MainViewModel vm)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Öffnen", null, (_, _) => Show(window));
        menu.Items.Add("Alle an", null, (_, _) => vm.AllOnCommand.Execute(null));
        menu.Items.Add("Alle aus", null, (_, _) => vm.AllOffCommand.Execute(null));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) =>
        {
            window.AllowClose = true;
            System.Windows.Application.Current.Shutdown();
        });

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "LiLO",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Show(window); };
    }

    private static void Show(MainWindow window)
    {
        window.Show();
        if (window.WindowState == System.Windows.WindowState.Minimized) window.WindowState = System.Windows.WindowState.Normal;
        window.Activate();
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
