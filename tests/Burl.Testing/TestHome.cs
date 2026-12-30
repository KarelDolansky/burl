using System.Text;

namespace Burl.Testing;

/// <summary>
/// A home directory of its own for git, which has no settings there. It changes the environment of the test process, so only tests
/// that run alone use it.
/// </summary>
public sealed class TestHome : IDisposable
{
    private static readonly string[] Variables = ["APPDATA", "GIT_CONFIG_GLOBAL", "HOME", "XDG_CONFIG_HOME"];

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-home-");
    private readonly Dictionary<string, string?> _earlier = Variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);

    public TestHome()
    {
        Environment.SetEnvironmentVariable("APPDATA", null);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", null);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
        Environment.SetEnvironmentVariable("HOME", Path);
    }

    public string Path => _directory.FullName;

    /// <summary>The user's config file, which does not exist at first.</summary>
    public string ConfigFile => System.IO.Path.Combine(Path, ".gitconfig");

    /// <summary>The text of <see cref="ConfigFile"/>, with a byte order mark if it has one.</summary>
    public string Config
    {
        get => Encoding.UTF8.GetString(File.ReadAllBytes(ConfigFile));
        set => File.WriteAllBytes(ConfigFile, Encoding.UTF8.GetBytes(value));
    }

    public void Dispose()
    {
        foreach (var (name, value) in _earlier)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        TestDirectory.Delete(Path);
    }
}
