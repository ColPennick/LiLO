using System.IO;
using Microsoft.Win32;

namespace LiLO.App.Services;

public static class ErrorLog
{
    private static readonly object Gate = new();

    public static string Path { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiLO", "error.log");

    public static void Write(Exception ex) => Write(ex.ToString());

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                // Keep the log small for long-running use.
                if (File.Exists(Path) && new FileInfo(Path).Length > 512 * 1024) File.Delete(Path);
                File.AppendAllText(Path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception) { }
    }
}

/// <summary>Per-user Windows autostart via the HKCU Run key (no admin rights needed).</summary>
public static class AutostartService
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LiLO";
    private const string LegacyValueName = "YeelightControl";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(ValueName) is string;
    }

    /// <summary>Re-registers an autostart entry created by the pre-rename build under the new name and path.</summary>
    public static void MigrateLegacy()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        var hadLegacy = key?.GetValue(LegacyValueName) is string;
        if (!hadLegacy) return;
        using var write = Registry.CurrentUser.CreateSubKey(KeyPath);
        write.DeleteValue(LegacyValueName, false);
        Set(true);
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (enabled)
        {
            var exe = Environment.ProcessPath;
            if (exe is null || exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase)) return;
            key.SetValue(ValueName, $"\"{exe}\" --minimized");
        }
        else key.DeleteValue(ValueName, false);
    }
}
