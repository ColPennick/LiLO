using System.IO;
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
using LiLO.Core.Protocol;
using LiLO.Core.Scenes;
using LiLO.Core.Scheduling;
using LiLO.Core.Triggers;

namespace LiLO.App;

public partial class App : Application
{
    private IHost? _host;
    private TrayIcon? _tray;
    private Mutex? _singleInstance;
    private CancellationTokenSource? _activationCts;
    private MainWindow? _mainWindow;
    private bool _activationPending;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "LiLO.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            if (!e.Args.Contains("--minimized"))
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await SingleInstanceActivation.RequestAsync(timeout.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
                {
                    ErrorLog.Write(ex);
                    MessageBox.Show("Die laufende LiLO-Instanz konnte nicht geöffnet werden. Bitte öffne oder beende sie über das Tray-Symbol.", "LiLO");
                }
            }
            Shutdown();
            return;
        }
        _activationCts = new CancellationTokenSource();
        _ = SingleInstanceActivation.ListenAsync(async () =>
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (_mainWindow is null) _activationPending = true;
                else TrayIcon.Show(_mainWindow);
            });
        }, _activationCts.Token);
        try { AutostartService.MigrateLegacy(); } catch (Exception) { }
        DispatcherUnhandledException += (_, args) => { ErrorLog.Write(args.Exception); args.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => ErrorLog.Write($"FATAL (terminating={args.IsTerminating}): {args.ExceptionObject}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ErrorLog.Write("Process exit");
        SessionEnding += (_, args) => ErrorLog.Write($"Session ending: {args.ReasonSessionEnding}");
        ErrorLog.Write($"Start v{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}");
        var beat = new System.Threading.Timer(_ =>
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            ErrorLog.Write($"Heartbeat mem={proc.WorkingSet64 / 1048576}MB handles={proc.HandleCount} threads={proc.Threads.Count}");
        }, null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));
        Exit += (_, _) => beat.Dispose();
        TaskScheduler.UnobservedTaskException += (_, args) => { ErrorLog.Write(args.Exception); args.SetObserved(); };

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(s =>
            {
                s.AddSingleton<IConfigurationStore>(_ => new JsonConfigurationStore(JsonConfigurationStore.DefaultPath));
                s.AddSingleton<ConfigurationContext>();
                s.AddSingleton<GoveeLanClient>();
                s.AddSingleton<WindowsLampArrayService>();
                s.AddSingleton<LightDeviceFactory>(sp =>
                {
                    var fallback = DeviceRegistry.DefaultFactory(govee: sp.GetRequiredService<GoveeLanClient>());
                    var lampArrays = sp.GetRequiredService<WindowsLampArrayService>();
                    return info => info.Manufacturer == "Windows Dynamic Lighting" ? lampArrays.Create(info) : fallback(info);
                });
                s.AddSingleton<IDeviceRegistry, DeviceRegistry>();
                s.AddSingleton<IDeviceDiscovery, SsdpDeviceDiscovery>();
                s.AddSingleton<ISceneService, SceneService>();
                s.AddSingleton<IEffectService, EffectService>();
                s.AddSingleton<IActionExecutor, ActionExecutor>();
                s.AddSingleton<ITriggerSource, NetworkAvailabilityTriggerSource>();
                s.AddSingleton<ITriggerSource, CelestialTriggerSource>();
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
            .ConfigureServices(s => s.Configure<HostOptions>(o => o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore))
            .Build();

        await _host.Services.GetRequiredService<ConfigurationContext>().LoadAsync();
        ThemeService.Apply(_host.Services.GetRequiredService<ConfigurationContext>().Current.Settings.Theme);
        await _host.StartAsync();

        var window = _host.Services.GetRequiredService<MainWindow>();
        _mainWindow = window;
        _tray = new TrayIcon(window, window.ViewModel);
        if (_activationPending) { _activationPending = false; TrayIcon.Show(window); }
        else if (!e.Args.Contains("--minimized")) window.Show();
        await window.ViewModel.InitializeAsync();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        ErrorLog.Write($"OnExit code={e.ApplicationExitCode}");
        _activationCts?.Cancel();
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
        Task.WhenAll(
            Supervise("Scheduler", _scheduler.RunAsync, stoppingToken),
            Supervise("Triggers", _triggers.RunAsync, stoppingToken),
            Supervise("Gauges", _gauges.RunAsync, stoppingToken));

    // A faulting service is logged and restarted instead of taking the app down.
    private static async Task Supervise(string name, Func<CancellationToken, Task> run, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await run(ct); return; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                ErrorLog.Write($"{name} crashed, restarting: {ex}");
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { return; }
            }
        }
    }
}


