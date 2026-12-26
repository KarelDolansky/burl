using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Files;

/// <summary>The file tree at a commit, one directory at a time (<c>git ls-tree</c>), so large trees load on demand.</summary>
public static class TreeService
{
    /// <summary>The entries of <paramref name="directory"/> at <paramref name="revision"/>.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="revision">Any revision; HEAD when <see langword="null"/>. An unborn HEAD gives an empty listing.</param>
    /// <param name="directory">Repository-relative directory; the top when empty.</param>
    /// <param name="cancellationToken">Stops git.</param>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="HeadUnreadableException">HEAD is wanted, and git cannot read its commit.</exception>
    /// <exception cref="PathNotFoundException">The directory does not exist at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The directory is not allowed.</exception>
    public static async Task<TreeListing> ListAsync(RepositoryContext repository, string? revision, string? directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var path = string.IsNullOrEmpty(directory) ? string.Empty : RepositoryPath.ValidateDirectory(directory);
        var commit = await RevisionService.ResolveCommitAsync(repository, revision ?? "HEAD", cancellationToken);
        if (commit is null)
        {
            if (revision is not null || path.Length > 0)
            {
                throw new RevisionNotFoundException($"'{revision ?? "HEAD"}' does not name a commit.");
            }

            return await UnreadableHead.FindAsync(repository, cancellationToken) is { } unreadable ? throw unreadable : new TreeListing(null, path, []);
        }

        var arguments = path.Length == 0 ? new[] { "ls-tree", "-z", "-l", commit } : ["ls-tree", "-z", "-l", commit, "--", path + "/"];
        var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        var entries = TreeParser.Parse(result.StandardOutput.Span);
        if (entries.Count == 0 && path.Length > 0)
        {
            throw new PathNotFoundException($"'{path}' is not a directory at {commit[..12]}.");
        }

        return new TreeListing(commit, path, [.. entries.OrderBy(Order).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.Ordinal)]);
    }

    /// <summary>The commit a revision names and the entry of <paramref name="path"/> there, which must be a file.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<CommitFile> ResolveFileAsync(RepositoryContext repository, string revision, string path, CancellationToken cancellationToken)
    {
        var file = await ResolveFileOrSubmoduleAsync(repository, revision, path, cancellationToken);
        return file.Entry.Kind == TreeEntryKind.Submodule ? throw NotAFile(path, file.Commit) : file;
    }

    /// <summary><see cref="ResolveFileAsync"/> for what git also keeps for a submodule, such as its history.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is neither a file nor a submodule at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<CommitFile> ResolveFileOrSubmoduleAsync(RepositoryContext repository, string revision, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        var commit = await RevisionService.ResolveCommitAsync(repository, revision, cancellationToken)
            ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");
        var listed = await repository.Runner.RunAsync(repository.Request("ls-tree", "-z", "-l", commit, "--", path), cancellationToken);
        var entry = TreeParser.Parse(listed.StandardOutput.Span).FirstOrDefault(candidate => candidate.Path == path);
        return entry is null or { Kind: TreeEntryKind.Directory } ? throw NotAFile(path, commit) : new CommitFile(commit, entry);
    }

    private static PathNotFoundException NotAFile(string path, string commit) => new($"'{path}' is not a file at {commit[..12]}.");

    private static int Order(TreeEntry entry) => entry.Kind == TreeEntryKind.Directory ? 0 : 1;
}
