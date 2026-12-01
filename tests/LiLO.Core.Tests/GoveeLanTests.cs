using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LiLO.Core.Devices;
using LiLO.Core.Protocol;

namespace LiLO.Core.Tests;

public class GoveeLanTests
{
    [Fact]
    public async Task DiscoveryStatusAndCommandsUseLocalGoveeProtocol()
    {
        using var lamp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var reserved = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var responsePort = ((IPEndPoint)reserved.Client.LocalEndPoint!).Port;
        var lampPort = ((IPEndPoint)lamp.Client.LocalEndPoint!).Port;
        reserved.Close();
        var client = new GoveeLanClient(responsePort, lampPort, lampPort);
        var responseTarget = new IPEndPoint(IPAddress.Loopback, responsePort);

        var scan = client.DiscoverAsync(TimeSpan.FromMilliseconds(300), IPAddress.Loopback);
        var request = await lamp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("scan", Command(request.Buffer));
        await Reply(lamp, responseTarget, """{"msg":{"cmd":"scan","data":{"device":"AA:BB","sku":"H600D"}}}""");
        var info = Assert.Single(await scan);
        Assert.Equal("Govee", info.Manufacturer);
        Assert.Equal("H600D", info.Model);
        Assert.Equal("127.0.0.1", info.Host);

        var device = new GoveeDevice(info, client);
        var status = device.GetStateAsync();
        request = await lamp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("devStatus", Command(request.Buffer));
        await Reply(lamp, responseTarget, """{"msg":{"cmd":"devStatus","data":{"onOff":1,"brightness":60,"color":{"r":255,"g":80,"b":0},"colorTemInKelvin":0}}}""");
        var state = await status;
        Assert.True(state.IsOn);
        Assert.Equal(60, state.Brightness);
        Assert.Equal(new RgbColor(255, 80, 0), state.Rgb);

        await device.SetRgbAsync(new RgbColor(2, 3, 4));
        request = await lamp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
        using var json = JsonDocument.Parse(request.Buffer);
        var msg = json.RootElement.GetProperty("msg");
        Assert.Equal("colorwc", msg.GetProperty("cmd").GetString());
        Assert.Equal(0, msg.GetProperty("data").GetProperty("colorTemInKelvin").GetInt32());
        Assert.Equal(3, msg.GetProperty("data").GetProperty("color").GetProperty("g").GetInt32());
        await device.SetPowerAsync(false);
        Assert.Equal(("turn", 0), await ReadValue(lamp));
        await device.SetBrightnessAsync(75);
        Assert.Equal(("brightness", 75), await ReadValue(lamp));
        await device.SetColorTemperatureAsync(4000);
        request = await lamp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
        using var white = JsonDocument.Parse(request.Buffer);
        var whiteMessage = white.RootElement.GetProperty("msg");
        Assert.Equal("colorwc", whiteMessage.GetProperty("cmd").GetString());
        Assert.Equal(4000, whiteMessage.GetProperty("data").GetProperty("colorTemInKelvin").GetInt32());
        await Assert.ThrowsAsync<NotSupportedException>(() => device.StopFlowAsync());
    }

    [Fact]
    public async Task MissingStatusReplyIsAnError()
    {
        using var lamp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var reserved = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var responsePort = ((IPEndPoint)reserved.Client.LocalEndPoint!).Port;
        reserved.Close();
        var client = new GoveeLanClient(responsePort, ((IPEndPoint)lamp.Client.LocalEndPoint!).Port);
        await Assert.ThrowsAsync<TimeoutException>(() => client.GetStateAsync("127.0.0.1"));
    }

    private static string? Command(byte[] packet)
    {
        using var json = JsonDocument.Parse(packet);
        return json.RootElement.GetProperty("msg").GetProperty("cmd").GetString();
    }

    private static async Task<(string?, int)> ReadValue(UdpClient udp)
    {
        var packet = await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(2));
        using var json = JsonDocument.Parse(packet.Buffer);
        var msg = json.RootElement.GetProperty("msg");
        return (msg.GetProperty("cmd").GetString(), msg.GetProperty("data").GetProperty("value").GetInt32());
    }

    private static Task<int> Reply(UdpClient udp, IPEndPoint target, string json)
    {
        var data = Encoding.UTF8.GetBytes(json);
        return udp.SendAsync(data, data.Length, target);
    }
}
