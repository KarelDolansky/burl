namespace Burl.Core.Files;

/// <summary>What a tree entry is, from its git mode.</summary>
public enum TreeEntryKind
{
    File,
    Executable,
    Symlink,
    Directory,
    Submodule,
}

/// <summary>One entry of a directory at a commit.</summary>
/// <param name="Name">The last path segment.</param>
/// <param name="Path">Repository-relative path with forward slashes.</param>
/// <param name="Kind">File, executable, symlink, directory or submodule.</param>
/// <param name="ObjectId">The blob, tree or (for a submodule) commit id.</param>
/// <param name="Size">Size in bytes of a blob; <see langword="null"/> for directories, submodules and blobs that are not here (partial clone).</param>
public sealed record TreeEntry(string Name, string Path, TreeEntryKind Kind, string ObjectId, long? Size);

/// <summary>The entries of one directory at a commit: directories first, then by name.</summary>
/// <param name="Commit">Full id of the commit; <see langword="null"/> when HEAD has no commit yet.</param>
/// <param name="Path">The directory, repository-relative; empty for the top.</param>
/// <param name="Entries">The entries, not recursive.</param>
public sealed record TreeListing(string? Commit, string Path, IReadOnlyList<TreeEntry> Entries);

/// <summary>A file at a commit.</summary>
/// <param name="Commit">Full commit id.</param>
/// <param name="Entry">The file's tree entry.</param>
public sealed record CommitFile(string Commit, TreeEntry Entry);
