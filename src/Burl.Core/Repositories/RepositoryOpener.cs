using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Ssh;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds the repository that contains a path and opens it under its trust decision. A path in git's remote syntax
/// (<c>ssh://host/path</c>, <c>host:path</c>) opens a repository on that server, read-only.
/// </summary>
public sealed class RepositoryOpener(
    IGitRunner runner,
    GitEnvironment environment,
    RepositoryTrust trust,
    GitObjectCache cache,
    IOptions<GitOptions> options,
    SshGitRunners sshRunners,
    IPathProbe probe,
    TimeProvider time)
{
    private readonly ConcurrentDictionary<SshDestination, GitEnvironment> _remoteEnvironments = new();

    /// <exception cref="NotARepositoryException">The path is not inside a repository that git recognizes.</exception>
    /// <exception cref="DriveNotRespondingException">The drive of the path does not answer.</exception>
    /// <exception cref="DubiousOwnershipException">git refuses the repository because another user owns it.</exception>
    /// <exception cref="GitUnavailableException">git is missing or older than the minimum version.</exception>
    /// <exception cref="UnsupportedRepositoryException">A partial clone and a git that cannot read it without downloading.</exception>
    /// <exception cref="ConfigDamagedException">git cannot read the config, because a power failure has damaged it.</exception>
    public async Task<RepositoryContext> OpenAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (SshLocation.TryParse(path, out var remote))
        {
            return await OpenRemoteAsync(remote, cancellationToken);
        }

        var capabilities = await environment.GetCapabilitiesAsync(cancellationToken);
        var directory = Path.GetFullPath(path);
        switch (await probe.LookAsync(directory, options.Value.DriveTimeout, cancellationToken))
        {
            case PathKind.File:
                directory = Path.GetDirectoryName(directory)!;
                break;
            case PathKind.Missing:
                throw new NotARepositoryException($"'{path}' does not exist.");
            case PathKind.DriveMissing:
                throw new NotARepositoryException($"The drive of '{path}' is not connected.");
        }

        if (GitFolder.Find(directory) is { } folder)
        {
            DamagedHeadFile.EnsureNone(folder);
            DamagedConfigFile.EnsureReadable(folder, capabilities.Version);
        }

        var located = await LocateAsync(runner, directory, cancellationToken);
        var workingTree = located.TopLevel is null ? null : Path.GetFullPath(located.TopLevel);
        var commandDirectory = workingTree ?? Path.GetFullPath(located.GitDirectory);
        if (commandDirectory != directory)
        {
            located = await LocateAsync(runner, commandDirectory, cancellationToken);
        }

        var gitDirectory = Path.GetFullPath(located.GitDirectory);
        var commonDirectory = Path.GetFullPath(located.CommonDirectory, commandDirectory);
        var stamp = await RepositoryStamp.OfAsync(workingTree, gitDirectory, commonDirectory, options.Value.DriveTimeout, time, cancellationToken);
        var bounded = new BoundedGitRunner(runner, RepositorySearchEnd.Of(commandDirectory, gitDirectory));
        var config = await RepositoryConfig.ReadAsync(bounded, commandDirectory, cancellationToken);
        var isPartialClone = RepositoryConfig.IsPartialClone(config);
        EnsureReadable(isPartialClone, capabilities);
        var assessment = await trust.AssessAsync(commandDirectory, gitDirectory, commonDirectory, config, cancellationToken);
        var repositoryRunner = RepositoryTrust.CreateRunner(assessment, bounded);
        var objects = new GitObjectReader(repositoryRunner, commandDirectory, cache, options, options.Value.ObjectReaderIdleLimit, time);
        return new RepositoryContext(
            workingTree,
            gitDirectory,
            commonDirectory,
            isPartialClone,
            capabilities,
            assessment,
            repositoryRunner,
            objects,
            stamp.WithIncludes(config))
        {
            DiffAlgorithm = DiffService.Algorithm(config),
            LfsDirectory = Path.GetFullPath(RepositoryConfig.LfsStorage(config, assessment.IsTrusted), commonDirectory),
            HasFilters = RepositoryConfig.HasFilters(config),
            KeepsReflog = RepositoryConfig.KeepsReflog(config, isBare: workingTree is null),
        };
    }

    /// <summary>
    /// Opens a repository on a server through its own runner and file reader. Locations are absolute paths on the
    /// server; the trust decision is kept under the repository's ssh:// URL, and programs of writes are not listed
    /// because Burl only reads remote repositories. Every command costs at least a round trip to the server, so what
    /// does not depend on another answer is asked at once.
    /// </summary>
    private async Task<RepositoryContext> OpenRemoteAsync(SshLocation location, CancellationToken cancellationToken)
    {
        var destination = location.Destination;
        var remoteRunner = sshRunners.Create(destination);
        var capabilities = await _remoteEnvironments.GetOrAdd(destination, _ => new GitEnvironment(remoteRunner, "/")).GetCapabilitiesAsync(cancellationToken);
        var (located, config) = await AskAsync(location.Path);
        var workingTree = located.TopLevel;
        var commandDirectory = workingTree ?? located.GitDirectory;
        if (commandDirectory != location.Path)
        {
            (located, config) = await AskAsync(commandDirectory);
        }

        var gitDirectory = located.GitDirectory;
        var commonDirectory = PosixPath.Resolve(commandDirectory, located.CommonDirectory);
        var isPartialClone = RepositoryConfig.IsPartialClone(config);
        EnsureReadable(isPartialClone, capabilities);
        var url = new SshLocation(destination, commandDirectory).ToString();
        var assessment = await trust.AssessRemoteAsync(url, config, cancellationToken);
        var repositoryRunner = RepositoryTrust.CreateRunner(assessment, new BoundedGitRunner(remoteRunner, RepositorySearchEnd.OfRemote(commandDirectory, gitDirectory)));
        var objects = new GitObjectReader(repositoryRunner, commandDirectory, cache, options, Timeout.InfiniteTimeSpan, time);
        return new RepositoryContext(
            workingTree,
            gitDirectory,
            commonDirectory,
            isPartialClone,
            capabilities,
            assessment,
            repositoryRunner,
            objects,
            RepositoryStamp.OfRemote(config),
            destination,
            sshRunners.CreateFiles(destination))
        {
            DiffAlgorithm = DiffService.Algorithm(config),
            LfsDirectory = PosixPath.Resolve(commonDirectory, RepositoryConfig.LfsStorage(config, assessment.IsTrusted)),
            HasFilters = RepositoryConfig.HasFilters(config),
            KeepsReflog = RepositoryConfig.KeepsReflog(config, isBare: workingTree is null),
        };

        async Task<(Locations Located, IReadOnlyList<ConfigEntry> Config)> AskAsync(string directory)
        {
            var locate = LocateAsync(remoteRunner, directory, cancellationToken);
            var read = RepositoryConfig.ReadAsync(remoteRunner, directory, cancellationToken);
            await Task.WhenAll(locate, read);
            return (locate.Result, read.Result);
        }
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

    /// <summary>
    /// The repository that git finds from a directory. git gives the common directory relative to where it really runs,
    /// which is not <paramref name="directory"/> when that is a link, and <c>core.worktree</c> can name a working tree
    /// that belongs to another repository. So the answer describes the repository of Burl's commands, whose hooks and
    /// config decide about trust, only when it was asked in the directory where they run.
    /// <c>--show-toplevel</c> fails without a working tree, so only then git is asked again.
    /// </summary>
    private static async Task<Locations> LocateAsync(IGitRunner runner, string directory, CancellationToken cancellationToken)
    {
        try
        {
            var answers = await RevParseAsync(runner, directory, ["--show-toplevel", "--absolute-git-dir", "--git-common-dir"], cancellationToken);
            return new Locations(answers[0], answers[1], answers[2]);
        }
        catch (GitCommandFailedException)
        {
            var answers = await RevParseAsync(runner, directory, ["--is-bare-repository", "--absolute-git-dir", "--git-common-dir"], cancellationToken);
            if (answers[0] != "true")
            {
                throw;
            }

            return new Locations(null, answers[1], answers[2]);
        }
    }

    private static async Task<string[]> RevParseAsync(IGitRunner runner, string directory, string[] queries, CancellationToken cancellationToken)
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
            throw new GitOutputException($"git rev-parse printed {lines.Length} lines for {queries.Length} queries.");
        }

        return lines;
    }

    /// <param name="TopLevel">Top-level directory of the working tree, null for a bare repository.</param>
    /// <param name="GitDirectory">Absolute git directory.</param>
    /// <param name="CommonDirectory">Directory shared by all worktrees, absolute or relative to where git ran.</param>
    private sealed record Locations(string? TopLevel, string GitDirectory, string CommonDirectory);
}
