using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Ssh;
using Burl.Core.Trust;
using Burl.Core.Writing;

namespace Burl.Core.Repositories;

/// <summary>An open repository: its locations, the runner that applies its trust decision, and its object reader.</summary>
/// <param name="WorkingTree">Top-level directory of the working tree; <see langword="null"/> for a bare repository.</param>
/// <param name="GitDirectory">Absolute git directory of this working tree.</param>
/// <param name="CommonDirectory">Absolute directory shared by all worktrees (objects, refs).</param>
/// <param name="IsPartialClone">Objects may be missing locally; git downloads them only for a write (<c>GIT_NO_LAZY_FETCH</c>).</param>
/// <param name="Capabilities">Features of the installed git.</param>
/// <param name="Trust">The trust decision every invocation follows.</param>
/// <param name="Runner">Runs git in this repository with the trust overrides.</param>
/// <param name="Objects">Reads objects of this repository.</param>
/// <param name="Stamp">Tells whether the repository changed in a way that makes the above wrong.</param>
/// <param name="Remote">The server of a repository opened over SSH; <see langword="null"/> for a local one.</param>
/// <param name="RemoteFiles">Reads the files of a repository opened over SSH.</param>
public sealed record RepositoryContext(
    string? WorkingTree,
    string GitDirectory,
    string CommonDirectory,
    bool IsPartialClone,
    GitCapabilities Capabilities,
    TrustAssessment Trust,
    IGitRunner Runner,
    GitObjectReader Objects,
    RepositoryStamp Stamp,
    SshDestination? Remote = null,
    IRepositoryFiles? RemoteFiles = null) : IAsyncDisposable
{
    /// <summary>
    /// The <c>diff.algorithm</c> when the repository was opened. The user's own config is not watched, so it can have
    /// changed since, unless Burl changed it; on a server it is, and the repository is opened again.
    /// </summary>
    public string DiffAlgorithm { get; init; } = DiffService.DefaultAlgorithm;

    /// <summary>Absolute directory where Git LFS keeps the objects of the repository.</summary>
    public required string LfsDirectory { get; init; }

    /// <summary>Whether filters other than Git LFS were configured when the repository was opened.</summary>
    public bool HasFilters { get; init; }

    /// <summary>
    /// Whether git noted where HEAD and the branches were when the repository was opened. Without that nothing finds
    /// commits that leave their branch.
    /// </summary>
    public bool KeepsReflog { get; init; } = true;

    /// <summary>Finds tracked files that git would store wrong.</summary>
    internal UnstorableFiles UnstorableFiles { get; } = new();

    /// <summary>The index of the working tree, for a local repository.</summary>
    internal IndexFile Index { get; } = new(GitDirectory);

    public bool IsBare => WorkingTree is null;

    /// <summary>The repository is on another machine; Burl only reads it.</summary>
    public bool IsRemote => Remote is not null;

    /// <summary>Files outside git's output: the disk, or fixed commands on the server.</summary>
    public IRepositoryFiles Files => RemoteFiles ?? LocalRepositoryFiles.Instance;

    /// <summary>What identifies the repository in settings and the trust store: the local path or the ssh:// URL.</summary>
    public string Location => Remote is null ? CommandDirectory : new SshLocation(Remote, CommandDirectory).ToString();

    /// <summary>
    /// What identifies the repository with all its worktrees in settings: the common git directory, as an ssh:// URL for
    /// a repository on a server.
    /// </summary>
    public string CommonLocation => Remote is null ? CommonDirectory : new SshLocation(Remote, CommonDirectory).ToString();

    /// <summary>Directory git commands run in.</summary>
    public string CommandDirectory => WorkingTree ?? GitDirectory;

    public GitRequest Request(params IReadOnlyList<string> arguments) => new(CommandDirectory, arguments);

    /// <summary>Whether this still describes the repository; if not, it has to be opened again.</summary>
    public Task<bool> IsCurrentAsync(CancellationToken cancellationToken) => Stamp.IsCurrentAsync(Runner, CommandDirectory, cancellationToken);

    /// <summary>For a repository that was closed or opened again: a write or a read that has begun with this one comes to its end.</summary>
    public Task RetireAsync() => Objects.RetireAsync();

    public ValueTask DisposeAsync() => Objects.DisposeAsync();
}
