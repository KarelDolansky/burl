using System.Text;
using Burl.Core.Git;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Core.Repositories;

/// <summary>Finds the repository that contains a path and opens it under its trust decision.</summary>
public sealed class RepositoryOpener(IGitRunner runner, GitEnvironment environment, RepositoryTrust trust, GitObjectCache cache, IOptions<GitOptions> options)
{
    /// <exception cref="NotARepositoryException">The path is not inside a repository.</exception>
    /// <exception cref="DubiousOwnershipException">git refuses the repository because another user owns it.</exception>
    /// <exception cref="GitUnavailableException">git is missing or older than the minimum version.</exception>
    /// <exception cref="UnsupportedRepositoryException">A partial clone and a git that cannot read it without downloading.</exception>
    public async Task<RepositoryContext> OpenAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var capabilities = await environment.GetCapabilitiesAsync(cancellationToken);
        var directory = Path.GetFullPath(path);
        if (File.Exists(directory))
        {
            directory = Path.GetDirectoryName(directory)!;
        }

        if (!Directory.Exists(directory))
        {
            throw new NotARepositoryException($"'{path}' does not exist.");
        }

        var locations = await RevParseAsync(directory, ["--is-bare-repository", "--absolute-git-dir", "--git-common-dir"], cancellationToken);
        var isBare = locations[0] == "true";
        var gitDirectory = Path.GetFullPath(locations[1]);
        var commonDirectory = Path.GetFullPath(Path.Combine(directory, locations[2]));
        var workingTree = isBare
            ? null
            : Path.GetFullPath((await RevParseAsync(directory, ["--show-toplevel"], cancellationToken))[0]);

        var commandDirectory = workingTree ?? gitDirectory;
        var config = await RepositoryConfig.ReadAsync(runner, commandDirectory, cancellationToken);
        var isPartialClone = RepositoryConfig.IsPartialClone(config);
        EnsureReadable(isPartialClone, capabilities);
        var assessment = await trust.AssessAsync(commandDirectory, commonDirectory, config, cancellationToken);
        var repositoryRunner = trust.CreateRunner(assessment);
        var objects = new GitObjectReader(repositoryRunner, commandDirectory, cache, options);
        return new RepositoryContext(workingTree, gitDirectory, commonDirectory, isPartialClone, capabilities, assessment, repositoryRunner, objects);
    }

    /// <summary>
    /// Before <c>GIT_NO_LAZY_FETCH</c> every read of a missing object downloads it, even <c>cat-file --batch-check</c>,
    /// and no <c>-c</c> override prevents that; a partial clone then cannot be read without writing to it.
    /// </summary>
    /// <exception cref="UnsupportedRepositoryException">The repository is a partial clone and git is older than 2.44.</exception>
    internal static void EnsureReadable(bool isPartialClone, GitCapabilities capabilities)
    {
        if (isPartialClone && !capabilities.NoLazyFetch)
        {
            throw new UnsupportedRepositoryException(
                $"This repository is a partial clone. Reading it with git {capabilities.Version} could download missing objects; Burl needs git 2.44 or newer for partial clones.");
        }
    }

    private async Task<string[]> RevParseAsync(string directory, string[] queries, CancellationToken cancellationToken)
    {
        GitResult result;
        try
        {
            result = await runner.RunAsync(new GitRequest(directory, ["rev-parse", .. queries]), cancellationToken);
        }
        catch (GitCommandFailedException ex)
        {
            if (DubiousOwnershipException.TryCreate(ex, out var dubious))
            {
                throw dubious;
            }

            if (ex.StandardError.Contains("not a git repository", StringComparison.Ordinal))
            {
                throw new NotARepositoryException($"'{directory}' is not inside a git repository.", ex);
            }

            throw;
        }

        var lines = Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd('\n').Split('\n');
        if (lines.Length != queries.Length)
        {
            throw new Parsing.GitOutputException($"git rev-parse printed {lines.Length} lines for {queries.Length} queries.");
        }

        return lines;
    }
}
