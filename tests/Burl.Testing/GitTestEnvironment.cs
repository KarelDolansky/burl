namespace Burl.Testing;

/// <summary>
/// Isolates every git process of a test run from the machine's global and system config (identity, signing,
/// <c>core.autocrlf</c> on Windows, aliases), so results do not depend on the developer's setup. The only setting is the
/// stricter default of git 3.0 for bare repositories. Test assemblies apply it once as an assembly fixture, before any
/// test starts a process.
/// </summary>
public sealed class GitTestEnvironment : IDisposable
{
    private readonly DirectoryInfo _directory;

    public GitTestEnvironment()
    {
        _directory = Directory.CreateTempSubdirectory("burl-git-env-");
        var globalConfig = Path.Combine(_directory.FullName, "gitconfig");
        File.WriteAllText(globalConfig, "[safe]\n\tbareRepository = explicit\n");

        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", globalConfig);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
    }

    public void Dispose()
    {
        EmptyRepositories.Delete();
        _directory.Delete(recursive: true);
    }
}
