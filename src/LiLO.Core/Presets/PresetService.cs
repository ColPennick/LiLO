using System.Collections.ObjectModel;
using System.Text.Json;
using LiLO.Core.Persistence;

namespace LiLO.Core.Presets;

/// <summary>
/// Built-in plus user profiles. A user profile with the name of a built-in one replaces it
/// (that is how built-ins are customised); deleting it brings the built-in back.
/// <see cref="Items"/> must be modified from the UI thread when bound.
/// </summary>
public sealed class PresetService
{
    private readonly ConfigurationContext _config;

    public PresetService(ConfigurationContext config)
    {
        _config = config;
        Reload();
    }

    public ObservableCollection<LightPreset> Items { get; } = new();

    public void Reload()
    {
        var user = _config.Current.UserPresets;
        Items.Clear();
        foreach (var p in BuiltInPresets.All)
            if (!user.Any(u => SameName(u.Name, p.Name))) Items.Add(p);
        foreach (var p in user) Items.Add(p with { IsBuiltIn = false });
    }

    public static bool SameName(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Saves a profile; <paramref name="replaces"/> is the previous name when editing (allows renaming).</summary>
    public async Task SaveAsync(LightPreset preset, string? replaces = null)
    {
        var p = preset with { Name = preset.Name.Trim(), IsBuiltIn = false };
        await _config.UpdateAsync(c =>
        {
            if (replaces is not null && !SameName(replaces, p.Name)) c.UserPresets.RemoveAll(x => SameName(x.Name, replaces));
            var i = c.UserPresets.FindIndex(x => SameName(x.Name, p.Name));
            if (i >= 0) c.UserPresets[i] = p; else c.UserPresets.Add(p);
        }).ConfigureAwait(true);
        Reload();
    }

    public async Task<LightPreset> DuplicateAsync(LightPreset preset)
    {
        var copy = preset with { Name = UniqueName(preset.Name + " (Kopie)"), IsBuiltIn = false };
        await SaveAsync(copy).ConfigureAwait(true);
        return copy;
    }

    public async Task DeleteAsync(LightPreset preset)
    {
        if (preset.IsBuiltIn) return;
        await _config.UpdateAsync(c => c.UserPresets.RemoveAll(x => SameName(x.Name, preset.Name))).ConfigureAwait(true);
        Reload();
    }

    /// <summary>Imports profiles, renaming on conflict so nothing is overwritten. Returns the number imported.</summary>
    public async Task<int> ImportAsync(IEnumerable<LightPreset> presets)
    {
        var added = 0;
        await _config.UpdateAsync(c =>
        {
            foreach (var p in presets)
            {
                var name = p.Name.Trim();
                for (var n = 2; c.UserPresets.Any(x => SameName(x.Name, name)); n++) name = $"{p.Name.Trim()} ({n})";
                c.UserPresets.Add(p with { Name = name, IsBuiltIn = false });
                added++;
            }
        }).ConfigureAwait(true);
        Reload();
        return added;
    }

    public string UniqueName(string wanted)
    {
        var name = wanted;
        for (var n = 2; Items.Any(x => SameName(x.Name, name)); n++) name = $"{wanted} {n}";
        return name;
    }
}

/// <summary>Serialises profiles and the whole configuration for export/import files.</summary>
public static class ProfileTransfer
{
    private const string ProfileFormat = "lilo-profiles";
    private const string ConfigFormat = "lilo-config";

    private sealed record ProfileFile(string Format, int Version, List<LightPreset> Profiles);
    private sealed record ConfigFile(string Format, int Version, AppConfiguration Configuration);

    public static string ExportProfiles(IEnumerable<LightPreset> presets) =>
        JsonSerializer.Serialize(new ProfileFile(ProfileFormat, 1, presets.Select(p => p with { IsBuiltIn = false }).ToList()), JsonConfigurationStore.JsonOptions);

    public static IReadOnlyList<LightPreset> ImportProfiles(string json)
    {
        var file = JsonSerializer.Deserialize<ProfileFile>(json, JsonConfigurationStore.JsonOptions);
        if (file is null || file.Format != ProfileFormat || file.Profiles is null)
            throw new InvalidDataException("Die Datei enthält keine LiLO-Profile.");
        return file.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Name) && p.State is not null).ToList();
    }

    public static string ExportConfiguration(AppConfiguration config) =>
        JsonSerializer.Serialize(new ConfigFile(ConfigFormat, 1, config), JsonConfigurationStore.JsonOptions);

    public static AppConfiguration ImportConfiguration(string json)
    {
        var file = JsonSerializer.Deserialize<ConfigFile>(json, JsonConfigurationStore.JsonOptions);
        if (file is null || file.Format != ConfigFormat || file.Configuration is null)
            throw new InvalidDataException("Die Datei ist keine LiLO-Einstellungsdatei.");
        return file.Configuration;
    }
}
