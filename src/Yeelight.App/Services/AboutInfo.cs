using System.Reflection;
using System.Runtime.InteropServices;

namespace Yeelight.App.Services;

public sealed record ComponentInfo(string Name, string Version, string License, string Url);

/// <summary>Application, runtime and third-party information, read from the loaded assemblies at runtime.</summary>
public sealed class AboutInfo
{
    public static AboutInfo Instance { get; } = new();

    private static readonly Assembly AppAssembly = typeof(AboutInfo).Assembly;

    public string Product => Attr<AssemblyProductAttribute>(a => a.Product) ?? "LiLO";
    public string Version => VersionOf(AppAssembly);
    public string Description => Attr<AssemblyDescriptionAttribute>(a => a.Description) ?? "";
    public string Developer => Attr<AssemblyCompanyAttribute>(a => a.Company) ?? "Lilith Frahm";
    public string Copyright => Attr<AssemblyCopyrightAttribute>(a => a.Copyright) ?? "";
    public string Runtime => RuntimeInformation.FrameworkDescription;
    public string OperatingSystem => $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})";
    public string Process => $"{(Environment.Is64BitProcess ? "64" : "32")}-Bit, {RuntimeInformation.ProcessArchitecture}";
    public string Disclaimer => "Dieses Projekt ist nicht mit Yeelight, Xiaomi oder Microsoft verbunden oder von ihnen unterstützt. Alle Marken gehören ihren jeweiligen Inhabern.";

    public IReadOnlyList<ComponentInfo> Components { get; } =
    [
        new(".NET Runtime / WPF", RuntimeInformation.FrameworkDescription.Replace(".NET ", ""), "MIT", "https://github.com/dotnet/runtime"),
        new("NAudio (WASAPI-Audio)", VersionOf(typeof(NAudio.Wave.WaveFormat).Assembly), "MIT – © Mark Heath", "https://github.com/naudio/NAudio"),
        new("CommunityToolkit.Mvvm", VersionOf(typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).Assembly), "MIT – © .NET Foundation", "https://github.com/CommunityToolkit/dotnet"),
        new("Microsoft.Extensions.Hosting", VersionOf(typeof(Microsoft.Extensions.Hosting.IHost).Assembly), "MIT – © Microsoft", "https://github.com/dotnet/runtime"),
        new("Microsoft.Extensions.Logging", VersionOf(typeof(Microsoft.Extensions.Logging.ILogger).Assembly), "MIT – © Microsoft", "https://github.com/dotnet/runtime"),
        new("System.Diagnostics.PerformanceCounter", VersionOf(typeof(System.Diagnostics.PerformanceCounter).Assembly), "MIT – © Microsoft", "https://github.com/dotnet/runtime"),
        new("Microsoft.Win32.SystemEvents", VersionOf(typeof(Microsoft.Win32.SystemEvents).Assembly), "MIT – © Microsoft", "https://github.com/dotnet/runtime"),
    ];

    private static string VersionOf(Assembly a)
    {
        var v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString() ?? "?";
        var plus = v.IndexOf('+');
        return plus > 0 ? v[..plus] : v;
    }

    private static string? Attr<T>(Func<T, string?> pick) where T : Attribute =>
        AppAssembly.GetCustomAttribute<T>() is { } a ? pick(a) : null;
}
