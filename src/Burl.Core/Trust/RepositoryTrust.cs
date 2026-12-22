using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Trust;

/// <summary>Outcome of checking a repository's config for commands.</summary>
/// <param name="CommandSettings">Repository-local settings that would run programs while reading.</param>
/// <param name="IsTrusted">The user trusted this repository.</param>
/// <param name="Overrides">Applied to every git invocation; empty when trusted or nothing needs neutralising.</param>
public sealed record TrustAssessment(
    IReadOnlyList<CommandSetting> CommandSettings,
    bool IsTrusted,
    IReadOnlyList<KeyValuePair<string, string>> Overrides)
{
    /// <summary>What could make a write run a program: hooks, and settings not known to be harmless.</summary>
    public IReadOnlyList<CommandSetting> WriteCommandSettings { get; init; } = [];

    /// <summary>The repository defines commands and is not trusted: Burl shows the restricted-mode banner.</summary>
    public bool IsRestricted => CommandSettings.Count > 0 && !IsTrusted;

    /// <summary>
    /// Burl may change the repository: it is trusted, or it defines nothing that could make reading or writing run a program.
    /// Writes never run with the read overrides, which would change what a hook or filter does.
    /// </summary>
    public bool AllowsWrites => IsTrusted || (CommandSettings.Count == 0 && WriteCommandSettings.Count == 0);
}

/// <summary>Decides how git runs in a repository: normally, or with its own commands neutralised (untrusted).</summary>
public sealed class RepositoryTrust(IGitRunner runner, IRepositoryTrustStore store)
{
    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<TrustAssessment> AssessAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new GitRequest(repositoryPath, "rev-parse", "--absolute-git-dir", "--git-common-dir"), cancellationToken);
        var directories = Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd('\n', '\r').Split('\n');
        return await AssessAsync(
            repositoryPath,
            Path.GetFullPath(directories[0].TrimEnd('\r')),
            Path.GetFullPath(Path.Combine(repositoryPath, directories[1])),
            cancellationToken);
    }

    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="gitDirectory">Absolute git directory of the working tree, which holds the operation in progress.</param>
    /// <param name="commonDirectory">Absolute directory shared by all worktrees, which holds the hooks.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<TrustAssessment> AssessAsync(string repositoryPath, string gitDirectory, string commonDirectory, CancellationToken cancellationToken) =>
        await AssessAsync(
            repositoryPath,
            gitDirectory,
            commonDirectory,
            await RepositoryConfig.ReadAsync(runner, repositoryPath, cancellationToken),
            cancellationToken);

    /// <summary>The runner without any repository's overrides; write operations use it once writes are allowed.</summary>
    public IGitRunner BaseRunner => runner;

    /// <summary>Assesses a repository on this machine for reads and writes.</summary>
    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="gitDirectory">Absolute git directory of the working tree, which holds the operation in progress.</param>
    /// <param name="commonDirectory">Absolute directory shared by all worktrees, which holds the hooks.</param>
    /// <param name="config">The repository's config from <see cref="RepositoryConfig.ReadAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public Task<TrustAssessment> AssessAsync(
        string repositoryPath,
        string gitDirectory,
        string commonDirectory,
        IReadOnlyList<ConfigEntry> config,
        CancellationToken cancellationToken) =>
        DecideAsync(
            repositoryPath,
            RepositoryCommandSettings.Detect(config),
            RepositoryCommandSettings.DetectForWrites(config, gitDirectory, commonDirectory),
            cancellationToken);

    /// <summary>Assesses a repository on a server, which Burl only reads, so what writes would run is not listed.</summary>
    /// <param name="url">The repository's ssh:// URL, under which the trust decision is kept.</param>
    /// <param name="config">The repository's config from <see cref="RepositoryConfig.ReadAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public Task<TrustAssessment> AssessRemoteAsync(string url, IReadOnlyList<ConfigEntry> config, CancellationToken cancellationToken) =>
        DecideAsync(url, RepositoryCommandSettings.Detect(config), [], cancellationToken);

    private async Task<TrustAssessment> DecideAsync(
        string location,
        IReadOnlyList<CommandSetting> settings,
        IReadOnlyList<CommandSetting> writeSettings,
        CancellationToken cancellationToken)
    {
        if (settings.Count == 0 && writeSettings.Count == 0)
        {
            return new TrustAssessment(settings, IsTrusted: false, Overrides: []);
        }

        var trusted = await store.IsTrustedAsync(location, cancellationToken);
        var overrides = trusted || settings.Count == 0 ? [] : RepositoryCommandSettings.Neutralise(settings);
        return new TrustAssessment(settings, trusted, overrides) { WriteCommandSettings = writeSettings };
    }

    /// <summary>A runner for one repository that applies the assessment's overrides to every invocation.</summary>
    public IGitRunner CreateRunner(TrustAssessment assessment) => CreateRunner(assessment, runner);

    /// <summary>Applies the assessment's overrides to every invocation of <paramref name="baseRunner"/> (a server's runner).</summary>
    public static IGitRunner CreateRunner(TrustAssessment assessment, IGitRunner baseRunner)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        return assessment.Overrides.Count == 0 ? baseRunner : new OverridingGitRunner(baseRunner, assessment.Overrides);
    }
}
