using LiLO.Core.Audio;
using LiLO.Core.Devices;
using LiLO.Core.Persistence;
using LiLO.Core.Presets;

namespace LiLO.Core.Tests;

public class ColorAndProfileTests
{
    [Theory]
    [InlineData("#FF8000", 255, 128, 0)]
    [InlineData("ff8000", 255, 128, 0)]
    [InlineData("0xFF8000", 255, 128, 0)]
    [InlineData("#f80", 255, 136, 0)]
    [InlineData("255, 128, 0", 255, 128, 0)]
    [InlineData("255 128 0", 255, 128, 0)]
    [InlineData("rgb(255,128,0)", 255, 128, 0)]
    [InlineData("hsv(120, 100, 100)", 0, 255, 0)]
    [InlineData("hsv 240 100 100", 0, 0, 255)]
    [InlineData("Rot", 255, 0, 0)]
    [InlineData("GRÜN", 0, 255, 0)]
    public void ParsesFormats(string text, int r, int g, int b)
    {
        Assert.True(ColorParser.TryParse(text, out var c));
        Assert.Equal(new RgbColor((byte)r, (byte)g, (byte)b), c);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("256,0,0")]
    [InlineData("rgb(1,2)")]
    [InlineData("hsv(400,10,10)")]
    [InlineData("abc")]
    [InlineData("kein Name")]
    public void RejectsInvalid(string text) => Assert.False(ColorParser.TryParse(text, out _));

    [Fact]
    public void KelvinGoesFromWarmToCold()
    {
        var warm = ColorParser.FromKelvin(1700);
        var cold = ColorParser.FromKelvin(6500);
        Assert.True(warm.R > warm.B);
        Assert.True(cold.B >= cold.R - 40);
        Assert.Equal(255, ColorParser.FromKelvin(6600).B);
    }

    [Fact]
    public void LerpInterpolatesBetweenStops()
    {
        RgbColor[] stops = [new(0, 0, 0), new(100, 0, 0), new(100, 100, 0)];
        Assert.Equal(new RgbColor(0, 0, 0), ColorParser.Lerp(stops, 0));
        Assert.Equal(new RgbColor(50, 0, 0), ColorParser.Lerp(stops, 0.25));
        Assert.Equal(new RgbColor(100, 100, 0), ColorParser.Lerp(stops, 1));
    }

    [Fact]
    public void SaturateKeepsGrayAndBoostsColor()
    {
        var gray = new RgbColor(100, 100, 100);
        Assert.Equal(gray, ColorParser.Saturate(gray, 2));
        var boosted = ColorParser.Saturate(new RgbColor(200, 100, 100), 1.5);
        Assert.True(boosted.R > 200 || boosted.G < 100);
        Assert.Equal(new RgbColor(200, 100, 100), ColorParser.Saturate(new RgbColor(200, 100, 100), 1));
    }

    [Fact]
    public void TrioMixIsAdditiveAndClamped()
    {
        var trio = ColorTrio.SpectrumDefault;
        Assert.Equal(new RgbColor(255, 0, 0), trio.Mix(1, 0, 0));
        Assert.Equal(new RgbColor(255, 255, 255), trio.Mix(1, 1, 1));
        Assert.Equal(new RgbColor(128, 0, 128), trio.Mix(0.5, 0, 0.5) is var m ? new RgbColor(m.R, 0, m.B) : default);
    }

    [Fact]
    public void ProfilesSurviveExportAndImport()
    {
        var profiles = new[]
        {
            new LightPreset("Rosa", new LightState { Power = true, Brightness = 40, Rgb = new RgbColor(255, 40, 90) }),
            new LightPreset("Warm", new LightState { Power = true, ColorTemperature = 2700 }),
        };
        var back = ProfileTransfer.ImportProfiles(ProfileTransfer.ExportProfiles(profiles));
        Assert.Equal(2, back.Count);
        Assert.Equal(new RgbColor(255, 40, 90), back[0].State.Rgb);
        Assert.Equal(2700, back[1].State.ColorTemperature);
        Assert.Throws<InvalidDataException>(() => ProfileTransfer.ImportProfiles("{\"format\":\"other\"}"));
    }

    [Fact]
    public void ConfigurationRoundTripKeepsSyncProfilesAndSettings()
    {
        var config = new AppConfiguration
        {
            Settings = new AppSettings { Theme = "Dark", CloseToTray = false },
            SyncProfiles = [new LiLO.Core.Sync.SyncProfile("Party", new LiLO.Core.Sync.SyncSettings { CustomColors = true, Saturation = 1.4, AudioDeviceId = "device-1", AudioAutoGain = false, AudioAutomaticNoiseGate = false, AudioResponse = AudioResponse.Vivid, AudioNoiseGate = 0.002, AudioFollowBrightness = true, AudioMode = AudioVisualMode.BeatPulse, BeatRestBrightness = 8, BeatCycleColors = true, BeatPulseColors = ColorTrio.SpectrumDefault })],
        };
        var back = ProfileTransfer.ImportConfiguration(ProfileTransfer.ExportConfiguration(config));
        Assert.Equal("Dark", back.Settings.Theme);
        Assert.False(back.Settings.CloseToTray);
        Assert.Equal(1.4, back.SyncProfiles.Single().Settings.Saturation);
        Assert.True(back.SyncProfiles.Single().Settings.CustomColors);
        Assert.Equal("device-1", back.SyncProfiles.Single().Settings.AudioDeviceId);
        Assert.False(back.SyncProfiles.Single().Settings.AudioAutoGain);
        Assert.False(back.SyncProfiles.Single().Settings.AudioAutomaticNoiseGate);
        Assert.Equal(AudioResponse.Vivid, back.SyncProfiles.Single().Settings.AudioResponse);
        Assert.Equal(0.002, back.SyncProfiles.Single().Settings.AudioNoiseGate);
        Assert.True(back.SyncProfiles.Single().Settings.AudioFollowBrightness);
        Assert.Equal(AudioVisualMode.BeatPulse, back.SyncProfiles.Single().Settings.AudioMode);
        Assert.Equal(8, back.SyncProfiles.Single().Settings.BeatRestBrightness);
        Assert.True(back.SyncProfiles.Single().Settings.BeatCycleColors);
        Assert.Equal(ColorTrio.SpectrumDefault, back.SyncProfiles.Single().Settings.BeatPulseColors);
    }

    [Fact]
    public async Task UserProfileOverridesBuiltInAndDeleteRestoresIt()
    {
        var ctx = new ConfigurationContext(new MemoryStore());
        var service = new PresetService(ctx);
        var builtIn = service.Items.First(p => p.IsBuiltIn);
        var count = service.Items.Count;

        await service.SaveAsync(builtIn with { State = new LightState { Power = true, Brightness = 7 } });
        Assert.Equal(count, service.Items.Count);
        var custom = service.Items.Single(p => PresetService.SameName(p.Name, builtIn.Name));
        Assert.False(custom.IsBuiltIn);
        Assert.Equal(7, custom.State.Brightness);

        await service.DeleteAsync(custom);
        Assert.True(service.Items.Single(p => PresetService.SameName(p.Name, builtIn.Name)).IsBuiltIn);
    }

    [Fact]
    public async Task DuplicateRenameAndImportKeepNamesUnique()
    {
        var ctx = new ConfigurationContext(new MemoryStore());
        var service = new PresetService(ctx);
        var original = new LightPreset("Mein Rosa", new LightState { Rgb = new RgbColor(255, 0, 100) });
        await service.SaveAsync(original);

        var copy = await service.DuplicateAsync(original);
        Assert.Equal("Mein Rosa (Kopie)", copy.Name);

        await service.SaveAsync(copy with { Name = "Anders" }, replaces: copy.Name);
        Assert.DoesNotContain(service.Items, p => p.Name == "Mein Rosa (Kopie)");
        Assert.Contains(service.Items, p => p.Name == "Anders");

        Assert.Equal(1, await service.ImportAsync([original]));
        Assert.Contains(service.Items, p => p.Name == "Mein Rosa (2)");
    }

    private sealed class MemoryStore : IConfigurationStore
    {
        public Task<AppConfiguration> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppConfiguration());
        public Task SaveAsync(AppConfiguration configuration, CancellationToken ct = default) => Task.CompletedTask;
    }
}
