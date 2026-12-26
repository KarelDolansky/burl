using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>A commit of the current branch that can be edited.</summary>
/// <param name="Id">Full object id.</param>
/// <param name="Message">Its whole message.</param>
/// <param name="AuthorName">Its author.</param>
/// <param name="AuthorDate">When it was written.</param>
public sealed record EditableCommit(string Id, string Message, string AuthorName, DateTimeOffset AuthorDate);

/// <summary>The end of the current branch, from HEAD back to the commit asked for.</summary>
/// <param name="Head">Full id of HEAD, to send back with the edit.</param>
/// <param name="Commits">The commits, newest first.</param>
public sealed record EditableHistory(string Head, IReadOnlyList<EditableCommit> Commits);

/// <summary>What happens to a commit when the history is edited.</summary>
public enum HistoryEditAction
{
    /// <summary>It stays, with a new message when the step has one.</summary>
    Keep,

    /// <summary>Its changes go into the commit before it, which keeps its message or gets the one its step has.</summary>
    Squash,

    /// <summary>It leaves the branch with its changes.</summary>
    Drop,
}

/// <param name="Commit">Full id of the commit.</param>
/// <param name="Action">What happens to it.</param>
/// <param name="Message">A new message for a kept commit; null to keep its own.</param>
public sealed record HistoryEditStep(string Commit, HistoryEditAction Action, string? Message);

/// <param name="Branch">The branch the user saw as the current one; null when none was checked out.</param>
/// <param name="Head">Full id of the commit the user saw as HEAD; it must still be.</param>
/// <param name="Steps">Every commit from some commit of the branch to HEAD, each once, in the new order, oldest first.</param>
/// <param name="EvenIfPublished">Edit commits although a remote branch contains them.</param>
public sealed record HistoryEdit(string? Branch, string Head, IReadOnlyList<HistoryEditStep> Steps, bool EvenIfPublished);

/// <summary>
/// Rewords, squashes, reorders and drops the last commits of the current branch with an interactive rebase whose list of
/// steps Burl writes. No editor opens: a new message is a commit without changes made by <c>git commit-tree</c>, in the
/// form of <c>git commit --fixup=amend:</c>, whose message git takes over with <c>fixup -C</c>.
/// </summary>
public static partial class HistoryEditService
{
    /// <summary>How far back commits can be edited.</summary>
    public const int MaxCommits = 200;

    private const int FieldsPerCommit = 5;

    /// <summary><c>fixup -C</c> came with git 2.32.</summary>
    private static readonly GitVersion MinimumForMessages = new(2, 32, 0);

    /// <summary>Reads the commits from HEAD back to a commit.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="from">Full id of the oldest commit to edit.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="from"/> is not a full commit id.</exception>
    /// <exception cref="HistoryNotEditableException">A merge is in the way, or the commit is not among the last commits of the branch.</exception>
    public static async Task<EditableHistory> ReadAsync(RepositoryContext repository, string from, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ThrowIfNotFullId(from, nameof(from));
        var result = await repository.Runner.RunAsync(repository.Request([.. LogCommand(MaxCommits)]), cancellationToken);
        var chain = Parse(result.StandardOutput.Span);
        var commits = new List<EditableCommit>();
        foreach (var (commit, parents) in chain)
        {
            if (parents.Count > 1)
            {
                throw new HistoryNotEditableException(commit.Id == from
                    ? "This is a merge commit: the history can be edited only after it."
                    : $"The merge commit {commit.Id[..7]} is after this commit: the history can be edited only after the last merge.");
            }

            commits.Add(commit);
            if (commit.Id == from)
            {
                return new EditableHistory(chain[0].Commit.Id, commits);
            }
        }

        throw new HistoryNotEditableException($"The commit is not among the last {MaxCommits} commits of the current branch.");
    }

    /// <summary>
    /// Edits the history. Commits before the first change keep their ids. A step that conflicts stops the rebase, which
    /// is continued, skipped or aborted like any other; the replaced commits stay in the reflog for a while.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="temp">Holds the list of steps while git starts.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="edit">The new history.</param>
    /// <param name="timeout">Time limit, the repository's hooks included.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The steps are not the last commits of the branch, keep none of them, or change nothing.</exception>
    /// <exception cref="BranchChangedException">Another branch is checked out now, or none.</exception>
    /// <exception cref="HeadMovedException">HEAD is another commit now.</exception>
    /// <exception cref="HistoryNotEditableException">One of the commits is a merge, or git is too old to change messages.</exception>
    /// <exception cref="EarlierCommitsMissingException">The edit replaces the oldest commit of a shallow clone.</exception>
    /// <exception cref="CommitPublishedException">A remote branch contains commits that change and <see cref="HistoryEdit.EvenIfPublished"/> is false.</exception>
    /// <exception cref="OperationInProgressException">A merge, rebase or another operation waits for the user.</exception>
    /// <exception cref="IdentityMissingException"><c>user.name</c> or <c>user.email</c> is not set.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because of local changes.</exception>
    public static Task<OperationOutcome> EditAsync(
        RepositoryWriter writer,
        SessionTempDirectory temp,
        RepositoryContext repository,
        HistoryEdit edit,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentNullException.ThrowIfNull(edit);
        StagingService.EnsureWorkingTree(repository);
        var steps = Validate(edit.Steps);
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (await StatusService.DetectOperationAsync(repository, token) is { } running)
                {
                    throw new OperationInProgressException(running, "history edit");
                }

                await ExpectedBranch.EnsureAsync(session, edit.Branch, token);
                var chain = await ReadChainAsync(session, edit.Head, steps, token);
                steps = WithoutUnchangedMessages(steps, chain);
                var unchanged = UnchangedCount(steps, chain);
                if (unchanged == steps.Count)
                {
                    throw new ArgumentException("The steps change nothing.");
                }

                var onto = unchanged > 0 ? steps[unchanged - 1].Commit : (chain[0].Parents is [var parent, ..] ? parent : null);
                if (onto is null)
                {
                    await EarlierCommits.EnsureAreHereAsync(session, chain[0].Commit.Id, EarlierCommits.CutOff, token);
                }

                if (!edit.EvenIfPublished)
                {
                    await PublishedCommits.EnsureNoneIsLostAsync(session, onto, token);
                }

                await FilesInTheWay.EnsureNoneForHistoryEditAsync(session, onto, edit.Head, isPull: false, token);
                var list = await TodoListAsync(session, steps.Skip(unchanged), token);
                using var scratch = temp.CreateScratch();
                var file = Path.Combine(scratch.Path, "steps");
                await File.WriteAllTextAsync(file, list, token);
                string[] command = ["rebase", "--interactive", "--no-autosquash", EmptyCommits(steps), onto ?? "--root"];
                var input = new WriteInput(null, timeout, OperationService.StopExitCodes, ConfigOverrides: [CopyInsteadOfEditing(file), .. OperationService.KeepMessage, .. OperationService.KeepCommentLines]);
                return await OperationService.RunStoppableAsync(session, repository, command, input, token);
            },
            cancellationToken);
    }

    /// <summary>
    /// git runs the sequence editor in its shell with its list of steps as the last argument; <c>cp</c> puts Burl's list
    /// in its place. Git for Windows has both the shell and <c>cp</c>.
    /// </summary>
    private static KeyValuePair<string, string> CopyInsteadOfEditing(string file) =>
        new("sequence.editor", $"cp '{file.Replace('\\', '/').Replace("'", @"'\''", StringComparison.Ordinal)}'");

    /// <summary>
    /// A commit whose changes the edited history has already leaves it, unless something is squashed or gets a new
    /// message: git would do that to the commit before the one that left, which can be one the edit does not even name.
    /// </summary>
    private static string EmptyCommits(IReadOnlyList<HistoryEditStep> steps) =>
        steps.Any(step => step.Action == HistoryEditAction.Squash || step.Message is not null) ? "--empty=keep" : "--empty=drop";

    private static List<HistoryEditStep> Validate(IReadOnlyList<HistoryEditStep> steps)
    {
        if (steps is null || steps.Count is 0 or > MaxCommits)
        {
            throw new ArgumentException($"The history edit needs 1 to {MaxCommits} steps.", nameof(steps));
        }

        foreach (var step in steps)
        {
            ThrowIfNotFullId(step.Commit, nameof(steps));
            if (step.Message is not null && step.Action != HistoryEditAction.Keep)
            {
                throw new ArgumentException("Only a kept commit can have a new message.", nameof(steps));
            }

            if (step.Message is not null && string.IsNullOrWhiteSpace(step.Message))
            {
                throw new ArgumentException("The commit message is empty.", nameof(steps));
            }
        }

        return steps.FirstOrDefault(step => step.Action != HistoryEditAction.Drop) switch
        {
            null => throw new ArgumentException("At least one commit must stay.", nameof(steps)),
            { Action: HistoryEditAction.Squash } => throw new ArgumentException("There is no commit before the first one to squash into.", nameof(steps)),
            _ => [.. steps],
        };
    }

    /// <summary>The commits of the steps as they are now, oldest first.</summary>
    private static async Task<IReadOnlyList<(EditableCommit Commit, IReadOnlyList<string> Parents)>> ReadChainAsync(
        WriteSession session,
        string head,
        List<HistoryEditStep> steps,
        CancellationToken cancellationToken)
    {
        await ExpectedHead.EnsureAsync(session, head, cancellationToken);
        var result = await session.ReadAsync(LogCommand(steps.Count), cancellationToken);
        var chain = Parse(result.StandardOutput.Span);
        if (chain.Any(entry => entry.Parents.Count > 1))
        {
            throw new HistoryNotEditableException("The history can be edited only after the last merge.");
        }

        if (chain.Count != steps.Count || !chain.Select(entry => entry.Commit.Id).ToHashSet(StringComparer.Ordinal).SetEquals(steps.Select(step => step.Commit)))
        {
            throw new ArgumentException("The steps are not the last commits of the current branch.", nameof(steps));
        }

        return [.. chain.AsEnumerable().Reverse()];
    }

    private static List<HistoryEditStep> WithoutUnchangedMessages(
        List<HistoryEditStep> steps,
        IReadOnlyList<(EditableCommit Commit, IReadOnlyList<string> Parents)> chain)
    {
        var messages = chain.ToDictionary(entry => entry.Commit.Id, entry => entry.Commit.Message, StringComparer.Ordinal);
        return
        [
            .. steps.Select(step => step.Message is { } message && Normalize(message) == Normalize(messages[step.Commit]) ? step with { Message = null } : step),
        ];
    }

    /// <summary>The number of commits at the start that stay as they are, so git need not write them again.</summary>
    private static int UnchangedCount(List<HistoryEditStep> steps, IReadOnlyList<(EditableCommit Commit, IReadOnlyList<string> Parents)> chain)
    {
        var count = 0;
        while (count < steps.Count
            && steps[count] is { Action: HistoryEditAction.Keep, Message: null } step
            && step.Commit == chain[count].Commit.Id
            && steps.Skip(count + 1).FirstOrDefault(next => next.Action != HistoryEditAction.Drop)?.Action != HistoryEditAction.Squash)
        {
            count++;
        }

        return count;
    }

    private static async Task<string> TodoListAsync(WriteSession session, IEnumerable<HistoryEditStep> steps, CancellationToken cancellationToken)
    {
        var list = new StringBuilder();
        string? message = null;
        foreach (var step in steps)
        {
            if (step.Action == HistoryEditAction.Keep)
            {
                AddMessage();
                message = step.Message is null ? null : await MessageCommitAsync(session, step.Commit, step.Message, cancellationToken);
            }

            var command = step.Action switch
            {
                HistoryEditAction.Keep => "pick",
                HistoryEditAction.Squash => "fixup",
                _ => "drop",
            };
            list.Append(CultureInfo.InvariantCulture, $"{command} {step.Commit}\n");
        }

        AddMessage();
        return list.ToString();

        // After the last commit squashed into it, so the new message replaces the message of them all.
        void AddMessage()
        {
            if (message is not null)
            {
                list.Append(CultureInfo.InvariantCulture, $"fixup -C {message}\n");
            }
        }
    }

    /// <summary>
    /// A commit without changes on top of <paramref name="commit"/> that only carries a message. No ref points to it. git
    /// takes the message without a subject that starts with <c>amend!</c>, so it has one besides the user's.
    /// </summary>
    private static async Task<string> MessageCommitAsync(WriteSession session, string commit, string message, CancellationToken cancellationToken)
    {
        var version = await session.ReadAsync(["version"], cancellationToken);
        if (GitVersion.TryParse(Encoding.UTF8.GetString(version.StandardOutput.Span), out var git) && git < MinimumForMessages)
        {
            throw new HistoryNotEditableException($"Changing messages needs git {MinimumForMessages.Major}.{MinimumForMessages.Minor} or newer.");
        }

        using var input = new MemoryStream(Encoding.UTF8.GetBytes($"amend! {commit}\n\n{Normalize(message)}\n"));
        var result = await session.RunAsync(["commit-tree", "-F", "-", "-p", commit, commit + "^{tree}"], new WriteInput(input, null), cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
    }

    private static string Normalize(string message) => message.ReplaceLineEndings("\n").Trim();

    private static string[] LogCommand(int count) =>
    [
        "log",
        "-z",
        "--first-parent",
        "--encoding=UTF-8",
        string.Create(CultureInfo.InvariantCulture, $"--max-count={count}"),
        "--format=%H%x00%P%x00%aN%x00%ad%x00%B",
        "HEAD",
        "--",
    ];

    private static List<(EditableCommit Commit, IReadOnlyList<string> Parents)> Parse(ReadOnlySpan<byte> output)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        if (fields.Length % FieldsPerCommit != 1 || fields[^1].Length > 0)
        {
            throw new GitOutputException("git log output does not have the expected fields.");
        }

        return
        [
            .. fields.SkipLast(1).Chunk(FieldsPerCommit).Select(commit => (
                new EditableCommit(commit[0], commit[4].TrimEnd('\n'), IdentityText.Parse(commit[2]), CommitDate.Parse(commit[3])),
                (IReadOnlyList<string>)commit[1].Split(' ', StringSplitOptions.RemoveEmptyEntries))),
        ];
    }

    private static void ThrowIfNotFullId(string commit, string parameter)
    {
        if (commit is null || !FullId().IsMatch(commit))
        {
            throw new ArgumentException($"'{commit}' is not a full commit id.", parameter);
        }
    }

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.CultureInvariant)]
    private static partial Regex FullId();
}

/// <summary>The commits cannot be edited; the message says why.</summary>
public sealed class HistoryNotEditableException(string reason) : Exception(reason);
