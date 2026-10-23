using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using LiLO.App.Services;
using LiLO.App.ViewModels;
using LiLO.Core.Devices;
using LiLO.Core.Discovery;
using LiLO.Core.Effects;
using LiLO.Core.Persistence;
using LiLO.Core.Presets;
using LiLO.Core.Scenes;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;

namespace LiLO.App;

public partial class App : Application
{
    private IHost? _host;
    private TrayIcon? _tray;
    private Mutex? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "LiLO.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("LiLO läuft bereits (siehe Infobereich der Taskleiste).", "LiLO");
            Shutdown();
            return;
        }
        try { AutostartService.MigrateLegacy(); } catch (Exception) { }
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
                s.AddSingleton<ITriggerSource, ProcessTriggerSource>(); s.AddSingleton<ITriggerSource, SystemStateTriggerSource>(); s.AddSingleton<ITriggerSource, DownloadTriggerSource>();
                s.AddSingleton<SchedulerService>();
                s.AddSingleton<PresetService>();
                s.AddSingleton<AnimationService>();
                s.AddSingleton<TriggerEngine>(); s.AddSingleton<LiLO.Core.Ambilight.IScreenCaptureSource, GdiScreenCapture>(); s.AddSingleton<LiLO.Core.Sync.SyncService>(); s.AddSingleton<LiLO.Core.Gauges.GaugeService>();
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
    private readonly TriggerEngine _triggers; private readonly LiLO.Core.Gauges.GaugeService _gauges;

    public BackgroundRunner(SchedulerService scheduler, TriggerEngine triggers, LiLO.Core.Gauges.GaugeService gauges, LiLO.Core.Sync.SyncService sync)
    {
        _scheduler = scheduler;
        _triggers = triggers; _gauges = gauges; _sync = sync;
    }

    private readonly LiLO.Core.Sync.SyncService _sync;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _sync.StopAsync();
        await base.StopAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(_scheduler.RunAsync(stoppingToken), _triggers.RunAsync(stoppingToken), _gauges.RunAsync(stoppingToken));
}


