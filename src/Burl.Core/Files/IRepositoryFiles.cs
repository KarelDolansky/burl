namespace Burl.Core.Files;

/// <summary>A file read from the git directory or the LFS store.</summary>
/// <param name="Exists">The path is a regular file.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="Content">Its bytes; null when missing or larger than the limit.</param>
public sealed record StoredFile(bool Exists, long Size, byte[]? Content)
{
    public static StoredFile Missing { get; } = new(false, 0, null);
}

/// <summary>What a working-tree path is.</summary>
public enum WorkingTreeEntryKind
{
    /// <summary>Nothing, or a directory, is at the path.</summary>
    Missing,
    File,
    TooLarge,

    /// <summary>A symbolic link; like git, its content is the target path.</summary>
    SymbolicLink,

    /// <summary>A FIFO, socket or device: nothing git tracks as file content.</summary>
    Other,
}

/// <param name="Kind">What the path is.</param>
/// <param name="Size">The file's size; 0 unless <see cref="WorkingTreeEntryKind.File"/> or <see cref="WorkingTreeEntryKind.TooLarge"/>.</param>
/// <param name="Content">The file's bytes, or the link target as UTF-8 with <c>/</c> separators.</param>
public sealed record WorkingTreeEntry(WorkingTreeEntryKind Kind, long Size, byte[]? Content);

/// <summary>
/// The files of an open repository outside what git commands print: state files in the git directory (merge, rebase),
/// the LFS store and working-tree files. Local repositories read the disk; remote ones run fixed POSIX commands over
/// ssh. Paths are absolute on the repository's machine.
/// </summary>
public interface IRepositoryFiles
{
    /// <summary>Joins a directory and a relative path with the machine's separator.</summary>
    string Combine(string directory, params string[] relativePaths);

    /// <summary>Which of the paths exist (as a file, directory or link).</summary>
    Task<IReadOnlySet<string>> ExistingAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken);

    /// <summary>Reads a regular file of at most <paramref name="limit"/> bytes.</summary>
    Task<StoredFile> ReadAsync(string path, long limit, CancellationToken cancellationToken);

    /// <summary>Reads a working-tree file without leaving the working tree through a linked directory.</summary>
    /// <param name="workingTree">Top level of the working tree.</param>
    /// <param name="path">A path validated by <see cref="Repositories.RepositoryPath.Validate"/>.</param>
    /// <param name="limit">Largest file read; larger ones are <see cref="WorkingTreeEntryKind.TooLarge"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="Repositories.InvalidRepositoryPathException">The path leads out of the working tree.</exception>
    Task<WorkingTreeEntry> ReadWorkingTreeAsync(string workingTree, string path, long limit, CancellationToken cancellationToken);
}
