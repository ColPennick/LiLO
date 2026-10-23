using System.Collections.ObjectModel;
using Yeelight.Core.Devices;
using Yeelight.Core.Persistence;

namespace Yeelight.Core.Effects;

public enum FlowStepKind { Color = 1, ColorTemperature = 2, Pause = 7 }

public enum FlowEndAction { Recover = 0, Stay = 1, TurnOff = 2 }

/// <summary>One step of a lamp-side color flow. Value is an RGB integer (Color) or Kelvin (ColorTemperature).</summary>
public sealed record FlowStep(int DurationMs, FlowStepKind Kind, int Value, int Brightness = -1)
{
    public static FlowStep Color(int ms, RgbColor c, int brightness = -1) => new(ms, FlowStepKind.Color, c.ToInt(), brightness);
    public static FlowStep White(int ms, int kelvin, int brightness = -1) => new(ms, FlowStepKind.ColorTemperature, kelvin, brightness);
    public static FlowStep Pause(int ms) => new(ms, FlowStepKind.Pause, 0, 0);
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

    public int TotalCount => Repeat <= 0 ? 0 : Repeat * Steps.Count;

    public string ToExpression() => string.Join(",", Steps.Select(s =>
    {
        var duration = Math.Max(50, s.DurationMs);
        return s.Kind switch
        {
            FlowStepKind.Color => $"{duration},1,{s.Value & 0xFFFFFF},{Bright(s.Brightness)}",
            FlowStepKind.ColorTemperature => $"{duration},2,{Math.Clamp(s.Value, 1700, 6500)},{Bright(s.Brightness)}",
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
    ];
}

/// <summary>Built-in plus user animations and their execution on lamps.</summary>
public sealed class AnimationService
{
    private readonly ConfigurationContext _config;

    public AnimationService(ConfigurationContext config)
    {
        _config = config;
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

    public Task StartAsync(ColorFlow flow, IEnumerable<ILightDevice> devices, CancellationToken ct = default) =>
        RunAll(devices, d => d.StartFlowAsync(flow, ct));

    public Task StopAsync(IEnumerable<ILightDevice> devices, CancellationToken ct = default) =>
        RunAll(devices, d => d.StopFlowAsync(ct));

    private static async Task RunAll(IEnumerable<ILightDevice> devices, Func<ILightDevice, Task> action)
    {
        var results = await Task.WhenAll(devices.Select(async d =>
        {
            try { await action(d).ConfigureAwait(false); return true; }
            catch (Exception ex) when (ex is not OperationCanceledException) { return false; }
        })).ConfigureAwait(false);
        if (results.Length > 0 && results.All(r => !r)) throw new Protocol.YeelightException("Keine Lampe erreichbar");
    }
}
