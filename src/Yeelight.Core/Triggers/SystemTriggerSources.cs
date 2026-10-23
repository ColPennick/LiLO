using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Yeelight.Core.Triggers;

namespace Yeelight.Core.Triggers;

/// <summary>Publishes "cpu" and "ram" events (Data["value"] in percent) every few seconds.</summary>
public sealed class SystemLoadTriggerSource : ITriggerSource
{
    private readonly TimeSpan _interval;

    public SystemLoadTriggerSource(TimeSpan? interval = null) => _interval = interval ?? TimeSpan.FromSeconds(5);

    public string Name => "SystemLoad";

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        var (prevIdle, prevTotal) = ReadCpuTimes();
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var (idle, total) = ReadCpuTimes();
                var dTotal = total - prevTotal;
                var cpu = dTotal <= 0 ? 0 : 100.0 * (1 - (double)(idle - prevIdle) / dTotal);
                (prevIdle, prevTotal) = (idle, total);

                await publish(TriggerEvent.Create("cpu", ("value", Format(cpu)))).ConfigureAwait(false);
                await publish(TriggerEvent.Create("ram", ("value", Format(ReadMemoryLoad())))).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static string Format(double v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);

    private static (ulong Idle, ulong Total) ReadCpuTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return (0, 0);
        // Kernel time already includes idle time.
        return (idle, kernel + user);
    }

    private static double ReadMemoryLoad()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? status.MemoryLoad : 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }
}

/// <summary>Publishes "process" events (Data["name"], lower-case without .exe) for newly started programs.</summary>
public sealed class ProcessTriggerSource : ITriggerSource
{
    public string Name => "Process";

    public async Task RunAsync(Func<TriggerEvent, Task> publish, CancellationToken ct)
    {
        var known = Snapshot();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var current = Snapshot();
                foreach (var name in current.Except(known))
                    await publish(TriggerEvent.Create("process", ("name", name))).ConfigureAwait(false);
                foreach (var name in known.Except(current))
                    await publish(TriggerEvent.Create("process-stopped", ("name", name))).ConfigureAwait(false);
                known = current;
            }
        }
        catch (OperationCanceledException) { }
    }

    private static HashSet<string> Snapshot()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { names.Add(p.ProcessName); }
            catch (Exception) { }
            finally { p.Dispose(); }
        }
        return names;
    }
}
