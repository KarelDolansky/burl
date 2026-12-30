using System.Globalization;
using System.Text;
using Burl.Core.Git;

namespace Burl.Core.Remotes;

/// <summary>A commit in a <see cref="CommitList"/>.</summary>
public sealed record ListedCommit(string Id, string Author, string Subject);

/// <summary>Commits that a push takes to the remote, or away from it.</summary>
/// <param name="Count">How many there are.</param>
/// <param name="Latest">The newest of them, newest first.</param>
public sealed record CommitList(long Count, IReadOnlyList<ListedCommit> Latest)
{
    private const int Shown = 10;

    /// <param name="readAsync">Runs a read command.</param>
    /// <param name="revisions">Which commits, as <c>git rev-list</c> takes them.</param>
    /// <exception cref="GitException">git cannot tell.</exception>
    internal static async Task<CommitList> ReadAsync(Func<IReadOnlyList<string>, Task<GitResult>> readAsync, IReadOnlyList<string> revisions)
    {
        var count = await readAsync(["rev-list", "--count", .. revisions, "--"]);
        var latest = await readAsync(["log", "-z", $"--max-count={Shown}", "--encoding=UTF-8", "--format=tformat:%H%x00%aN%x00%s", .. revisions, "--"]);
        return new CommitList(
            long.Parse(Encoding.ASCII.GetString(count.StandardOutput.Span), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture),
            [.. Encoding.UTF8.GetString(latest.StandardOutput.Span).Split('\0').Chunk(3).Where(fields => fields.Length == 3).Select(fields => new ListedCommit(fields[0], fields[1], fields[2]))]);
    }
}
