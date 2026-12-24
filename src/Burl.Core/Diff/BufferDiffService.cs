using Burl.Core.Content;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Diff;

/// <summary>An unsaved buffer to compare with one side of the repository.</summary>
/// <param name="From">Old side: <c>index</c> or a revision.</param>
/// <param name="Path">Path of the edited working-tree file.</param>
/// <param name="OldPath">Path on the old side of a rename.</param>
/// <param name="Content">The buffer's text.</param>
/// <param name="Whitespace">Which whitespace changes to ignore.</param>
/// <param name="Encoding">Encoding the old side is shown with (web name); detected when <see langword="null"/>.</param>
public sealed record BufferDiffRequest(
    FileSide From,
    string Path,
    string? OldPath,
    string Content,
    WhitespaceMode Whitespace,
    string? Encoding);

/// <summary>Two unsaved texts to compare, such as both sides of a merge of an edit with a newer file on disk.</summary>
/// <param name="OldContent">Old side.</param>
/// <param name="NewContent">New side.</param>
/// <param name="Whitespace">Which whitespace changes to ignore.</param>
public sealed record TextDiffRequest(string OldContent, string NewContent, WhitespaceMode Whitespace);

/// <summary>
/// Hunks of an unsaved buffer against the old side (plan 4.9 Editing), so ribbons follow typing with git's own diff
/// algorithm (<see cref="TextComparer"/>).
/// </summary>
public sealed class BufferDiffService(FileContentReader reader, SessionTempDirectory temp)
{
    /// <exception cref="ArgumentException">The old side is the working tree, is not text, or the repository is bare.</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public async Task<FileHunks> GetHunksAsync(RepositoryContext repository, BufferDiffRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(request);
        if (repository.IsBare)
        {
            throw new ArgumentException("A bare repository has no working tree to edit.");
        }

        if (request.From.Kind == FileSideKind.WorkingTree)
        {
            throw new ArgumentException("An edited buffer is compared with the index or a revision.");
        }

        RepositoryPath.Validate(request.Path);
        var old = await reader.ReadAsync(repository, request.From, request.OldPath ?? request.Path, full: true, request.Encoding, cancellationToken);
        var oldText = old.Kind switch
        {
            ContentKind.Text => old.Text!,
            ContentKind.Missing => "",
            _ => throw new ArgumentException($"The old side of '{request.Path}' is not text ({old.Kind})."),
        };

        return await TextComparer.CompareAsync(temp, repository.Runner, repository.CommandDirectory, repository.DiffAlgorithm, oldText, request.Content, request.Whitespace, cancellationToken);
    }

    /// <summary>Hunks between two texts, with the repository's diff algorithm.</summary>
    public Task<FileHunks> GetHunksAsync(RepositoryContext repository, TextDiffRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(request);
        return TextComparer.CompareAsync(temp, repository.Runner, repository.CommandDirectory, repository.DiffAlgorithm, request.OldContent, request.NewContent, request.Whitespace, cancellationToken);
    }
}
