using System.Windows;

namespace Yeelight.App.Services;

public static class ThemeService
{
    /// <summary>Applies the WPF Fluent theme: "Light", "Dark" or anything else for the system setting.</summary>
    public static void Apply(string? theme)
    {
        if (Application.Current is not { } app) return;
        app.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
    }
}

