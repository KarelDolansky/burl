using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Storage;

namespace Burl.Core.Diff;

/// <summary>Both files of a pair as shown, and the changes between them.</summary>
/// <param name="Old">Old side; missing for an added file.</param>
/// <param name="Current">New side; missing for a deleted file.</param>
/// <param name="Hunks">The changes; empty unless both sides are text or missing. They do not tell line endings apart.</param>
/// <param name="LineEndings">The line endings of both files when they are not the same.</param>
public sealed record FilePairDiff(FileContent Old, FileContent Current, IReadOnlyList<Hunk> Hunks, LineEndingChange? LineEndings = null);

/// <summary>
/// Compares two files on this computer that need not belong to a repository, such as those <c>git difftool</c> passes to
/// its tool. git runs in the root directory, where only the user's own config applies.
/// </summary>
public sealed class FilePairService(FileContentReader reader, IGitRunner runner, SessionTempDirectory temp)
{
    /// <param name="oldFile">Absolute path, or <see langword="null"/> when there is no old version.</param>
    /// <param name="newFile">Absolute path, or <see langword="null"/> when there is no new version.</param>
    /// <param name="whitespace">Which whitespace changes to ignore.</param>
    /// <param name="full">Load large files too.</param>
    /// <param name="encoding">Encoding both sides are shown with (web name); detected when <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the reads and git.</param>
    /// <exception cref="ArgumentException">Neither file is given, or the encoding is unknown.</exception>
    public async Task<FilePairDiff> CompareAsync(
        string? oldFile,
        string? newFile,
        WhitespaceMode whitespace,
        bool full,
        string? encoding,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetPathRoot(newFile ?? oldFile ?? throw new ArgumentException("There is no file to compare."))!;
        var old = await ReadAsync(oldFile, full, encoding, cancellationToken);
        var current = await ReadAsync(newFile, full, encoding, cancellationToken);
        if (TextOf(old) is not { } oldText || TextOf(current) is not { } newText)
        {
            return new FilePairDiff(old, current, []);
        }

        var compared = await TextComparer.CompareAsync(temp, runner, directory, DiffService.DefaultAlgorithm, oldText, newText, whitespace, cancellationToken);
        return new FilePairDiff(old, current, compared.Hunks, LineEndings.Compare(oldText, newText));
    }

    private async Task<FileContent> ReadAsync(string? file, bool full, string? encoding, CancellationToken cancellationToken) =>
        file is null ? new FileContent(ContentKind.Missing, 0) : await reader.ReadFileAsync(file, full, encoding, cancellationToken);

    private static string? TextOf(FileContent content) => content.Kind switch
    {
        ContentKind.Text => content.Text,
        ContentKind.Missing => "",
        _ => null,
    };
}
