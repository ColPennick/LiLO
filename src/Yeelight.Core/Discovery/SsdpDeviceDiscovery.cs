using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Yeelight.Core.Devices;

namespace Yeelight.Core.Discovery;

public interface IDeviceDiscovery
{
    Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>SSDP-style multicast discovery (239.255.255.250:1982, ST: wifi_bulb).</summary>
public sealed class SsdpDeviceDiscovery : IDeviceDiscovery
{
    private const string Request =
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1982\r\nMAN: \"ssdp:discover\"\r\nST: wifi_bulb\r\n\r\n";

    public async Task<IReadOnlyList<DeviceInfo>> DiscoverAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var found = new Dictionary<string, DeviceInfo>();
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1982);
        var payload = Encoding.ASCII.GetBytes(Request);

        // Send on every IPv4 interface; Windows otherwise picks one and may miss the LAN adapter.
        foreach (var local in LocalIPv4Addresses())
        {
            try
            {
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                await udp.SendAsync(payload, target, ct).ConfigureAwait(false);
            }
            catch (SocketException) { }
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var result = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                var info = ParseResponse(Encoding.ASCII.GetString(result.Buffer));
                if (info is not null) found[info.Id] = info;
            }
        }
        catch (OperationCanceledException) { }

        return found.Values.ToList();
    }

    private static IEnumerable<IPAddress> LocalIPv4Addresses() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                        && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork);

    public static DeviceInfo? ParseResponse(string text)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf(':');
            if (idx > 0) headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }

        if (!headers.TryGetValue("Location", out var location) || !headers.TryGetValue("id", out var id)) return null;
        if (!location.StartsWith("yeelight://", StringComparison.OrdinalIgnoreCase)) return null;

        var hostPort = location["yeelight://".Length..];
        var colon = hostPort.LastIndexOf(':');
        var host = colon > 0 ? hostPort[..colon] : hostPort;
        var port = colon > 0 && int.TryParse(hostPort[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 55443;

        headers.TryGetValue("name", out var name);
        headers.TryGetValue("model", out var model);
        headers.TryGetValue("support", out var support);
        return new DeviceInfo
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? $"Yeelight {host}" : name,
            Host = host,
            Port = port,
            Model = model ?? "unknown",
            SupportedMethods = (support ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries),
        };
    }
}
