using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using LiLO.Core.Devices;

namespace LiLO.Core.Protocol;

/// <summary>Govee replies to UDP port 4002, regardless of the request's source port.</summary>
public sealed class GoveeLanClient
{
    private readonly SemaphoreSlim _receiveGate = new(1, 1);
    private readonly int _responsePort;
    private readonly int _commandPort;
    private readonly int _discoveryPort;

    public GoveeLanClient(int responsePort = 4002, int commandPort = 4003, int discoveryPort = 4001)
    {
        _responsePort = responsePort;
        _commandPort = commandPort;
        _discoveryPort = discoveryPort;
    }

    public async Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(TimeSpan timeout, IPAddress? address = null, CancellationToken ct = default)
    {
        await _receiveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var udp = new UdpClient(_responsePort);
            var request = Packet("scan", new { account_topic = "reserve" });
            if (address is not null)
                await udp.SendAsync(request, new IPEndPoint(address, _discoveryPort), ct).ConfigureAwait(false);
            else
            {
                var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), _discoveryPort);
                var sent = 0;
                SocketException? lastError = null;
                foreach (var ip in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork))
                {
                    try
                    {
                        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                        await udp.SendAsync(request, target, ct).ConfigureAwait(false);
                        sent++;
                    }
                    catch (SocketException ex) { lastError = ex; }
                }
                if (sent == 0) throw new InvalidOperationException("Govee-Suche konnte auf keiner IPv4-Schnittstelle gesendet werden.", lastError);
            }

            var found = new Dictionary<string, DeviceInfo>(StringComparer.OrdinalIgnoreCase);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    var packet = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (address is not null && !packet.RemoteEndPoint.Address.Equals(address)) continue;
                    var device = ParseDiscovery(packet.Buffer, packet.RemoteEndPoint.Address);
                    if (device is not null) found[device.Id] = device;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            return found.Values.ToList();
        }
        finally { _receiveGate.Release(); }
    }

    public async Task<DeviceState> GetStateAsync(string host, CancellationToken ct = default)
    {
        var address = ParseAddress(host);
        await _receiveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var udp = new UdpClient(_responsePort);
            await udp.SendAsync(Packet("devStatus", new { }), new IPEndPoint(address, _commandPort), ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                while (true)
                {
                    var packet = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                    if (!packet.RemoteEndPoint.Address.Equals(address)) continue;
                    var state = ParseState(packet.Buffer);
                    if (state is not null) return state;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("Govee-Lampe antwortet nicht auf die lokale Statusabfrage.");
            }
        }
        finally { _receiveGate.Release(); }
    }

    public async Task SendAsync(string host, string command, object data, CancellationToken ct = default)
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        await udp.SendAsync(Packet(command, data), new IPEndPoint(ParseAddress(host), _commandPort), ct).ConfigureAwait(false);
    }

    private static IPAddress ParseAddress(string host) =>
        IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetwork
            ? address : throw new ArgumentException("Govee-LAN benötigt eine IPv4-Adresse.", nameof(host));

    private static byte[] Packet(string command, object data) =>
        JsonSerializer.SerializeToUtf8Bytes(new { msg = new { cmd = command, data } });

    private static DeviceInfo? ParseDiscovery(byte[] packet, IPAddress sender)
    {
        try
        {
            using var doc = JsonDocument.Parse(packet);
            var msg = doc.RootElement.GetProperty("msg");
            if (msg.GetProperty("cmd").GetString() != "scan") return null;
            var data = msg.GetProperty("data");
            var id = data.GetProperty("device").GetString();
            var sku = data.GetProperty("sku").GetString();
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(sku)) return null;
            return new DeviceInfo
            {
                Id = $"govee-{id}", Name = $"Govee {sku}", Host = sender.ToString(),
                Port = 4003, Model = sku, Manufacturer = "Govee",
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    private static DeviceState? ParseState(byte[] packet)
    {
        try
        {
            using var doc = JsonDocument.Parse(packet);
            var msg = doc.RootElement.GetProperty("msg");
            if (msg.GetProperty("cmd").GetString() != "devStatus") return null;
            var data = msg.GetProperty("data");
            var power = data.GetProperty("onOff").GetInt32();
            var brightness = data.GetProperty("brightness").GetInt32();
            var kelvin = data.GetProperty("colorTemInKelvin").GetInt32();
            var color = data.GetProperty("color");
            var rgb = new RgbColor(color.GetProperty("r").GetByte(), color.GetProperty("g").GetByte(), color.GetProperty("b").GetByte());
            if (power is < 0 or > 1 || brightness is < 0 or > 100 || kelvin < 0) return null;
            var hsv = rgb.ToHsv();
            return new DeviceState(power == 1, brightness, kelvin > 0 ? ColorMode.ColorTemperature : ColorMode.Rgb,
                kelvin, rgb, hsv.Hue, hsv.Saturation);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }
}
