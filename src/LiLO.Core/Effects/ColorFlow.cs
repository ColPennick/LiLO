using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using LiLO.Core.Devices;
using LiLO.Core.Persistence;
using LiLO.Core.Scenes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LiLO.Core.Effects;

public enum FlowStepKind { Color = 1, ColorTemperature = 2, Pause = 7, Off = 8 }

public enum FlowEndAction { Recover = 0, Stay = 1, TurnOff = 2 }

/// <summary>One step of a lamp-side color flow. Value is an RGB integer (Color) or Kelvin (ColorTemperature).</summary>
public sealed record FlowStep(int DurationMs, FlowStepKind Kind, int Value, int Brightness = -1)
{
    public static FlowStep Color(int ms, RgbColor c, int brightness = -1) => new(ms, FlowStepKind.Color, c.ToInt(), brightness);
    public static FlowStep White(int ms, int kelvin, int brightness = -1) => new(ms, FlowStepKind.ColorTemperature, kelvin, brightness);
    public static FlowStep Pause(int ms) => new(ms, FlowStepKind.Pause, 0, 0);
    public static FlowStep Off(int ms) => new(ms, FlowStepKind.Off, 0, 0);
}

/// <summary>
/// Animation executed by the lamp itself (start_cf): smooth, flicker-free and not subject to the 60 commands/minute limit.
/// </summary>
public sealed record ColorFlow
{
    public required string Name { get; init; }

    /// <summary>Number of full repetitions, 0 = endless.</summary>
    public int Repeat { get; init; }
    public FlowEndAction EndAction { get; init; } = FlowEndAction.Recover;
    public List<FlowStep> Steps { get; init; } = new();
    public bool IsBuiltIn { get; init; }

    /// <summary>Speed factor: 2 plays twice as fast, 0.5 half as fast. The lamp minimum per step is 50 ms.</summary>
    public double Speed { get; init; } = 1;

    public int TotalCount => Repeat <= 0 ? 0 : Repeat * Steps.Count;

    public string ToExpression() => string.Join(",", Steps.Select(s =>
    {
        var duration = Math.Max(50, (int)Math.Round(s.DurationMs / Math.Clamp(Speed, 0.05, 50)));
        return s.Kind switch
        {
            FlowStepKind.Color => $"{duration},1,{s.Value & 0xFFFFFF},{Bright(s.Brightness)}",
            FlowStepKind.ColorTemperature => $"{duration},2,{Math.Clamp(s.Value, 1700, 6500)},{Bright(s.Brightness)}",
            FlowStepKind.Off => throw new NotSupportedException("Aus-Schritte benötigen eine lokale Animation."),
            _ => $"{duration},7,0,0",
        };
    }));

    private static int Bright(int b) => b < 1 ? -1 : Math.Min(b, 100);
}

public static class BuiltInFlows
{
    private static readonly RgbColor Red = new(255, 0, 0), Blue = new(0, 0, 255);

    public static IReadOnlyList<ColorFlow> All { get; } =
    [
        new() { Name = "Kerze", IsBuiltIn = true, EndAction = FlowEndAction.Recover, Steps =
            [FlowStep.White(800, 1900, 40), FlowStep.White(500, 2100, 70), FlowStep.White(700, 1800, 35), FlowStep.White(400, 2000, 60), FlowStep.White(900, 1900, 45)] },
        new() { Name = "Pulsieren (Rot)", IsBuiltIn = true, Steps = [FlowStep.Color(1000, Red, 100), FlowStep.Color(1000, Red, 10)] },
        new() { Name = "Atmen (Warmweiß)", IsBuiltIn = true, Steps = [FlowStep.White(2500, 2700, 100), FlowStep.White(2500, 2700, 10)] },
        new() { Name = "Polizei", IsBuiltIn = true, Steps = [FlowStep.Color(400, Red, 100), FlowStep.Color(400, Blue, 100)] },
        new() { Name = "Regenbogen", IsBuiltIn = true, Steps = Enumerable.Range(0, 6)
            .Select(i => FlowStep.Color(1500, RgbColor.FromHsv(i * 60, 100, 100), 100)).ToList() },
        new() { Name = "Party", IsBuiltIn = true, Steps =
            [FlowStep.Color(600, new(255, 0, 80), 100), FlowStep.Color(600, new(0, 200, 255), 100), FlowStep.Color(600, new(160, 32, 240), 100), FlowStep.Color(600, new(255, 200, 0), 100)] },
        new() { Name = "Sonnenaufgang (2 Min.)", IsBuiltIn = true, Repeat = 1, EndAction = FlowEndAction.Stay, Steps =
            [FlowStep.Color(50, new(255, 40, 0), 1), FlowStep.Color(60000, new(255, 128, 0), 50), FlowStep.White(60000, 4000, 100)] },
        new() { Name = "Stroboskop (weiß)", IsBuiltIn = true, Steps = [FlowStep.White(50, 6500, 100), FlowStep.White(50, 6500, 1)] },
        new() { Name = "Stroboskop (bunt)", IsBuiltIn = true, Steps =
            [FlowStep.Color(50, Red, 100), FlowStep.Color(50, Red, 1), FlowStep.Color(50, new(0, 255, 0), 100), FlowStep.Color(50, new(0, 255, 0), 1),
             FlowStep.Color(50, Blue, 100), FlowStep.Color(50, Blue, 1)] },
        new() { Name = "Blitzlicht", IsBuiltIn = true, Steps = [FlowStep.White(50, 6500, 100), FlowStep.White(1500, 6500, 1)] },
        new() { Name = "Gewitter", IsBuiltIn = true, Steps =
            [FlowStep.Color(2500, new(20, 20, 70), 5), FlowStep.White(60, 6500, 100), FlowStep.Color(120, new(20, 20, 70), 5), FlowStep.White(60, 6500, 100),
             FlowStep.Color(3500, new(20, 20, 70), 5), FlowStep.White(80, 6500, 100), FlowStep.Color(1800, new(20, 20, 70), 5)] },
        new() { Name = "Feuer", IsBuiltIn = true, Steps =
            [FlowStep.Color(300, new(255, 60, 0), 90), FlowStep.Color(200, new(255, 120, 0), 60), FlowStep.Color(350, new(255, 30, 0), 100), FlowStep.Color(250, new(255, 90, 0), 50),
             FlowStep.Color(300, new(255, 40, 0), 80), FlowStep.Color(450, new(255, 150, 0), 70)] },
        new() { Name = "Herzschlag", IsBuiltIn = true, Steps =
            [FlowStep.Color(150, Red, 100), FlowStep.Color(150, Red, 20), FlowStep.Color(150, Red, 90), FlowStep.Color(700, Red, 5)] },
        new() { Name = "Ozean", IsBuiltIn = true, Steps =
            [FlowStep.Color(3000, new(0, 80, 255), 70), FlowStep.Color(3000, new(0, 200, 220), 90), FlowStep.Color(3000, new(0, 40, 140), 50), FlowStep.Color(3000, new(0, 160, 120), 80)] },
        new() { Name = "Nordlicht", IsBuiltIn = true, Steps =
            [FlowStep.Color(4000, new(0, 255, 100), 80), FlowStep.Color(4000, new(0, 200, 200), 70), FlowStep.Color(4000, new(120, 60, 255), 70), FlowStep.Color(4000, new(0, 255, 160), 90)] },
        new() { Name = "Disco", IsBuiltIn = true, Steps = Enumerable.Range(0, 12)
            .Select(i => FlowStep.Color(250, RgbColor.FromHsv(i * 30, 100, 100), 100)).ToList() },
        new() { Name = "Weihnachten", IsBuiltIn = true, Steps =
            [FlowStep.Color(1500, new(255, 0, 0), 100), FlowStep.Color(1500, new(0, 255, 0), 100), FlowStep.Color(1500, new(255, 180, 0), 100)] },
        new() { Name = "Halloween", IsBuiltIn = true, Steps =
            [FlowStep.Color(1200, new(255, 90, 0), 100), FlowStep.Color(1200, new(140, 0, 255), 80), FlowStep.Color(1200, new(0, 255, 0), 60)] },
        new() { Name = "Notruf (Orange)", IsBuiltIn = true, Steps = [FlowStep.Color(500, new(255, 120, 0), 100), FlowStep.Color(500, new(255, 120, 0), 5)] },
        new() { Name = "Lava", IsBuiltIn = true, Steps =
            [FlowStep.Color(3500, new(255, 20, 0), 90), FlowStep.Color(3500, new(255, 100, 0), 60), FlowStep.Color(3500, new(160, 0, 20), 40), FlowStep.Color(3500, new(255, 60, 0), 100)] },
        new() { Name = "Sonnenuntergang", IsBuiltIn = true, Steps =
            [FlowStep.Color(6000, new(255, 160, 0), 80), FlowStep.Color(6000, new(255, 70, 0), 60), FlowStep.Color(6000, new(220, 0, 80), 40), FlowStep.Color(6000, new(110, 0, 140), 25)] },
        new() { Name = "Farbwechsel sanft", IsBuiltIn = true, Steps = Enumerable.Range(0, 12)
            .Select(i => FlowStep.Color(4000, RgbColor.FromHsv(i * 30, 90, 100), 70)).ToList() },
    ];
}

/// <summary>Built-in plus user animations and their execution on lamps.</summary>
public sealed class AnimationService : IAsyncDisposable, IDisposable
{
    private readonly ConfigurationContext _config;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _localGate = new(1, 1);
    private readonly ConcurrentDictionary<string, LocalFlow> _localFlows = new();

    public AnimationService(ConfigurationContext config, ILogger<AnimationService>? logger = null)
    {
        _config = config;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        Reload();
    }

    public ObservableCollection<ColorFlow> Items { get; } = new();

    public void Reload()
    {
        Items.Clear();
        foreach (var f in BuiltInFlows.All) Items.Add(f);
        foreach (var f in _config.Current.Flows) Items.Add(f);
    }

    public async Task SaveAsync(ColorFlow flow)
    {
        var f = flow with { IsBuiltIn = false };
        await _config.UpdateAsync(c =>
        {
            var i = c.Flows.FindIndex(x => x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) c.Flows[i] = f; else c.Flows.Add(f);
        }).ConfigureAwait(true);
        Reload();
    }

    public async Task DeleteAsync(ColorFlow flow)
    {
        if (flow.IsBuiltIn) return;
        await _config.UpdateAsync(c => c.Flows.RemoveAll(x => x.Name == flow.Name)).ConfigureAwait(true);
        Reload();
    }

    public async Task StartAsync(ColorFlow flow, IEnumerable<ILightDevice> devices, CancellationToken ct = default)
    {
        var targets = devices.DistinctBy(d => d.Info.Id).ToList();
        var local = flow.Steps.Any(s => s.Kind == FlowStepKind.Off);
        if (local && flow.Steps.Any(s => s.DurationMs / Math.Clamp(flow.Speed, 0.05, 50) < 3000))
            throw new ArgumentException("Animationen mit Aus-Schritten benötigen mindestens 3 Sekunden pro Schritt, um das Lampen-Befehlslimit einzuhalten.");
        await _localGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var device in targets) await StopLocalAsync(device.Info.Id).ConfigureAwait(false);
            if (!local) await RunAll(targets, d => d.StartFlowAsync(flow, ct)).ConfigureAwait(false);
            else await RunAll(targets, async d =>
            {
                var previous = (await d.GetStateAsync(ct).ConfigureAwait(false)).ToLightState();
                var cancellation = new CancellationTokenSource();
                var task = RunLocalAsync(d, flow, previous, cancellation.Token);
                _localFlows[d.Info.Id] = new LocalFlow(cancellation, task);
            }).ConfigureAwait(false);
        }
        finally { _localGate.Release(); }
    }

    public async Task StopAsync(IEnumerable<ILightDevice> devices, CancellationToken ct = default)
    {
        var targets = devices.DistinctBy(d => d.Info.Id).ToList();
        await _localGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var native = new List<ILightDevice>();
            foreach (var device in targets)
                if (!await StopLocalAsync(device.Info.Id).ConfigureAwait(false)) native.Add(device);
            await RunAll(native, d => d.StopFlowAsync(ct)).ConfigureAwait(false);
        }
        finally { _localGate.Release(); }
    }

    private async Task RunLocalAsync(ILightDevice device, ColorFlow flow, LightState previous, CancellationToken ct)
    {
        try
        {
            var repetitions = 0;
            while (flow.Repeat <= 0 || repetitions++ < flow.Repeat)
            {
                foreach (var step in flow.Steps)
                {
                    var duration = TimeSpan.FromMilliseconds(Math.Max(50, step.DurationMs / Math.Clamp(flow.Speed, 0.05, 50)));
                    var state = step.Kind switch
                    {
                        FlowStepKind.Color => LightSelection.Rgb(RgbColor.FromInt(step.Value), step.Brightness < 1 ? 100 : step.Brightness),
                        FlowStepKind.ColorTemperature => LightSelection.White(step.Value, step.Brightness < 1 ? 100 : step.Brightness),
                        FlowStepKind.Off => LightSelection.Off(),
                        _ => null,
                    };
                    if (state is not null) await device.ApplyAsync(state, duration, ct).ConfigureAwait(false);
                    await Task.Delay(duration, ct).ConfigureAwait(false);
                }
            }
            if (flow.EndAction == FlowEndAction.Recover)
                await device.ApplyAsync(previous, TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false);
            else if (flow.EndAction == FlowEndAction.TurnOff)
                await device.SetPowerAsync(false, null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogWarning(ex, "Lokale Animation '{Flow}' für {Device} fehlgeschlagen", flow.Name, device.Info.Name); }
    }

    private async Task<bool> StopLocalAsync(string id)
    {
        if (!_localFlows.TryRemove(id, out var local)) return false;
        local.Cancellation.Cancel();
        await local.Task.ConfigureAwait(false);
        local.Cancellation.Dispose();
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _localGate.WaitAsync().ConfigureAwait(false);
        try { foreach (var id in _localFlows.Keys.ToArray()) await StopLocalAsync(id).ConfigureAwait(false); }
        finally { _localGate.Release(); _localGate.Dispose(); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed record LocalFlow(CancellationTokenSource Cancellation, Task Task);

    private static async Task RunAll(IEnumerable<ILightDevice> devices, Func<ILightDevice, Task> action)
    {
        var results = await Task.WhenAll(devices.Select(async d =>
        {
            try { await action(d).ConfigureAwait(false); return (Success: true, Unsupported: false); }
            catch (NotSupportedException) { return (Success: false, Unsupported: true); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (Success: false, Unsupported: false); }
        })).ConfigureAwait(false);
        if (results.Any(r => r.Unsupported))
            throw new NotSupportedException("Mindestens eine Lampe unterstützt keine LiLO-Animationen; andere Lampen können den Befehl bereits ausgeführt haben.");
        if (results.Length > 0 && results.All(r => !r.Success)) throw new Protocol.YeelightException("Keine Lampe erreichbar");
    }
}
