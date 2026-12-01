using System.Net;
using System.Net.Sockets;
using System.Text;
using LiLO.Core.Ambilight;
using LiLO.Core.Devices;

namespace LiLO.Core.Protocol;

/// <summary>Devices that can open a music-mode channel (no rate limit, no replies).</summary>
public interface IMusicCapable
{
    Task<MusicChannel> OpenMusicAsync(CancellationToken ct = default);
}

/// <summary>
/// Yeelight music mode: the lamp connects back to a local TCP listener and accepts
/// commands without the 60/minute limit. Required for Ambilight and audio sync.
/// </summary>
public sealed class MusicChannel : IColorSink, IWhiteColorSink, IBrightnessSink, IAsyncDisposable
{
    private readonly IYeelightConnection _control;
    private readonly DeviceInfo _info;
    private TcpClient _client;
    private NetworkStream _stream;
    private volatile bool _off;
    private readonly SemaphoreSlim _write = new(1, 1);
    private int _id;

    private MusicChannel(DeviceInfo info, IYeelightConnection control, TcpClient client)
    {
        _info = info;
        _control = control;
        _client = client;
        _stream = client.GetStream();
    }

    /// <summary>Transition used for color changes.</summary>
    public TimeSpan Transition { get; set; } = TimeSpan.FromMilliseconds(80);

    public static async Task<MusicChannel> OpenAsync(DeviceInfo info, IYeelightConnection control, CancellationToken ct) =>
        new(info, control, await ConnectAsync(info, control, ct).ConfigureAwait(false));

    private static async Task<TcpClient> ConnectAsync(DeviceInfo info, IYeelightConnection control, CancellationToken ct)
    {
        var localIp = LocalAddressFor(info.Host, info.Port);
        var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var reply = await control.SendAsync("set_music", [1, localIp.ToString(), port], ct).ConfigureAwait(false);
            if (reply.Count == 0 || reply[0] != "ok") throw new YeelightException("Lamp refused music mode");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new YeelightException("Lamp did not connect back (check the Windows firewall for this app)");
            }
            client.NoDelay = true;
            return client;
        }
        finally { listener.Stop(); }
    }

    private static IPAddress LocalAddressFor(string host, int port)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect(host, port);
        return ((IPEndPoint)probe.LocalEndPoint!).Address;
    }

    public async ValueTask PushAsync(RgbColor color, CancellationToken ct)
    {
        if (_off) return;
        // An all-black value is rejected by some firmware; 1 is visually identical.
        var value = Math.Max(1, color.ToInt());
        await SendAsync("set_rgb", $"[{value},\"smooth\",{(int)Transition.TotalMilliseconds}]", ct).ConfigureAwait(false);
    }

    public async ValueTask SetColorTemperatureAsync(int kelvin, CancellationToken ct)
    {
        if (_off) return;
        await SendAsync("set_ct_abx", $"[{Math.Clamp(kelvin, 1700, 6500)},\"smooth\",{(int)Transition.TotalMilliseconds}]", ct).ConfigureAwait(false);
    }

    public Task SetBrightnessAsync(int percent, CancellationToken ct = default) =>
        _off ? Task.CompletedTask : SendAsync("set_bright", $"[{Math.Clamp(percent, 1, 100)},\"sudden\",0]", ct);

    ValueTask IBrightnessSink.SetBrightnessAsync(int percent, CancellationToken ct) => new(SetBrightnessAsync(percent, ct));

    // Powering off ends music mode on the lamp and closes the socket, so power goes via the
    // control connection and music mode is re-established when the lamp is switched on again.
    async ValueTask IBrightnessSink.SetPowerAsync(bool on, CancellationToken ct)
    {
        if (!on)
        {
            if (_off) return;
            await _control.SendAsync("set_power", ["off", "sudden", 0], ct).ConfigureAwait(false);
            _off = true;
            return;
        }
        if (!_off) return;
        await _control.SendAsync("set_power", ["on", "sudden", 0], ct).ConfigureAwait(false);
        var fresh = await ConnectAsync(_info, _control, ct).ConfigureAwait(false);
        var old = _client;
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try { _client = fresh; _stream = fresh.GetStream(); }
        finally { _write.Release(); }
        old.Dispose();
        _off = false;
    }

    private async Task SendAsync(string method, string parameters, CancellationToken ct)
    {
        var line = Encoding.ASCII.GetBytes($"{{\"id\":{Interlocked.Increment(ref _id)},\"method\":\"{method}\",\"params\":{parameters}}}\r\n");
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try { await _stream.WriteAsync(line, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            throw new YeelightException("Music channel closed", ex);
        }
        finally { _write.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _control.SendAsync("set_music", [0], cts.Token).ConfigureAwait(false);
        }
        catch (Exception) { /* lamp leaves music mode on its own when the socket closes */ }
        _write.Dispose();
    }
}
