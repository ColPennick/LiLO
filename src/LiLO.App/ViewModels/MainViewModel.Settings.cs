using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiLO.App.Services;
using LiLO.Core.Persistence;
using LiLO.Core.Presets;
using LiLO.Core.Sync;

namespace LiLO.App.ViewModels;

public sealed partial class MainViewModel
{
    private const string JsonFilter = "LiLO-Dateien (*.json)|*.json|Alle Dateien (*.*)|*.*";

    public ObservableCollection<LightPreset> Profiles => _presets.Items;

    [ObservableProperty] private LightPreset? _selectedProfile;
    [ObservableProperty] private string _settingsStatus = "";
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private string _latitude = "";
    [ObservableProperty] private string _longitude = "";

    public string ConfigFolder => Path.GetDirectoryName(ErrorLog.Path)!;

    partial void OnCloseToTrayChanged(bool value) =>
        _ = _config.UpdateAsync(c => c.Settings = c.Settings with { CloseToTray = value });

    private void InitSettings()
    {
        var settings = _config.Current.Settings;
        LoadLayoutRows(settings.Layout);
        CloseToTray = settings.CloseToTray;
        Latitude = settings.Latitude?.ToString(CultureInfo.CurrentCulture) ?? "";
        Longitude = settings.Longitude?.ToString(CultureInfo.CurrentCulture) ?? "";
    }

    [RelayCommand]
    private async Task SaveLocationAsync()
    {
        if (string.IsNullOrWhiteSpace(Latitude) && string.IsNullOrWhiteSpace(Longitude))
        {
            await _config.UpdateAsync(c => c.Settings = c.Settings with { Latitude = null, Longitude = null });
            SettingsStatus = "Standort entfernt; Sonne- und Mond-Trigger sind inaktiv.";
            return;
        }
        static bool Parse(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        if (!Parse(Latitude, out var lat) || !double.IsFinite(lat) || lat is < -90 or > 90 ||
            !Parse(Longitude, out var lon) || !double.IsFinite(lon) || lon is < -180 or > 180)
        {
            SettingsStatus = "Ungültiger Standort: Breitengrad −90 bis 90, Längengrad −180 bis 180.";
            return;
        }
        await _config.UpdateAsync(c => c.Settings = c.Settings with { Latitude = lat, Longitude = lon });
        SettingsStatus = "Standort gespeichert.";
    }

    // --- Profiles -------------------------------------------------------------------------------

    [RelayCommand]
    private async Task NewProfileAsync()
    {
        if (_dialogs.EditProfile(null) is not { } p) return;
        await _presets.SaveAsync(p);
        SelectedProfile = Profiles.FirstOrDefault(x => PresetService.SameName(x.Name, p.Name));
    }

    [RelayCommand]
    private async Task EditProfileAsync(LightPreset? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null || _dialogs.EditProfile(profile) is not { } edited) return;
        await _presets.SaveAsync(edited, profile.Name);
        SelectedProfile = Profiles.FirstOrDefault(x => PresetService.SameName(x.Name, edited.Name));
    }

    [RelayCommand]
    private async Task DuplicateProfileAsync(LightPreset? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null) return;
        var copy = await _presets.DuplicateAsync(profile);
        SelectedProfile = Profiles.FirstOrDefault(x => PresetService.SameName(x.Name, copy.Name));
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(LightPreset? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null) return;
        if (profile.IsBuiltIn) { SettingsStatus = "Eingebaute Profile können nicht gelöscht, aber bearbeitet oder dupliziert werden."; return; }
        if (_dialogs.Confirm($"Profil '{profile.Name}' löschen?")) await _presets.DeleteAsync(profile);
    }

    [RelayCommand]
    private async Task ApplyProfileToAllAsync(LightPreset? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null) return;
        await Task.WhenAll(AllDevices().Select(async d =>
        {
            try { await d.ApplyAsync(profile.State, TimeSpan.FromMilliseconds(400)); }
            catch (Exception) { }
        }));
        await Task.WhenAll(Devices.Select(d => d.RefreshAsync()));
        StatusText = $"Profil '{profile.Name}' auf alle Lampen angewendet.";
        SetActive($"Profil „{profile.Name}“", Swatches.Of(profile.State));
    }

    [RelayCommand]
    private void ExportProfiles(string? scope)
    {
        var selectedOnly = scope == "selected";
        if (selectedOnly && SelectedProfile is null) return;
        var path = _dialogs.PickSaveFile("Profile exportieren", JsonFilter, selectedOnly ? $"{SelectedProfile!.Name}.lilo-profile.json" : "LiLO-Profile.json");
        if (path is null) return;
        try
        {
            var items = selectedOnly ? [SelectedProfile!] : Profiles.ToList();
            File.WriteAllText(path, ProfileTransfer.ExportProfiles(items));
            SettingsStatus = $"{items.Count} Profil(e) exportiert.";
        }
        catch (Exception ex) { SettingsStatus = $"Export fehlgeschlagen: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task ImportProfilesAsync()
    {
        var path = _dialogs.PickOpenFile("Profile importieren", JsonFilter);
        if (path is null) return;
        try
        {
            var n = await _presets.ImportAsync(ProfileTransfer.ImportProfiles(File.ReadAllText(path)));
            SettingsStatus = $"{n} Profil(e) importiert.";
        }
        catch (Exception ex) { SettingsStatus = $"Import fehlgeschlagen: {ex.Message}"; }
    }

    // --- Whole configuration --------------------------------------------------------------------

    [RelayCommand]
    private void ExportSettings()
    {
        var path = _dialogs.PickSaveFile("Einstellungen exportieren", JsonFilter, $"LiLO-Einstellungen-{DateTime.Now:yyyy-MM-dd}.json");
        if (path is null) return;
        try
        {
            File.WriteAllText(path, ProfileTransfer.ExportConfiguration(_config.Current));
            SettingsStatus = "Einstellungen exportiert (Lampen, Gruppen, Szenen, Profile, Regeln, Zeitpläne, Optionen).";
        }
        catch (Exception ex) { SettingsStatus = $"Export fehlgeschlagen: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        var path = _dialogs.PickOpenFile("Einstellungen importieren", JsonFilter);
        if (path is null) return;
        try
        {
            var imported = ProfileTransfer.ImportConfiguration(File.ReadAllText(path));
            if (!_dialogs.Confirm("Alle aktuellen Einstellungen (Lampen, Gruppen, Szenen, Profile, Regeln …) werden durch die Datei ersetzt. Fortfahren?")) return;
            await _sync.StopAsync();
            await _config.ReplaceAsync(imported);
            await _registry.ResetConnectionsAsync();
            _presets.Reload();
            _animations.Reload();
            var s = _config.Current.Settings;
            Theme = s.Theme;
            ThemeService.Apply(s.Theme);
            CloseToTray = s.CloseToTray;
            Latitude = s.Latitude?.ToString(CultureInfo.CurrentCulture) ?? "";
            Longitude = s.Longitude?.ToString(CultureInfo.CurrentCulture) ?? "";
            ApplySyncSettings(s.Sync);
            LoadSyncProfiles();
            await ReloadAsync();
            SettingsStatus = "Einstellungen importiert.";
        }
        catch (Exception ex) { SettingsStatus = $"Import fehlgeschlagen: {ex.Message}"; }
    }

    [RelayCommand]
    private void OpenConfigFolder() => Open(ConfigFolder);

    [RelayCommand]
    private void OpenErrorLogFolder() => Open(Path.GetDirectoryName(ErrorLog.Path)!);

    [RelayCommand]
    private async Task ResetSyncSettingsAsync()
    {
        if (!_dialogs.Confirm("Alle Ambilight- und Musik-Einstellungen auf Standardwerte zurücksetzen? Gespeicherte Profile bleiben erhalten.")) return;
        await ResetSyncCoreAsync();
        SyncStatus = "Standardwerte wiederhergestellt.";
    }

    private async Task ResetSyncCoreAsync()
    {
        if (SyncRunning) await StopSyncAsync();
        SelectedSyncProfile = null;
        var defaults = new SyncSettings();
        ApplySyncSettings(defaults);
        await _config.UpdateAsync(c => c.Settings = c.Settings with { Sync = defaults });
    }

    [RelayCommand]
    private async Task ResetOptionsAsync()
    {
        if (!_dialogs.Confirm("Alle Optionen (Darstellung, Verhalten, Ambilight und Musik) auf Standardwerte zurücksetzen? Lampen, Gruppen, Szenen, Profile, Animationen, Trigger und Zeitpläne bleiben unverändert.")) return;
        await ResetSyncCoreAsync();
        var defaults = new AppSettings();
        await _config.UpdateAsync(c => c.Settings = c.Settings with { Theme = defaults.Theme, CloseToTray = defaults.CloseToTray });
        Theme = defaults.Theme;
        ThemeService.Apply(defaults.Theme);
        CloseToTray = defaults.CloseToTray;
        AnimationSpeed = 1;
        SettingsStatus = "Optionen auf Standardwerte zurückgesetzt.";
    }

    [RelayCommand]
    private void OpenErrorLog()
    {
        if (File.Exists(ErrorLog.Path)) Open(ErrorLog.Path);
        else SettingsStatus = "Es gibt kein Fehlerprotokoll – gut so.";
    }

    private void Open(string target)
    {
        try
        {
            Directory.CreateDirectory(ConfigFolder);
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) { SettingsStatus = $"Konnte nicht öffnen: {ex.Message}"; }
    }

    // --- Device management (settings tab) -------------------------------------------------------

    [RelayCommand]
    private async Task ChangeDeviceAddressAsync(DeviceViewModel vm)
    {
        var host = _dialogs.Prompt("IP-Adresse ändern", "Neue IP-Adresse / Hostname", vm.Device.Info.Host)?.Trim();
        if (string.IsNullOrEmpty(host)) return;
        await _registry.AddOrUpdateAsync(vm.Device.Info with { Host = host });
        await ReloadAsync();
    }

    [RelayCommand]
    private async Task DiscoverWindowsLightsAsync()
    {
        SettingsStatus = "Suche nach Windows-Dynamic-Lighting-Geräten …";
        try
        {
            var found = await _lampArrays.DiscoverAsync();
            foreach (var device in found)
            {
                var known = _registry.Devices.FirstOrDefault(d => d.Id == device.Id);
                await _registry.AddOrUpdateAsync(known is null ? device : device with { Name = known.Name });
            }
            await ReloadAsync();
            SettingsStatus = found.Count == 0
                ? "Keine kompatiblen HID-LampArray-Geräte gefunden."
                : $"{found.Count} Windows-Dynamic-Lighting-Gerät(e) hinzugefügt. Steuerung funktioniert, solange LiLO im Vordergrund ist.";
        }
        catch (Exception ex)
        {
            SettingsStatus = $"Windows-Dynamic-Lighting-Suche fehlgeschlagen: {ex.Message}";
        }
    }
}
