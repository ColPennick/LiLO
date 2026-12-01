using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LiLO.Core.Devices;
using LiLO.Core.Discovery;
using LiLO.Core.Protocol;
using LiLO.Core.Scheduling;
using LiLO.Core.Effects;
using LiLO.Core.Triggers;
using LiLO.Core.Ambilight;
using LiLO.Core.Persistence;
using LiLO.Core.Audio;

namespace LiLO.Core.Tests;

/// <summary>Minimal fake lamp: answers get_prop with a fixed state and ok for everything else.</summary>
internal sealed class FakeLamp : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public List<string> Received { get; } = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeLamp()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync() is { } line)
                {
                    lock (Received) Received.Add(line);
                    var id = JsonDocument.Parse(line).RootElement.GetProperty("id").GetInt32();
                    var method = JsonDocument.Parse(line).RootElement.GetProperty("method").GetString();
                    var reply = method switch
                    {
                        "get_prop" => $"{{\"id\":{id},\"result\":[\"on\",\"80\",\"2700\",\"16741888\",\"28\",\"100\",\"2\"]}}",
                        "fail" => $"{{\"id\":{id},\"error\":{{\"code\":-1,\"message\":\"unsupported\"}}}}",
                        _ => $"{{\"id\":{id},\"result\":[\"ok\"]}}",
                    };
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\r\n"));
                }
            }
            catch (Exception) { }
        });
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        return ValueTask.CompletedTask;
    }
}

public class ConnectionAndDeviceTests
{
    [Fact]
    public async Task GetState_ParsesProperties()
    {
        await using var lamp = new FakeLamp();
        await using var device = new YeelightDevice(
            new DeviceInfo { Id = "1", Name = "t", Host = "127.0.0.1", Port = lamp.Port },
            new YeelightConnection("127.0.0.1", lamp.Port));

        var s = await device.GetStateAsync();

        Assert.True(s.IsOn);
        Assert.Equal(80, s.Brightness);
        Assert.Equal(2700, s.ColorTemperature);
        Assert.Equal(ColorMode.ColorTemperature, s.ColorMode);
        Assert.Equal(new RgbColor(255, 118, 0), s.Rgb);
    }

    [Fact]
    public async Task Commands_UseProtocolFormat()
    {
        await using var lamp = new FakeLamp();
        await using var device = new YeelightDevice(
            new DeviceInfo { Id = "1", Name = "t", Host = "127.0.0.1", Port = lamp.Port },
            new YeelightConnection("127.0.0.1", lamp.Port));

        await device.SetPowerAsync(true, TimeSpan.FromMilliseconds(500));
        await device.SetColorTemperatureAsync(9999);
        await device.SetBrightnessAsync(0);

        Assert.Contains("\"method\":\"set_power\",\"params\":[\"on\",\"smooth\",500]", lamp.Received[0]);
        Assert.Contains("\"params\":[6500,\"sudden\",0]", lamp.Received[1]);
        Assert.Contains("\"params\":[1,\"sudden\",0]", lamp.Received[2]);
    }

    [Fact]
    public async Task ErrorResponse_ThrowsYeelightException()
    {
        await using var lamp = new FakeLamp();
        await using var conn = new YeelightConnection("127.0.0.1", lamp.Port);
        var ex = await Assert.ThrowsAsync<YeelightException>(() => conn.SendAsync("fail", Array.Empty<object>()));
        Assert.Equal(-1, ex.Code);
    }

    [Fact]
    public async Task Connect_ToClosedPort_ThrowsYeelightException()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        await using var conn = new YeelightConnection("127.0.0.1", port);
        await Assert.ThrowsAsync<YeelightException>(() => conn.ConnectAsync());
    }
}

public class ColorTests
{
    [Theory]
    [InlineData(255, 0, 0, 0, 100, 100)]
    [InlineData(0, 255, 0, 120, 100, 100)]
    [InlineData(0, 0, 255, 240, 100, 100)]
    [InlineData(255, 255, 255, 0, 0, 100)]
    public void RgbToHsv(byte r, byte g, byte b, int h, int s, int v) =>
        Assert.Equal((h, s, v), new RgbColor(r, g, b).ToHsv());

    [Fact]
    public void HsvRoundTrip() => Assert.Equal(new RgbColor(0, 255, 0), RgbColor.FromHsv(120, 100, 100));

    [Fact]
    public void IntRoundTrip() => Assert.Equal(new RgbColor(255, 120, 0), RgbColor.FromInt(new RgbColor(255, 120, 0).ToInt()));
}

public class DiscoveryTests
{
    [Fact]
    public void ParsesSsdpResponse()
    {
        const string text =
            "HTTP/1.1 200 OK\r\nCache-Control: max-age=3600\r\nLocation: yeelight://192.168.178.22:55443\r\n" +
            "id: 0x000000000abc\r\nmodel: color\r\nsupport: get_prop set_default set_power set_rgb set_ct_abx\r\nname: Ambi1\r\n\r\n";
        var d = SsdpDeviceDiscovery.ParseResponse(text)!;
        Assert.Equal("192.168.178.22", d.Host);
        Assert.Equal(55443, d.Port);
        Assert.Equal("Ambi1", d.Name);
        Assert.Equal("color", d.Model);
        Assert.Contains("set_rgb", d.SupportedMethods);
    }

    [Fact]
    public void IgnoresGarbage() => Assert.Null(SsdpDeviceDiscovery.ParseResponse("HTTP/1.1 200 OK\r\n\r\n"));
}

public class SchedulerTests
{
    private static ScheduleRule Rule(string time, params DayOfWeek[] days) =>
        new() { Id = time, Name = time, Time = TimeOnly.Parse(time), Days = days.ToList() };

    [Fact]
    public void FiresOnlyInsideInterval()
    {
        var rules = new[] { Rule("20:00"), Rule("23:00") };
        var due = SchedulerService.GetDue(rules, new DateTime(2026, 1, 5, 19, 59, 50), new DateTime(2026, 1, 5, 20, 0, 5)).ToList();
        Assert.Single(due);
        Assert.Equal("20:00", due[0].Id);
    }

    [Fact]
    public void LowerBoundIsExclusive() =>
        Assert.Empty(SchedulerService.GetDue(new[] { Rule("20:00") }, new DateTime(2026, 1, 5, 20, 0, 0), new DateTime(2026, 1, 5, 20, 0, 15)));

    [Fact]
    public void RespectsWeekdaysAndMidnightCrossing()
    {
        var monday = new DateTime(2026, 1, 5);
        var rules = new[] { Rule("00:30", DayOfWeek.Tuesday), Rule("00:30", DayOfWeek.Monday) };
        var due = SchedulerService.GetDue(rules, monday.AddHours(23).AddMinutes(59), monday.AddDays(1).AddMinutes(31)).ToList();
        Assert.Single(due);
    }
}

public class TriggerTests
{
    [Fact]
    public void MatchesTypeAndData()
    {
        var rule = new TriggerRule { Id = "r", Name = "r", Type = "network", Match = { ["state"] = "offline" } };
        Assert.True(rule.Matches(TriggerEvent.Create("NETWORK", ("state", "Offline"))));
        Assert.False(rule.Matches(TriggerEvent.Create("network", ("state", "online"))));
        Assert.False((rule with { Enabled = false }).Matches(TriggerEvent.Create("network", ("state", "offline"))));
    }
}

public class AnalysisTests
{
    [Fact]
    public void AverageColor_OfRegions()
    {
        // 4x4 frame: top half red, bottom half blue (BGRA)
        var data = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
            {
                var i = (y * 4 + x) * 4;
                if (y < 2) data[i + 2] = 255; else data[i] = 255;
                data[i + 3] = 255;
            }
        var frame = new ScreenFrame(4, 4, 16, data);

        Assert.Equal(new RgbColor(255, 0, 0), ColorAnalyzer.Average(frame, ScreenRegion.Top, 1));
        Assert.Equal(new RgbColor(0, 0, 255), ColorAnalyzer.Average(frame, ScreenRegion.Bottom, 1));
        Assert.Equal(new RgbColor(127, 0, 127), ColorAnalyzer.Average(frame, ScreenRegion.Full, 1));
    }

    [Fact]
    public void Sample_CustomRect_AndDominantColor()
    {
        // 10x10 frame: grey background, a 2x2 green patch at (6,6)
        var data = new byte[10 * 10 * 4];
        for (var y = 0; y < 10; y++)
            for (var x = 0; x < 10; x++)
            {
                var i = (y * 10 + x) * 4;
                var green = x >= 6 && x < 8 && y >= 6 && y < 8;
                (data[i], data[i + 1], data[i + 2], data[i + 3]) = green ? ((byte)0, (byte)200, (byte)0, (byte)255) : ((byte)90, (byte)90, (byte)90, (byte)255);
            }
        var frame = new ScreenFrame(10, 10, 40, data);

        var patch = new NormalizedRect(0.6, 0.6, 0.2, 0.2);
        Assert.Equal(new RgbColor(0, 200, 0), ColorAnalyzer.Sample(frame, ScreenRegion.Full, patch, ZoneColorMode.Average, 0, 1));

        // whole frame: dominant ignores grey, saturation filter too
        Assert.Equal(new RgbColor(0, 200, 0), ColorAnalyzer.Sample(frame, ScreenRegion.Full, null, ZoneColorMode.Dominant, 0, 1));
        Assert.Equal(new RgbColor(0, 200, 0), ColorAnalyzer.Sample(frame, ScreenRegion.Full, null, ZoneColorMode.Average, 0.5, 1));
        Assert.Equal(new RgbColor(90, 90, 90), ColorAnalyzer.Sample(frame, ScreenRegion.Full, new NormalizedRect(0, 0, 0.3, 0.3), ZoneColorMode.Dominant, 0, 1));
    }

    [Fact]
    public void LevelColor_GoesGreenToRed()
    {
        Assert.Equal(new RgbColor(0, 255, 0), AudioAnalysis.LevelToColor(0));
        Assert.Equal(new RgbColor(255, 0, 0), AudioAnalysis.LevelToColor(1));
    }

    [Fact]
    public void BeatDetector_FiresOnSpike()
    {
        var d = new BeatDetector(historyLength: 10);
        var t = DateTimeOffset.UnixEpoch;
        for (var i = 0; i < 10; i++) Assert.False(d.Process(0.1, t = t.AddMilliseconds(50)));
        Assert.True(d.Process(0.8, t.AddMilliseconds(50)));
    }
}

public class SceneAndFlowTests
{
    [Fact]
    public void HsvModeSceneKeepsColorInsteadOfFallingBackToWhite()
    {
        var state = new DeviceState(true, 80, ColorMode.Hsv, 4000, new RgbColor(255, 100, 180), 330, 60);
        var light = LiLO.Core.Scenes.DeviceStateExtensions.ToLightState(state);
        Assert.Equal(new RgbColor(255, 100, 180), light.Rgb);
        Assert.Null(light.ColorTemperature);
    }

    [Fact]
    public void FlowExpressionIsBuiltAsLampExpects()
    {
        var flow = new ColorFlow
        {
            Name = "t",
            Repeat = 2,
            Steps = [FlowStep.Color(1000, new RgbColor(255, 0, 0), 100), FlowStep.White(10, 2700), FlowStep.Pause(500)],
        };
        Assert.Equal("1000,1,16711680,100,50,2,2700,-1,500,7,0,0", flow.ToExpression());
        Assert.Equal(6, flow.TotalCount);
    }

    [Fact]
    public async Task EditedAnimationIsPersistedAndReloaded()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lilo-{Guid.NewGuid():N}.json");
        try
        {
            var first = new ConfigurationContext(new JsonConfigurationStore(path));
            await first.LoadAsync();
            var service = new AnimationService(first);
            var flow = new ColorFlow { Name = "Mein", Steps = [FlowStep.Color(500, new RgbColor(255, 0, 0), 100)] };
            await service.SaveAsync(flow);
            await service.SaveAsync(flow with { Steps = [FlowStep.Color(900, new RgbColor(0, 0, 255), 100)] });

            var reloaded = new ConfigurationContext(new JsonConfigurationStore(path));
            await reloaded.LoadAsync();
            var saved = Assert.Single(reloaded.Current.Flows);
            Assert.Equal(900, Assert.Single(saved.Steps).DurationMs);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void HexColorRoundTrips()
    {
        Assert.True(RgbColor.TryParseHex("#FF8000", out var c));
        Assert.Equal("#FF8000", c.ToHex());
        Assert.False(RgbColor.TryParseHex("xyz", out _));
    }
}

public class TriggerThresholdTests
{
    [Fact]
    public void ThresholdRuleFiresOnlyAtOrAboveLimit()
    {
        var rule = new TriggerRule { Id = "1", Name = "cpu", Type = "cpu", Threshold = 90 };
        Assert.True(rule.Matches(TriggerEvent.Create("cpu", ("value", "95.5"))));
        Assert.False(rule.Matches(TriggerEvent.Create("cpu", ("value", "40"))));
        Assert.False(rule.Matches(TriggerEvent.Create("ram", ("value", "99"))));
    }
}

public class GaugeAndBelowTests
{
    private static readonly List<LiLO.Core.Gauges.ColorStop> Stops = LiLO.Core.Gauges.GaugeRule.DefaultStops();

    [Fact]
    public void GradientEndpointsAndMiddle()
    {
        Assert.Equal(new RgbColor(0, 255, 0), LiLO.Core.Gauges.GaugeMath.Evaluate(Stops, 0));
        Assert.Equal(new RgbColor(255, 0, 0), LiLO.Core.Gauges.GaugeMath.Evaluate(Stops, 1));
        Assert.Equal(new RgbColor(255, 200, 0), LiLO.Core.Gauges.GaugeMath.Evaluate(Stops, 0.5));
    }

    [Fact]
    public void InvertedRangeReversesMapping()
    {
        var rule = new LiLO.Core.Gauges.GaugeRule { Id = "g", Name = "bat", Min = 100, Max = 0 };
        Assert.Equal(new RgbColor(0, 255, 0), rule.ColorFor(100));
        Assert.Equal(new RgbColor(255, 0, 0), rule.ColorFor(0));
        Assert.Equal(1, LiLO.Core.Gauges.GaugeMath.Normalize(150, 0, 100));
    }

    [Fact]
    public void BelowThresholdFiresAtOrBelowLimit()
    {
        var rule = new TriggerRule { Id = "b", Name = "bat", Type = "battery", Threshold = 20, Below = true };
        Assert.True(rule.Matches(TriggerEvent.Create("battery", ("value", "15"))));
        Assert.False(rule.Matches(TriggerEvent.Create("battery", ("value", "50"))));
    }
}

public class AudioSpectrumTests
{
    private static float[] Sine(double hz, int n = 2048, int rate = 48000) =>
        Enumerable.Range(0, n).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    [Theory]
    [InlineData(100, 0)]
    [InlineData(1000, 1)]
    [InlineData(8000, 2)]
    public void DominantBandMatchesFrequency(double hz, int band)
    {
        var levels = new SpectrumAnalyzer().Analyze(Sine(hz), 48000);
        double[] v = [levels.Bass, levels.Mid, levels.High];
        Assert.Equal(band, Array.IndexOf(v, v.Max()));
        Assert.True(v[band] > 0.9);
    }

    [Fact]
    public void SilenceGivesZero()
    {
        var levels = new SpectrumAnalyzer().Analyze(new float[2048], 48000);
        Assert.Equal(0, levels.Bass + levels.Mid + levels.High);
    }
}
