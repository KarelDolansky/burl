using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Diff;

/// <summary>
/// Hunks between two versions of a file as they are shown. git compares what it stores: the pointers of Git LFS files,
/// and a working-tree file after its filter. Their lines need not be the lines on screen, so such files are compared again
/// as shown (<see cref="TextComparer"/>).
/// </summary>
public sealed class ShownDiffService(FileContentReader reader, IGitRunner runner, SessionTempDirectory temp)
{
    /// <param name="repository">The open repository.</param>
    /// <param name="from">The old side.</param>
    /// <param name="to">The new side.</param>
    /// <param name="path">Path on the new side.</param>
    /// <param name="oldPath">Path on the old side of a rename; <see langword="null"/> when unchanged.</param>
    /// <param name="whitespace">Which whitespace changes to ignore.</param>
    /// <param name="full">Whether files above <see cref="ContentOptions.MaxInlineBytes"/> are shown.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    /// <exception cref="ArgumentException">The two sides cannot be compared (the same side twice).</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public async Task<FileHunks> GetHunksAsync(
        RepositoryContext repository,
        FileSide from,
        FileSide to,
        string path,
        string? oldPath,
        WhitespaceMode whitespace,
        bool full,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var filteredPath = !repository.HasFilters ? null
            : to.Kind == FileSideKind.WorkingTree ? path
            : from.Kind == FileSideKind.WorkingTree ? oldPath ?? path
            : null;
        var compared = DiffService.GetHunksAsync(repository, from, to, path, oldPath, whitespace, cancellationToken);
        var filtered = filteredPath is null ? Task.FromResult(false) : HasFilterAsync(repository, filteredPath, cancellationToken);
        await Task.WhenAll(compared, filtered);
        var hunks = compared.Result;
        return hunks.IsConverted || (filtered.Result && !hunks.IsBinary)
            ? await CompareShownAsync(repository, hunks, (from, oldPath ?? path), (to, path), whitespace, full, cancellationToken)
            : hunks;
    }

    private async Task<FileHunks> CompareShownAsync(
        RepositoryContext repository,
        FileHunks compared,
        (FileSide Side, string Path) from,
        (FileSide Side, string Path) to,
        WhitespaceMode whitespace,
        bool full,
        CancellationToken cancellationToken)
    {
        var old = reader.ReadAsync(repository, from.Side, from.Path, full, encoding: null, cancellationToken);
        var current = reader.ReadAsync(repository, to.Side, to.Path, full, encoding: null, cancellationToken);
        await Task.WhenAll(old, current);
        if (TextOf(old.Result) is not { } oldText || TextOf(current.Result) is not { } newText)
        {
            return compared with { Hunks = [], IsBinary = true, IsConverted = true };
        }

        // The texts are files of this computer, also those of a repository on a server.
        var (git, directory) = repository.IsRemote ? (runner, Path.GetPathRoot(Path.GetTempPath())!) : (repository.Runner, repository.CommandDirectory);
        var shown = await TextComparer.CompareAsync(temp, git, directory, repository.DiffAlgorithm, oldText, newText, whitespace, cancellationToken);
        return compared.IsConverted ? compared with { Hunks = shown.Hunks, LineEndings = LineEndings.Compare(oldText, newText) }
            : shown.Hunks.SequenceEqual(compared.Hunks) ? compared
            : compared with { Hunks = shown.Hunks, IsConverted = true };
    }

    private static string? TextOf(FileContent content) => content.Kind switch
    {
        ContentKind.Text => content.Text,
        ContentKind.Missing => "",
        _ => null,
    };

    private static async Task<bool> HasFilterAsync(RepositoryContext repository, string path, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("check-attr", "-z", "filter", "--", RepositoryPath.Validate(path)),
            cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0') is [_, _, not ("unspecified" or "unset" or "set" or "lfs"), ..];
    }
}
