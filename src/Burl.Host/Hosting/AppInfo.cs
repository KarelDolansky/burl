using System.Reflection;

namespace Burl.Host.Hosting;

/// <summary>Version information of the running build.</summary>
internal sealed class AppInfo
{
    public AppInfo()
    {
        var assembly = typeof(AppInfo).Assembly;
        Version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";
    }

    /// <summary>Semantic version from the git tag (MinVer).</summary>
    public string Version { get; }
}
