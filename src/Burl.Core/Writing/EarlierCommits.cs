using System.Text;
using Burl.Core.Parsing;

namespace Burl.Core.Writing;

/// <summary>
/// The commits that a shallow clone (<c>git clone --depth</c>) does not have. git takes the oldest commits it has for ones
/// without a parent, and says nothing: what replaces one of them has no earlier history, so a forced push deletes that from
/// the remote too, and a revert of one deletes all of its files.
/// </summary>
internal static class EarlierCommits
{
    /// <summary>What an amended or edited commit without a parent leads to.</summary>
    public const string CutOff = "git would replace it with a commit without any history, and a forced push of that would delete the earlier commits from the remote too.";

    private const long MaxFileBytes = 64 * 1024 * 1024;
    private static readonly IReadOnlySet<int> MergeBaseExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>Call it before a write that replaces a commit or looks at what the commit changed.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">Its full id.</param>
    /// <param name="consequence">What git would do, as a sentence.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="EarlierCommitsMissingException">The commit before it is not here.</exception>
    public static async Task EnsureAreHereAsync(WriteSession session, string commit, string consequence, CancellationToken cancellationToken)
    {
        if ((await OldestAsync(session, cancellationToken)).Contains(commit))
        {
            throw EarlierCommitsMissingException.Before(commit, consequence);
        }
    }

    /// <summary>Call it before a rebase.</summary>
    /// <param name="session">The write.</param>
    /// <param name="upstream">The commits that it leads to are not applied again.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="EarlierCommitsMissingException">git would apply a commit whose changes it does not know.</exception>
    public static async Task EnsureAreHereForRebaseAsync(WriteSession session, string upstream, CancellationToken cancellationToken)
    {
        if (await FindOldestOfAsync(session, [$"{upstream}..HEAD"], cancellationToken) is { } commit)
        {
            throw EarlierCommitsMissingException.Before(commit, "git would apply all of its files again, not only what it changed.");
        }
    }

    /// <summary>Call it before a push that replaces a remote branch.</summary>
    /// <param name="session">The write.</param>
    /// <param name="branch">The full name of the branch that is pushed.</param>
    /// <param name="tracking">The full name of the ref that says where the remote branch is.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="EarlierCommitsMissingException">The push would delete commits that are not here.</exception>
    public static async Task EnsureAreHereForPushAsync(WriteSession session, string branch, string tracking, CancellationToken cancellationToken)
    {
        if (await FindOldestOfAsync(session, [tracking, "^" + branch], cancellationToken) is { } commit
            && (await session.ReadAsync(["merge-base", branch, tracking], MergeBaseExitCodes, cancellationToken)).ExitCode != 0)
        {
            throw EarlierCommitsMissingException.ForPush(commit);
        }
    }

    /// <summary>What to do about a merge of branches whose common commit is not here.</summary>
    /// <returns><see langword="null"/> when all commits are here.</returns>
    public static async Task<EarlierCommitsMissingException?> ExplainUnrelatedAsync(WriteSession session, Exception failure, CancellationToken cancellationToken) =>
        (await OldestAsync(session, cancellationToken)).FirstOrDefault() is { } commit
            ? EarlierCommitsMissingException.Before(commit, "The two branches have no commit in common here, so git cannot merge them.", failure)
            : null;

    private static async Task<string?> FindOldestOfAsync(WriteSession session, IReadOnlyList<string> range, CancellationToken cancellationToken)
    {
        if (await OldestAsync(session, cancellationToken) is not { Count: > 0 } oldest)
        {
            return null;
        }

        var roots = await session.ReadAsync(["rev-list", "--max-parents=0", .. range, "--"], cancellationToken);
        return Encoding.ASCII.GetString(roots.StandardOutput.Span).Split('\n').FirstOrDefault(oldest.Contains);
    }

    /// <summary>The commits whose parents are not here, one id per line; a repository with all commits has no such file.</summary>
    private static async Task<IReadOnlySet<string>> OldestAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var repository = session.Repository;
        var file = await repository.Files.ReadAsync(repository.Files.Combine(repository.CommonDirectory, "shallow"), MaxFileBytes, cancellationToken);
        return file switch
        {
            { Content: { } content } => Encoding.ASCII.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal),
            { Exists: true } => throw new GitOutputException("The list of commits whose parents are not here is too large to read."),
            _ => new HashSet<string>(),
        };
    }
}

/// <summary>The write needs commits that a shallow clone does not have; nothing was done.</summary>
public sealed class EarlierCommitsMissingException : Exception
{
    private EarlierCommitsMissingException(string message, Exception? inner)
        : base(message, inner)
    {
    }

    /// <param name="commit">The commit whose parents are not here.</param>
    /// <param name="consequence">What git would do without them, as a sentence.</param>
    /// <param name="inner">git's own refusal, when it noticed.</param>
    internal static EarlierCommitsMissingException Before(string commit, string consequence, Exception? inner = null) => new(
        $"Nothing was done: this clone does not have the commits before {commit[..7]} (git clone --depth). {consequence} Get them first with 'git fetch --unshallow', then try again.",
        inner);

    /// <summary>All commits would not help here: the branch itself has lost its history.</summary>
    /// <param name="oldest">The oldest commit of the remote branch that is here.</param>
    internal static EarlierCommitsMissingException ForPush(string oldest) => new(
        "Nothing was pushed: your branch has no commit in common with the remote branch, so the push would delete the whole history of that branch, "
        + "and this clone does not have all of it (git clone --depth). This happens when the oldest commit of such a clone is amended. "
        + $"To keep the history, run 'git reset --soft {oldest[..7]}', which leaves your files as they are, and commit again.",
        inner: null);

    /// <summary>Whether missing commits can be the reason why git did not merge (stable in the C locale).</summary>
    internal static bool MayExplain(string output) => output.Contains("refusing to merge unrelated histories", StringComparison.Ordinal);
}
