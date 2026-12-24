using Burl.Core.Git;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>
/// What the decisions made at opening rest on: where the repository is, and what its own config defines. Once it
/// differs, the trust decision, the running git processes and the watched directories may belong to another repository.
/// </summary>
public sealed class RepositoryStamp
{
    private readonly IReadOnlyList<string> _paths;
    private readonly IReadOnlyList<FileState> _states;
    private readonly IReadOnlyList<ConfigEntry>? _config;
    private readonly Func<IReadOnlyList<ConfigEntry>, List<ConfigEntry>> _compared;

    /// <param name="paths">The files that are looked at.</param>
    /// <param name="states">What they were.</param>
    /// <param name="config">The part of the config that is compared; null when the files say enough.</param>
    /// <param name="compared">Picks that part.</param>
    private RepositoryStamp(
        IReadOnlyList<string> paths,
        IReadOnlyList<FileState> states,
        IReadOnlyList<ConfigEntry>? config,
        Func<IReadOnlyList<ConfigEntry>, List<ConfigEntry>> compared)
    {
        _paths = paths;
        _states = states;
        _config = config;
        _compared = compared;
    }

    /// <summary>
    /// A repository on this machine, by the files that locate it and hold its config: git writes them anew when it
    /// creates a repository or a worktree. Taken before the config is read, so that a later change is noticed.
    /// </summary>
    public static RepositoryStamp Of(string? workingTree, string gitDirectory, string commonDirectory)
    {
        ArgumentNullException.ThrowIfNull(gitDirectory);
        ArgumentNullException.ThrowIfNull(commonDirectory);
        List<string> paths =
        [
            Path.Combine(commonDirectory, "config"),
            Path.Combine(gitDirectory, "config.worktree"),
            Path.Combine(gitDirectory, "commondir"),
        ];
        if (workingTree is not null)
        {
            paths.Add(Path.Combine(workingTree, ".git"));
        }

        return new RepositoryStamp(paths, [.. paths.Select(FileState.Of)], null, Local);
    }

    /// <summary>
    /// A repository on a server, by the whole config that applies there; its files cannot be looked at as cheaply. What
    /// was read from the config at opening then also stays right, without asking the server for it again.
    /// </summary>
    public static RepositoryStamp OfRemote(IReadOnlyList<ConfigEntry> config) => new([], [], Stored(config), Stored);

    /// <summary>
    /// Adds the content of the config when it includes other files: which ones count can depend on the branch, so only
    /// git can tell.
    /// </summary>
    public RepositoryStamp WithIncludes(IReadOnlyList<ConfigEntry> config)
    {
        var local = Local(config);
        return local.Any(IsInclude) ? new RepositoryStamp(_paths, _states, local, Local) : this;
    }

    /// <summary>Whether the repository is still the one that was opened, with the same config.</summary>
    /// <param name="runner">Reads the config, which runs nothing the repository defines.</param>
    /// <param name="repositoryPath">Directory git commands run in.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public async Task<bool> IsCurrentAsync(IGitRunner runner, string repositoryPath, CancellationToken cancellationToken)
    {
        if (!_paths.Select(FileState.Of).SequenceEqual(_states))
        {
            return false;
        }

        if (_config is null)
        {
            return true;
        }

        try
        {
            return _compared(await RepositoryConfig.ReadAsync(runner, repositoryPath, cancellationToken)).SequenceEqual(_config);
        }
        catch (GitCommandFailedException)
        {
            return false;
        }
    }

    private static List<ConfigEntry> Local(IReadOnlyList<ConfigEntry> config) => [.. config.Where(entry => entry.IsRepositoryLocal)];

    /// <summary>Everything but what Burl itself passes on the command line.</summary>
    private static List<ConfigEntry> Stored(IReadOnlyList<ConfigEntry> config) => [.. config.Where(entry => entry.Scope != "command")];

    private static bool IsInclude(ConfigEntry entry) =>
        entry.Key == "include.path" || entry.Key.StartsWith("includeif.", StringComparison.Ordinal);

    /// <summary>A file by its length and modification time (of the target of a link); of anything else only the kind.</summary>
    private readonly record struct FileState(bool IsDirectory, long? Length, DateTime? Modified)
    {
        public static FileState Of(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    return new FileState(Directory.Exists(path), null, null);
                }

                var target = file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true) as FileInfo;
                return target is { Exists: true } ? new FileState(false, target.Length, target.LastWriteTimeUtc) : default;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return default;
            }
        }
    }
}
