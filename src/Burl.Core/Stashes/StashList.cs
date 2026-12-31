using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Stashes;

/// <summary>
/// The list of stashes. git deletes a stash only by its place in the list, and the places shift when another program
/// stashes changes at the same time.
/// </summary>
internal static partial class StashList
{
    /// <summary>Names the newest stash.</summary>
    public const string Ref = "refs/stash";

    private const int DropAttempts = 3;

    /// <returns>The commit ids, the newest stash first.</returns>
    public static async Task<IReadOnlyList<string>> ReadAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["stash", "list", "-z", "--format=%H"], cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Adds a commit with changes to the list.</summary>
    public static Task StoreAsync(WriteSession session, string commit, string message) =>
        session.RunAsync(["stash", "store", "--quiet", "--message", message, commit], CancellationToken.None);

    /// <summary>The message of a stash, which the list shows too.</summary>
    public static async Task<string> MessageOfAsync(WriteSession session, string commit)
    {
        var message = await session.ReadAsync(["log", "-1", "--encoding=UTF-8", "--format=%B", commit, "--"], CancellationToken.None);
        return Encoding.UTF8.GetString(message.StandardOutput.Span).Trim();
    }

    /// <summary>
    /// Deletes a stash. When another program has made a stash in between and git has deleted that one, it goes back to the
    /// list.
    /// </summary>
    /// <exception cref="StashNotFoundException">No stash has this commit.</exception>
    /// <exception cref="StashNotDroppedException">Other programs kept changing the list.</exception>
    public static async Task DropAsync(WriteSession session, string commit)
    {
        for (var attempt = 0; attempt < DropAttempts; attempt++)
        {
            await session.WaitForOthersAsync(CancellationToken.None);
            var before = await ReadAsync(session, CancellationToken.None);
            var place = before.TakeWhile(stash => stash != commit).Count();
            if (place == before.Count)
            {
                throw new StashNotFoundException(commit);
            }

            var result = await session.RunAsync(["stash", "drop", $"stash@{{{place}}}"], CancellationToken.None);
            var dropped = Dropped().Match(Encoding.UTF8.GetString(result.StandardOutput.Span)).Groups["commit"].Value;
            var after = await ReadAsync(session, CancellationToken.None);
            var isDropped = after.Count(stash => stash == commit) < before.Count(stash => stash == commit);
            if (isDropped && dropped == commit)
            {
                return;
            }

            // git reads the commit before it deletes the entry, so it can name the right one and still delete another.
            string[] others = dropped == commit ? [.. before.Except(after)] : [dropped];
            if (others is [] or [""])
            {
                throw new StashNotDroppedException("git deleted a stash that another program had just made instead. No list shows it any more: 'git fsck --lost-found' finds its commit.");
            }

            foreach (var other in others)
            {
                await StoreAsync(session, other, await MessageOfAsync(session, other));
            }

            if (isDropped)
            {
                return;
            }
        }

        throw new StashNotDroppedException("Another program changes the list of stashes all the time. Try again when it has finished.");
    }

    /// <summary>Finds the files that a stash has staged with another content than in the folder.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="changed">What it has in the folder.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    internal static async Task<IReadOnlyList<string>> FindOnlyStagedAsync(WriteSession session, string stash, TreeChanges changed, CancellationToken cancellationToken)
    {
        var staged = await TreeChanges.BetweenAsync(session, stash + "^1", stash + "^2", cancellationToken);
        return [.. staged.Contents.Except(changed.Contents).Select(content => content.Path).Order(StringComparer.Ordinal)];
    }

    /// <summary>Stable in the C locale.</summary>
    [GeneratedRegex(@"^Dropped .*\((?<commit>[0-9a-f]{40,64})\)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Dropped();
}

/// <summary>A stash is still in the list.</summary>
public sealed class StashNotDroppedException : Exception
{
    public StashNotDroppedException(string message)
        : base(message)
    {
    }

    private StashNotDroppedException(string message, Exception inner)
        : base(message, inner)
    {
    }

    /// <summary>Its changes are in the working tree already.</summary>
    public StashNotDroppedException(Exception inner)
        : base($"The changes of the stash are in the working tree, but the stash could not be deleted and is still in the list. {ReasonOf(inner)}".TrimEnd(), inner)
    {
    }

    /// <summary>Its changes are in the working tree, but it was applied without its staged versions.</summary>
    public static StashNotDroppedException HasStaged(IReadOnlyList<string> paths) =>
        new($"The changes of the stash are in the working tree. The stash is still in the list, because only it has the staged {(paths.Count == 1 ? "version" : "versions")} of {FilesInTheWayException.Name(paths)}. Delete it when you do not need {(paths.Count == 1 ? "that" : "those")}.");

    /// <summary>
    /// git takes files for unchanged that have other line endings than the stash, so it did not write them. Usually an
    /// earlier write damaged them, but those of the stash can be the wrong ones as well.
    /// </summary>
    /// <param name="paths">The files.</param>
    /// <param name="converted">Those of them that git would convert again when it writes them.</param>
    /// <param name="repository">The repository.</param>
    internal static StashNotDroppedException NotWritten(IReadOnlyList<string> paths, IReadOnlyList<string> converted, RepositoryContext repository)
    {
        var (have, look, delete) = paths.Count == 1
            ? ("has", "Look at the file, and delete the stash when it is right.", "delete the file in the folder and discard its deletion: git writes it again then.")
            : ("have", "Look at the files, and delete the stash when they are right.", "delete the files in the folder and discard their deletion: git writes them again then.");
        var line = converted.Count == 0 ? "" : $"add {BinaryAsTextException.Line(converted)} at the end of {BinaryAsTextException.OwnAttributesOf(repository)}, ";
        return new($"The changes of the stash are in the working tree, but {FilesInTheWayException.Name(paths)} {have} other line endings in the folder than in the stash, and git does not see that. The stash is still in the list. {look} Otherwise {line}{delete}");
    }

    /// <summary>git applied the stash, but not all of its files are there.</summary>
    internal static StashNotDroppedException NotFound(IReadOnlyList<string> paths) => new(
        $"git applied the stash, but {FilesInTheWayException.Name(paths)} {(paths.Count == 1 ? "is" : "are")} not in the folder. The stash is still in the list. Look where git has put the changes, and delete the stash when you have them.");

    /// <summary>git applied the stash and still reported a conflict, but none that it left in a file.</summary>
    internal static StashNotDroppedException NotCertain() => new(
        "The changes of the stash are in the working tree, but git was not sure where some files belong, because a folder was renamed. The stash is still in the list. Look at your files, and delete the stash when they are right.");

    /// <summary>Nobody knows whether the files are as the stash has them.</summary>
    internal static StashNotDroppedException NotCompared(Exception inner) => new(
        $"git applied the stash, but Burl could not compare it with the files. The stash is still in the list. Look at your files, and delete the stash when they are right. {ReasonOf(inner)}".TrimEnd(), inner);

    private static string ReasonOf(Exception exception) =>
        exception is GitCommandFailedException failed ? failed.StandardError.Trim() : exception.Message;
}
