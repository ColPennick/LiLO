using System.Globalization;
using System.Threading.Channels;
using Microsoft.Win32;
using Yeelight.Core.Gauges;

namespace Yeelight.Core.Triggers;

/// <summary>
/// Publishes events: "battery" and "disk" (Data["value"] in %), "idle" (minutes without input),
/// "idle-return" (input after a long pause), "power" (state=ac|battery), "session" (state=locked|unlocked)
/// and "system" (state=resume|suspend).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SystemStateTriggerSource : ITriggerSource
{
    private readonly MetricSampler _sampler = new();

    public string Name => "SystemState";

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;

        // SystemEvents callbacks run on a message-pump thread; hand them over to this loop.
        var events = Channel.CreateUnbounded<TriggerEvent>();
        void Session(object? _, SessionSwitchEventArgs a)
        {
            var state = a.Reason switch
            {
                SessionSwitchReason.SessionLock => "locked",
                SessionSwitchReason.SessionUnlock => "unlocked",
                _ => null,
            };
            if (state is not null) events.Writer.TryWrite(TriggerEvent.Create("session", ("state", state)));
        }
        void Power(object? _, PowerModeChangedEventArgs a)
        {
            var state = a.Mode switch { PowerModes.Resume => "resume", PowerModes.Suspend => "suspend", _ => null };
            if (state is not null) events.Writer.TryWrite(TriggerEvent.Create("system", ("state", state)));
        }
        SystemEvents.SessionSwitch += Session;
        SystemEvents.PowerModeChanged += Power;

        var pump = Task.Run(async () =>
        {
            await foreach (var e in events.Reader.ReadAllAsync(ct).ConfigureAwait(false)) await publish(e).ConfigureAwait(false);
        }, ct);

        string? lastPower = null;
        var lastIdle = TimeSpan.Zero;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_sampler.Read("battery") is { } battery)
                    await publish(TriggerEvent.Create("battery", ("value", Fmt(battery)))).ConfigureAwait(false);
                if (_sampler.Read("disk") is { } disk)
                    await publish(TriggerEvent.Create("disk", ("value", Fmt(disk)))).ConfigureAwait(false);

                if (NativeMethods.GetSystemPowerStatus(out var ps) && ps.AcLineStatus is 0 or 1)
                {
                    var state = ps.AcLineStatus == 1 ? "ac" : "battery";
                    if (lastPower is not null && lastPower != state)
                        await publish(TriggerEvent.Create("power", ("state", state))).ConfigureAwait(false);
                    lastPower = state;
                }

                var idle = IdleTime();
                if (idle.TotalMinutes >= 1)
                    await publish(TriggerEvent.Create("idle", ("value", Fmt(idle.TotalMinutes)))).ConfigureAwait(false);
                else if (lastIdle.TotalMinutes >= 1)
                    await publish(TriggerEvent.Create("idle-return", ("minutes", Fmt(lastIdle.TotalMinutes)))).ConfigureAwait(false);
                lastIdle = idle;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            SystemEvents.SessionSwitch -= Session;
            SystemEvents.PowerModeChanged -= Power;
            events.Writer.TryComplete();
            try { await pump.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    private static string Fmt(double v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);

    private static TimeSpan IdleTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        if (!NativeMethods.GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds((uint)Environment.TickCount - info.Time);
    }
}

/// <summary>Publishes a "download" event (Data["name"]) when a browser finishes a file in the Downloads folder.</summary>
public sealed class DownloadTriggerSource : ITriggerSource
{
    private static readonly string[] PartialExtensions = [".crdownload", ".part", ".tmp", ".download", ".partial", ".opdownload"];

    public string Name => "Downloads";

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(folder)) return;

        var events = Channel.CreateUnbounded<string>();
        using var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
        watcher.Renamed += (_, e) =>
        {
            var wasPartial = PartialExtensions.Contains(Path.GetExtension(e.OldName ?? ""), StringComparer.OrdinalIgnoreCase);
            var isPartial = PartialExtensions.Contains(Path.GetExtension(e.Name ?? ""), StringComparer.OrdinalIgnoreCase);
            if (wasPartial && !isPartial) events.Writer.TryWrite(e.Name ?? "");
        };
        watcher.EnableRaisingEvents = true;

        try
        {
            await foreach (var name in events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                await publish(TriggerEvent.Create("download", ("name", name))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }
}
