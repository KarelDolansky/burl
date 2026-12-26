using System.Globalization;
using System.Text;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>What the merge, rebase, cherry-pick or revert in progress is doing, from the state files git keeps in the git directory.</summary>
/// <param name="Operation">The operation in progress, or null.</param>
/// <param name="Incoming">The commit being merged, cherry-picked or reverted; null for a rebase, and when the commit a cherry-pick or revert stopped at is made and the remaining ones wait.</param>
/// <param name="Message">The message git prepared for the commit that concludes it, without git's comments; null for a rebase.</param>
/// <param name="Branch">Rebase: the branch being rebased (without <c>refs/heads/</c>), null for a detached HEAD.</param>
/// <param name="Onto">Rebase: the commit the branch is rebased onto.</param>
/// <param name="Step">Rebase: the number of the commit being applied, from 1.</param>
/// <param name="Total">Rebase: the number of commits to apply.</param>
/// <param name="StoppedAt">Rebase: the commit the rebase stopped at, null when none.</param>
/// <param name="Remaining">Cherry-pick and revert: the number of commits to apply after the current one.</param>
/// <param name="HeadWhenStopped">Cherry-pick and revert of several commits: HEAD when git stopped. Aborting takes the commits made so far back only while HEAD is still there.</param>
public sealed record OperationDetails(
    OperationInProgress? Operation,
    string? Incoming,
    string? Message,
    string? Branch,
    string? Onto,
    int? Step,
    int? Total,
    string? StoppedAt,
    int? Remaining,
    string? HeadWhenStopped)
{
    /// <summary>Reads the state files, and with the reftable format the refs that take the place of some.</summary>
    public static async Task<OperationDetails> ReadAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var files = repository.Files;
        var gitDirectory = repository.GitDirectory;
        var operation = await StatusService.DetectOperationAsync(repository, cancellationToken);
        async Task<string?> FirstLine(params string[] path)
        {
            var file = await files.ReadAsync(files.Combine(gitDirectory, path), MaxStateFileBytes, cancellationToken);
            var line = file.Content is null ? null : FirstLineOf(Encoding.UTF8.GetString(file.Content));
            return string.IsNullOrEmpty(line) ? null : line;
        }

        async Task<int?> Number(params string[] path) =>
            int.TryParse(await FirstLine(path), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

        switch (operation)
        {
            case OperationInProgress.Merge or OperationInProgress.CherryPick or OperationInProgress.Revert:
                var message = await ReadPreparedMessageAsync(repository, cancellationToken);
                return new OperationDetails(
                    operation,
                    await OperationHead.ReadAsync(repository, HeadOf(operation.Value), cancellationToken),
                    message is null ? null : MessageWithoutComments(message, operation.Value),
                    null,
                    null,
                    null,
                    null,
                    null,
                    operation == OperationInProgress.Merge ? null : Math.Max(0, (await SequencerTodo.ReadAsync(files, gitDirectory, cancellationToken)).Count - 1),
                    operation == OperationInProgress.Merge ? null : await FirstLine("sequencer", "abort-safety"));
            case OperationInProgress.Rebase:
                var isMerge = (await files.ExistingAsync([files.Combine(gitDirectory, "rebase-merge")], cancellationToken)).Count == 1;
                var state = isMerge ? "rebase-merge" : "rebase-apply";
                var head = await FirstLine(state, "head-name");
                return new OperationDetails(
                    operation,
                    null,
                    null,
                    head is not null && head.StartsWith("refs/heads/", StringComparison.Ordinal) ? head["refs/heads/".Length..] : null,
                    await FirstLine(state, "onto"),
                    await Number(state, isMerge ? "msgnum" : "next"),
                    await Number(state, isMerge ? "end" : "last"),
                    await OperationHead.ReadAsync(repository, OperationHead.Rebase, cancellationToken),
                    null,
                    null);
            default:
                return new OperationDetails(operation, null, null, null, null, null, null, null, null, null);
        }
    }

    private const long MaxStateFileBytes = 1024 * 1024;
    private static readonly string[] RebaseStates = ["rebase-merge", "rebase-apply"];
    private const string DefaultComment = "#";

    /// <summary>Whether the commit a cherry-pick or revert stopped at is not made yet.</summary>
    internal static async Task<bool> IsAtCommitAsync(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken) =>
        await StoppedAtAsync(repository, operation, cancellationToken) is not null;

    /// <summary>The commit that a rebase, cherry-pick or revert stopped at: <see cref="StoppedAt"/> or <see cref="Incoming"/>.</summary>
    internal static Task<string?> StoppedAtAsync(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken) =>
        OperationHead.ReadAsync(repository, HeadOf(operation), cancellationToken);

    /// <summary>The commit that aborting goes back to: the branch before the rebase, or before a cherry-pick or revert of several commits.</summary>
    /// <returns><see langword="null"/> for a merge and for one commit, which HEAD did not move for.</returns>
    internal static Task<string?> StartAsync(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken) =>
        ReadFirstAsync(
            repository,
            operation switch
            {
                OperationInProgress.Rebase => [.. RebaseStates.Select(state => new[] { state, "orig-head" })],
                OperationInProgress.CherryPick or OperationInProgress.Revert => [["sequencer", "head"]],
                _ => [],
            },
            cancellationToken);

    /// <summary>
    /// The stash with the changes that git put aside when the operation started (<c>rebase.autoStash</c>,
    /// <c>merge.autoStash</c>) and applies when it ends, also when it is aborted. It is not in the list of stashes.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when there is none, also when <c>git gc</c> deleted it in the meantime: git then says so at the
    /// end of the operation and writes no file.
    /// </returns>
    internal static async Task<string?> AutoStashAsync(WriteSession session, OperationInProgress operation, CancellationToken cancellationToken) =>
        await NamedAutoStashAsync(session.Repository, operation, cancellationToken) is { } stash
            ? await session.ResolveAsync(stash + "^{commit}", cancellationToken)
            : null;

    private static Task<string?> NamedAutoStashAsync(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken) => operation switch
    {
        OperationInProgress.Merge => OperationHead.ReadAsync(repository, OperationHead.MergeAutoStash, cancellationToken),
        OperationInProgress.Rebase => ReadFirstAsync(repository, [.. RebaseStates.Select(state => new[] { state, "autostash" })], cancellationToken),
        _ => Task.FromResult<string?>(null),
    };

    /// <summary>
    /// The automatic stash of a rebase that git did not start (before git 2.47 when a hook refuses it, and when it is
    /// stopped then): the stash is all there is of the rebase, so git can neither continue nor abort it.
    /// </summary>
    /// <returns><see langword="null"/> when there is none.</returns>
    internal static async Task<string?> StashOfUnstartedRebaseAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await NamedAutoStashAsync(repository, OperationInProgress.Rebase, cancellationToken) is { } stash
        && (await repository.Files.ExistingAsync([.. RebaseStates.Select(state => repository.Files.Combine(repository.GitDirectory, state, "head-name"))], cancellationToken)).Count == 0
            ? stash
            : null;

    /// <returns>The commit in the first of the files that has one.</returns>
    private static async Task<string?> ReadFirstAsync(RepositoryContext repository, string[][] places, CancellationToken cancellationToken)
    {
        foreach (var place in places)
        {
            var file = await repository.Files.ReadAsync(repository.Files.Combine(repository.GitDirectory, place), MaxStateFileBytes, cancellationToken);
            if (file.Content is { } content && FirstLineOf(Encoding.UTF8.GetString(content)) is var commit && OperationHead.IsCommitId(commit))
            {
                return commit;
            }
        }

        return null;
    }

    private static string HeadOf(OperationInProgress operation) => operation switch
    {
        OperationInProgress.CherryPick => OperationHead.CherryPick,
        OperationInProgress.Revert => OperationHead.Revert,
        OperationInProgress.Rebase => OperationHead.Rebase,
        _ => OperationHead.Merge,
    };

    /// <summary>Whether the message git prepared ends with git's comments below a scissors line (<c>commit.cleanup=scissors</c>).</summary>
    internal static async Task<bool> HasScissorsAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await ReadPreparedMessageAsync(repository, cancellationToken) is { } message && message.Split('\n').Any(IsScissors);

    private static async Task<string?> ReadPreparedMessageAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var files = repository.Files;
        var file = await files.ReadAsync(files.Combine(repository.GitDirectory, "MERGE_MSG"), MaxStateFileBytes, cancellationToken);
        return file.Content is null ? null : Encoding.UTF8.GetString(file.Content);
    }

    private static bool IsScissors(string line) => line.TrimEnd('\r').EndsWith(" ------------------------ >8 ------------------------", StringComparison.Ordinal);

    private static string FirstLineOf(string text)
    {
        var end = text.IndexOf('\n', StringComparison.Ordinal);
        return (end < 0 ? text : text[..end]).Trim();
    }

    /// <summary>
    /// A cherry-pick or revert starts from the message of a commit, whose own lines may start with <c>#</c>: only the list
    /// of conflicts that git adds at the end is left out.
    /// </summary>
    private static string? MessageWithoutComments(string text, OperationInProgress operation)
    {
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var scissors = lines.FindIndex(IsScissors);
        var conflicts = ConflictList(lines);
        if (scissors >= 0)
        {
            lines = lines[..scissors];
        }
        else if (operation == OperationInProgress.Merge)
        {
            var comment = conflicts?.Comment ?? DefaultComment;
            lines.RemoveAll(line => line.StartsWith(comment, StringComparison.Ordinal));
        }
        else if (conflicts is { } list)
        {
            lines = lines[..list.Start];
        }

        var message = string.Join('\n', lines).Trim();
        return message.Length == 0 ? null : message;
    }

    /// <summary>
    /// The list of conflicts at the end of a message: <c># Conflicts:</c> and a line with a tab for each file. Its first
    /// line also tells which <c>core.commentChar</c> git wrote the comments with.
    /// </summary>
    private static (int Start, string Comment)? ConflictList(List<string> lines)
    {
        const string Title = " Conflicts:";
        var start = lines.FindLastIndex(line => line.EndsWith(Title, StringComparison.Ordinal));
        if (start < 0)
        {
            return null;
        }

        var comment = lines[start][..^Title.Length];
        var files = lines[(start + 1)..].TakeWhile(line => line.StartsWith(comment + "\t", StringComparison.Ordinal)).Count();
        return comment.Length > 0 && files > 0 && lines.Skip(start + 1 + files).All(string.IsNullOrWhiteSpace) ? (start, comment) : null;
    }
}
