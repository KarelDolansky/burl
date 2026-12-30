using System.Collections.ObjectModel;
using Burl.Core.Content;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// How changes come back that a merge or rebase puts aside: by which attributes git writes them, and under which names. This
/// is known before only while one side alone changes <c>.gitattributes</c>, because otherwise git merges those first. For the
/// rest <see cref="AutoStash.FindDamagedAsync"/> compares the files afterwards.
/// </summary>
/// <param name="Commit">The commit whose attributes count; null for those of the working tree.</param>
/// <param name="Renamed">The new names, by the old ones, of files that are renamed meanwhile.</param>
internal sealed record ReturningChanges(string? Commit, IReadOnlyDictionary<string, string> Renamed)
{
    private static readonly ReadOnlyDictionary<string, string> NoNames = ReadOnlyDictionary<string, string>.Empty;

    public string NameOf(string path) => Renamed.GetValueOrDefault(path, path);

    /// <summary>After a merge of a commit, or a rebase onto it, that has not begun.</summary>
    /// <param name="session">The write.</param>
    /// <param name="other">The commit.</param>
    /// <param name="local">The changes of the user.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns><see langword="null"/> when it is not known, and when they come back by the attributes and names that they have.</returns>
    public static async Task<ReturningChanges?> AfterAsync(WriteSession session, string other, TreeChanges local, CancellationToken cancellationToken)
    {
        if (!local.Files.Any() || await FilesInTheWay.MergeBasesAsync(session, "HEAD", other, cancellationToken) is not [var common])
        {
            return null;
        }

        var theirs = await TreeChanges.BetweenAsync(session, common, other, cancellationToken);
        var renamed = AreMoved(local, theirs) ? await TreeChanges.RenamesAsync(session, common, other, cancellationToken) : NoNames;
        if (!ChangeAttributes(theirs))
        {
            return renamed.Count > 0 ? new ReturningChanges(Commit: null, renamed) : null;
        }

        return session.Repository.Capabilities.ReadsAttributesOfCommits
            && !ChangeAttributes(local)
            && !ChangeAttributes(await TreeChanges.BetweenAsync(session, common, "HEAD", cancellationToken))
            && !await HasUntrackedAttributesAsync(session, local, cancellationToken)
                ? new ReturningChanges(other, renamed)
                : null;
    }

    /// <summary>After the rest of a merge or rebase in progress.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit that has the changes.</param>
    /// <param name="local">The changes.</param>
    /// <param name="rest">The commits that a rebase applies, those that it has applied included; none for a merge.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns><see langword="null"/> when it is not known.</returns>
    public static async Task<ReturningChanges?> AfterRestAsync(
        WriteSession session, string stash, TreeChanges local, IReadOnlyList<MergeStep> rest, CancellationToken cancellationToken)
    {
        var done = await TreeChanges.ToIndexAsync(session, stash + "^1", cancellationToken);
        var renamed = AreMoved(local, done) ? await TreeChanges.RenamesToIndexAsync(session, stash + "^1", cancellationToken) : NoNames;
        if (rest.Any(step => step.Changes.Deleted.Intersect(renamed.Values, StringComparer.Ordinal).Any()))
        {
            // A later commit renames the file again, perhaps back.
            return null;
        }

        return (ChangeAttributes(done), ChangeAttributes(local)) switch
        {
            (false, false) => new ReturningChanges(Commit: null, renamed),
            (false, true) => OfCommit(session, stash, renamed),
            (true, false) when !rest.Any(step => ChangeAttributes(step.Changes)) => new ReturningChanges(Commit: null, renamed),
            _ => null,
        };
    }

    /// <summary>After an abort, which goes back to the commit that the changes were made on.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit that has the changes.</param>
    /// <param name="local">The changes.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns><see langword="null"/> when it is not known.</returns>
    public static async Task<ReturningChanges?> AfterAbortAsync(WriteSession session, string stash, TreeChanges local, CancellationToken cancellationToken) =>
        ChangeAttributes(local) || ChangeAttributes(await TreeChanges.ToIndexAsync(session, stash + "^1", cancellationToken))
            ? OfCommit(session, stash, NoNames)
            : new ReturningChanges(Commit: null, NoNames);

    private static ReturningChanges? OfCommit(WriteSession session, string commit, IReadOnlyDictionary<string, string> renamed) =>
        session.Repository.Capabilities.ReadsAttributesOfCommits ? new ReturningChanges(commit, renamed) : null;

    private static bool ChangeAttributes(TreeChanges changes) => changes.Files.Any(GitAttributes.IsFile);

    /// <summary>Whether a changed file is not under its name any more. Only then the renames are worth a search.</summary>
    private static bool AreMoved(TreeChanges local, TreeChanges other) => other.Deleted.Intersect(local.Files, StringComparer.Ordinal).Any();

    /// <summary>Whether a <c>.gitattributes</c> that no commit has counts for a changed file. It stays while the changes are put aside.</summary>
    private static async Task<bool> HasUntrackedAttributesAsync(WriteSession session, TreeChanges local, CancellationToken cancellationToken)
    {
        var counting = local.Files.SelectMany(GitAttributes.CountingFor).Distinct(StringComparer.Ordinal)
            .Where(file => FileType.Of(Path.Combine(session.Repository.WorkingTree!, file)) != FileKind.Missing)
            .ToList();
        if (counting.Count == 0)
        {
            return false;
        }

        var listed = await session.ReadAsync(["ls-files", "--others", "-z", "--", .. counting], cancellationToken);
        return !listed.StandardOutput.IsEmpty;
    }
}
