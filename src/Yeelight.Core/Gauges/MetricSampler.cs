using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Yeelight.Core.Gauges;

public sealed record MetricInfo(string Key, string Label, string Unit, double DefaultMin, double DefaultMax);

public static class MetricCatalog
{
    public static IReadOnlyList<MetricInfo> All { get; } =
    [
        new("cpu", "CPU-Auslastung", "%", 0, 100),
        new("ram", "RAM-Belegung", "%", 0, 100),
        new("gpu", "GPU-Auslastung (3D)", "%", 0, 100),
        new("disk", "Systemlaufwerk belegt", "%", 0, 100),
        new("battery", "Akkuladung", "%", 0, 100),
        new("net-down", "Netzwerk Download", "Mbit/s", 0, 100),
        new("net-up", "Netzwerk Upload", "Mbit/s", 0, 20),
    ];
}

/// <summary>Reads system metrics. Stateful (CPU and network need deltas), so use one instance per consumer.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class MetricSampler
{
    private ulong _prevIdle, _prevTotal;
    private long _prevRx, _prevTx;
    private long _prevNetTicks;
    private double _down, _up;
    private readonly Dictionary<string, PerformanceCounter> _gpu = new();
    private long _gpuRefresh;

    /// <summary>Returns the current value or null when the metric is unavailable on this machine.</summary>
    public double? Read(string key)
    {
        try
        {
            return key switch
            {
                "cpu" => Cpu(),
                "ram" => Ram(),
                "gpu" => Gpu(),
                "disk" => Disk(),
                "battery" => Battery(),
                "net-down" => Net().Down,
                "net-up" => Net().Up,
                _ => null,
            };
        }
        catch (Exception) { return null; }
    }

    private double Cpu()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        var total = kernel + user;
        var dTotal = total - _prevTotal;
        var dIdle = idle - _prevIdle;
        var first = _prevTotal == 0;
        (_prevIdle, _prevTotal) = (idle, total);
        return first || dTotal == 0 ? 0 : Math.Clamp(100.0 * (1 - (double)dIdle / dTotal), 0, 100);
    }

    private static double Ram()
    {
        var s = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        return NativeMethods.GlobalMemoryStatusEx(ref s) ? s.MemoryLoad : 0;
    }

    private static double? Disk()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        if (root is null) return null;
        var d = new DriveInfo(root);
        return 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
    }

    private static double? Battery()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var s) || s.BatteryFlag == 128 || s.BatteryLifePercent == 255) return null;
        return s.BatteryLifePercent;
    }

    private (double Down, double Up) Net()
    {
        long rx = 0, tx = 0;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var st = nic.GetIPv4Statistics();
            rx += st.BytesReceived;
            tx += st.BytesSent;
        }
        var now = Stopwatch.GetTimestamp();
        if (_prevNetTicks != 0)
        {
            var secs = (now - _prevNetTicks) / (double)Stopwatch.Frequency;
            // Several net-* reads within the same tick reuse the last result.
            if (secs >= 0.5)
            {
                _down = Math.Max(0, (rx - _prevRx) * 8 / 1e6 / secs);
                _up = Math.Max(0, (tx - _prevTx) * 8 / 1e6 / secs);
                (_prevRx, _prevTx, _prevNetTicks) = (rx, tx, now);
            }
        }
        else (_prevRx, _prevTx, _prevNetTicks) = (rx, tx, now);
        return (_down, _up);
    }

    private double? Gpu()
    {
        var now = Environment.TickCount64;
        if (_gpu.Count == 0 || now - _gpuRefresh > 30_000)
        {
            _gpuRefresh = now;
            var names = new PerformanceCounterCategory("GPU Engine").GetInstanceNames().Where(n => n.Contains("engtype_3D")).ToHashSet();
            foreach (var gone in _gpu.Keys.Where(k => !names.Contains(k)).ToList()) { _gpu[gone].Dispose(); _gpu.Remove(gone); }
            foreach (var n in names.Where(n => !_gpu.ContainsKey(n)))
                _gpu[n] = new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true);
        }
        if (_gpu.Count == 0) return null;
        double sum = 0;
        foreach (var (name, c) in _gpu.ToList())
        {
            try { sum += c.NextValue(); }
            catch (Exception) { c.Dispose(); _gpu.Remove(name); }
        }
        return Math.Clamp(sum, 0, 100);
    }
}

internal static class NativeMethods
{
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("user32.dll")]
    internal static extern bool GetLastInputInfo(ref LastInputInfo info);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }
}
