using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Storage;

namespace Burl.Core.Diff;

/// <summary>
/// Hunks between two texts with git's own diff algorithm: both go to a private scratch directory and
/// <c>git diff --no-index</c> compares them. They are compared as shown, with line breaks normalised to LF.
/// </summary>
internal static class TextComparer
{
    /// <param name="temp">Holds both texts while git runs.</param>
    /// <param name="runner">Runs git.</param>
    /// <param name="directory">Directory git runs in, whose config sets the diff algorithm.</param>
    /// <param name="likelyAlgorithm">What that config probably says.</param>
    /// <param name="oldText">Old side.</param>
    /// <param name="newText">New side.</param>
    /// <param name="whitespace">Which whitespace changes to ignore.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    public static async Task<FileHunks> CompareAsync(
        SessionTempDirectory temp,
        IGitRunner runner,
        string directory,
        string likelyAlgorithm,
        string oldText,
        string newText,
        WhitespaceMode whitespace,
        CancellationToken cancellationToken)
    {
        using var scratch = temp.CreateScratch();
        var oldFile = Path.Combine(scratch.Path, "old");
        var newFile = Path.Combine(scratch.Path, "new");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        await File.WriteAllTextAsync(oldFile, LineEndings.Normalize(oldText, LineEnding.Lf), utf8, cancellationToken);
        await File.WriteAllTextAsync(newFile, LineEndings.Normalize(newText, LineEnding.Lf), utf8, cancellationToken);

        return await DiffService.WithAlgorithmAsync(
            runner,
            directory,
            likelyAlgorithm,
            async algorithm =>
            {
                var result = await HistogramLimit.RunAsync(
                    algorithm,
                    (used, token) =>
                    {
                        string[] arguments =
                        [
                            "diff", "--no-index", "-U0", "--no-color", "--diff-algorithm=" + used,
                            .. DiffService.WhitespaceArguments(whitespace), "--", oldFile, newFile,
                        ];
                        return runner.RunAsync(new GitRequest(directory, arguments) { SuccessExitCodes = new HashSet<int> { 0, 1 } }, token);
                    },
                    cancellationToken);
                return HunkParser.Parse(result.StandardOutput.Span);
            },
            cancellationToken);
    }
}
