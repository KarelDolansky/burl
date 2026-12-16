using Burl.Core.Git;
using Burl.Core.Parsing;

namespace Burl.Core.Trust;

/// <summary>Outcome of checking a repository's config for commands.</summary>
/// <param name="CommandSettings">Repository-local settings that would run programs.</param>
/// <param name="IsTrusted">The user trusted this repository.</param>
/// <param name="Overrides">Applied to every git invocation; empty when trusted or nothing needs neutralising.</param>
public sealed record TrustAssessment(
    IReadOnlyList<CommandSetting> CommandSettings,
    bool IsTrusted,
    IReadOnlyList<KeyValuePair<string, string>> Overrides)
{
    /// <summary>The repository defines commands and is not trusted: Burl shows the restricted-mode banner.</summary>
    public bool IsRestricted => CommandSettings.Count > 0 && !IsTrusted;
}

/// <summary>Decides how git runs in a repository: normally, or with its own commands neutralised (untrusted).</summary>
public sealed class RepositoryTrust(IGitRunner runner, IRepositoryTrustStore store)
{
    /// <param name="repositoryPath">Top-level directory of the working tree (or the git directory of a bare repository).</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<TrustAssessment> AssessAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        // Reading config runs nothing the repository defines.
        var result = await runner.RunAsync(
            new GitRequest(repositoryPath, "config", "--list", "--show-scope", "--show-origin", "-z"),
            cancellationToken);
        var settings = RepositoryCommandSettings.Detect(ConfigListParser.Parse(result.StandardOutput.Span));
        if (settings.Count == 0)
        {
            return new TrustAssessment(settings, IsTrusted: false, Overrides: []);
        }

        var trusted = await store.IsTrustedAsync(repositoryPath, cancellationToken);
        return new TrustAssessment(settings, trusted, trusted ? [] : RepositoryCommandSettings.Neutralise(settings));
    }

    /// <summary>A runner for one repository that applies the assessment's overrides to every invocation.</summary>
    public IGitRunner CreateRunner(TrustAssessment assessment) =>
        assessment.Overrides.Count == 0 ? runner : new OverridingGitRunner(runner, assessment.Overrides);
}
