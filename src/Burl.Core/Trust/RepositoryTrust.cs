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
    /// <summary>Programs of the repository that only write operations run (hooks, merge drivers).</summary>
    public IReadOnlyList<CommandSetting> WriteCommandSettings { get; init; } = [];

    /// <summary>The repository defines commands and is not trusted: Burl shows the restricted-mode banner.</summary>
    public bool IsRestricted => CommandSettings.Count > 0 && !IsTrusted;

    /// <summary>
    /// Burl may change the repository: it is trusted, or it defines no program that reading or writing would run.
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
        var result = await runner.RunAsync(new GitRequest(repositoryPath, "rev-parse", "--git-common-dir"), cancellationToken);
        var commonDirectory = Path.GetFullPath(Path.Combine(repositoryPath, Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd('\n', '\r')));
        return await AssessAsync(
            repositoryPath,
            commonDirectory,
            await RepositoryConfig.ReadAsync(runner, repositoryPath, cancellationToken),
            cancellationToken);
    }

    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="commonDirectory">Absolute directory shared by all worktrees, which holds the hooks.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<TrustAssessment> AssessAsync(string repositoryPath, string commonDirectory, CancellationToken cancellationToken) =>
        await AssessAsync(repositoryPath, commonDirectory, await RepositoryConfig.ReadAsync(runner, repositoryPath, cancellationToken), cancellationToken);

    /// <summary>The runner without any repository's overrides; write operations use it once writes are allowed.</summary>
    public IGitRunner BaseRunner => runner;

    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="commonDirectory">Absolute directory shared by all worktrees, which holds the hooks.</param>
    /// <param name="config">The repository's config from <see cref="RepositoryConfig.ReadAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<TrustAssessment> AssessAsync(
        string repositoryPath,
        string commonDirectory,
        IReadOnlyList<ConfigEntry> config,
        CancellationToken cancellationToken)
    {
        var settings = RepositoryCommandSettings.Detect(config);
        var writeSettings = RepositoryCommandSettings.DetectForWrites(config, commonDirectory);
        if (settings.Count == 0 && writeSettings.Count == 0)
        {
            return new TrustAssessment(settings, IsTrusted: false, Overrides: []);
        }

        var trusted = await store.IsTrustedAsync(repositoryPath, cancellationToken);
        var overrides = trusted || settings.Count == 0 ? [] : RepositoryCommandSettings.Neutralise(settings);
        return new TrustAssessment(settings, trusted, overrides) { WriteCommandSettings = writeSettings };
    }

    /// <summary>A runner for one repository that applies the assessment's overrides to every invocation.</summary>
    public IGitRunner CreateRunner(TrustAssessment assessment) =>
        assessment.Overrides.Count == 0 ? runner : new OverridingGitRunner(runner, assessment.Overrides);
}
