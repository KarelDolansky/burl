using System.Text;
using Burl.Core.Files;

namespace Burl.Core.Operations;

/// <summary>
/// The list git keeps while it cherry-picks or reverts several commits: the one it stopped at, or that was committed
/// since, and the ones after it. One commit alone has no list.
/// </summary>
internal static class SequencerTodo
{
    private const long MaxBytes = 1024 * 1024;

    public static string PathIn(IRepositoryFiles files, string gitDirectory) => files.Combine(gitDirectory, "sequencer", "todo");

    /// <returns>The lines <c>pick &lt;commit&gt; &lt;subject&gt;</c> or <c>revert …</c>; empty without a list.</returns>
    public static async Task<IReadOnlyList<string>> ReadAsync(IRepositoryFiles files, string gitDirectory, CancellationToken cancellationToken)
    {
        var file = await files.ReadAsync(PathIn(files, gitDirectory), MaxBytes, cancellationToken);
        return file.Content is null
            ? []
            : [.. Encoding.UTF8.GetString(file.Content).Split('\n').Where(line => line.Length > 0 && !line.StartsWith('#'))];
    }

    /// <returns>The ids of the commits after the one it stopped at.</returns>
    public static async Task<IReadOnlyList<string>> ReadRestAsync(IRepositoryFiles files, string gitDirectory, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(files, gitDirectory, cancellationToken)).Skip(1).Select(line => line.Split(' ')).Where(words => words.Length > 1).Select(words => words[1])];
}
