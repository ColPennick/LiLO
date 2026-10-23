using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yeelight.App.Services;
using Yeelight.App.ViewModels;
using Yeelight.Core.Devices;
using Yeelight.Core.Discovery;
using Yeelight.Core.Effects;
using Yeelight.Core.Persistence;
using Yeelight.Core.Presets;
using Yeelight.Core.Scenes;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.App;

public partial class App : Application
{
    private IHost? _host;
    private TrayIcon? _tray;
    private Mutex? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "YeelightControl.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Yeelight Control läuft bereits (siehe Infobereich der Taskleiste).", "Yeelight Control");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) => { ErrorLog.Write(args.Exception); args.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, args) => { ErrorLog.Write(args.Exception); args.SetObserved(); };

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(s =>
            {
                s.AddSingleton<IConfigurationStore>(_ => new JsonConfigurationStore(JsonConfigurationStore.DefaultPath));
                s.AddSingleton<ConfigurationContext>();
                s.AddSingleton(DeviceRegistry.DefaultFactory());
                s.AddSingleton<IDeviceRegistry, DeviceRegistry>();
                s.AddSingleton<IDeviceDiscovery, SsdpDeviceDiscovery>();
                s.AddSingleton<ISceneService, SceneService>();
                s.AddSingleton<IEffectService, EffectService>();
                s.AddSingleton<IActionExecutor, ActionExecutor>();
                s.AddSingleton<ITriggerSource, NetworkAvailabilityTriggerSource>();
                s.AddSingleton<ITriggerSource, SystemLoadTriggerSource>();
                s.AddSingleton<ITriggerSource, ProcessTriggerSource>();
                s.AddSingleton<SchedulerService>();
                s.AddSingleton<PresetService>();
                s.AddSingleton<AnimationService>();
                s.AddSingleton<TriggerEngine>();
                s.AddHostedService<BackgroundRunner>();
                s.AddSingleton<IDialogService, DialogService>();
                s.AddSingleton<MainViewModel>();
                s.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.Services.GetRequiredService<ConfigurationContext>().LoadAsync();
        ThemeService.Apply(_host.Services.GetRequiredService<ConfigurationContext>().Current.Settings.Theme);
        await _host.StartAsync();

        var window = _host.Services.GetRequiredService<MainWindow>();
        _tray = new TrayIcon(window, window.ViewModel);
        if (!e.Args.Contains("--minimized")) window.Show();
        await window.ViewModel.InitializeAsync();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _singleInstance?.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(3));
            _host.Dispose();
        }
        base.OnExit(e);
    }
}

/// <summary>Runs scheduler and trigger engine for the lifetime of the app.</summary>
internal sealed class BackgroundRunner : BackgroundService
{
    private readonly SchedulerService _scheduler;
    private readonly TriggerEngine _triggers;

    public BackgroundRunner(SchedulerService scheduler, TriggerEngine triggers)
    {
        _scheduler = scheduler;
        _triggers = triggers;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(_scheduler.RunAsync(stoppingToken), _triggers.RunAsync(stoppingToken));
}


