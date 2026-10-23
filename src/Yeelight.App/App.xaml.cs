using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Yeelight.App.ViewModels;
using Yeelight.Core.Devices;
using Yeelight.Core.Discovery;
using Yeelight.Core.Effects;
using Yeelight.Core.Persistence;
using Yeelight.Core.Scenes;
using Yeelight.Core.Scheduling;
using Yeelight.Core.Triggers;

namespace Yeelight.App;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
                s.AddSingleton<SchedulerService>();
                s.AddSingleton<TriggerEngine>();
                s.AddHostedService<BackgroundRunner>();
                s.AddSingleton<MainViewModel>();
                s.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.Services.GetRequiredService<ConfigurationContext>().LoadAsync();
        await _host.StartAsync();

        var window = _host.Services.GetRequiredService<MainWindow>();
        window.Show();
        await window.ViewModel.InitializeAsync();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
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
