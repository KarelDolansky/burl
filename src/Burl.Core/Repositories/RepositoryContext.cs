using Burl.Core.Git;
using Burl.Core.Trust;

namespace Burl.Core.Repositories;

/// <summary>An open repository: its locations, the runner that applies its trust decision, and its object reader.</summary>
/// <param name="WorkingTree">Top-level directory of the working tree; <see langword="null"/> for a bare repository.</param>
/// <param name="GitDirectory">Absolute git directory of this working tree.</param>
/// <param name="CommonDirectory">Absolute directory shared by all worktrees (objects, refs, LFS objects).</param>
/// <param name="IsPartialClone">Objects may be missing locally; git never downloads them (<c>GIT_NO_LAZY_FETCH</c>).</param>
/// <param name="Capabilities">Features of the installed git.</param>
/// <param name="Trust">The trust decision every invocation follows.</param>
/// <param name="Runner">Runs git in this repository with the trust overrides.</param>
/// <param name="Objects">Reads objects of this repository.</param>
public sealed record RepositoryContext(
    string? WorkingTree,
    string GitDirectory,
    string CommonDirectory,
    bool IsPartialClone,
    GitCapabilities Capabilities,
    TrustAssessment Trust,
    IGitRunner Runner,
    GitObjectReader Objects) : IAsyncDisposable
{
    public bool IsBare => WorkingTree is null;

    /// <summary>Directory git commands run in.</summary>
    public string CommandDirectory => WorkingTree ?? GitDirectory;

    public GitRequest Request(params IReadOnlyList<string> arguments) => new(CommandDirectory, arguments);

    public ValueTask DisposeAsync() => Objects.DisposeAsync();
}
