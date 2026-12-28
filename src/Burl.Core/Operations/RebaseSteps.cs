using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>The list of steps of an interactive rebase, which git keeps in its directory and offers for editing.</summary>
internal static class RebaseSteps
{
    /// <summary>
    /// A rebase that stops at a conflict writes the names of the files below a scissors line then, not among the lines of the
    /// message, and leaves the messages of the other commits as they are.
    /// </summary>
    public static readonly KeyValuePair<string, string> KeepCommentLines = new("commit.cleanup", "scissors");

    /// <summary><c>fixup -C</c> came with git 2.32.</summary>
    public static readonly GitVersion MinimumForMessages = new(2, 32, 0);

    private const string Directory = "rebase-merge";
    private const string Rest = "git-rebase-todo";
    private const long MaxBytes = 16 * 1024 * 1024;
    private const int LookedAtMoves = 100;

    /// <summary>Keeps every byte of a list: the commands in it can be in any encoding, and what Burl looks at is ASCII.</summary>
    private static readonly Encoding ListEncoding = Encoding.Latin1;

    /// <summary>
    /// git runs the sequence editor in its shell with its list of steps as the last argument; <c>cp</c> puts Burl's list
    /// in its place. Git for Windows has both the shell and <c>cp</c>.
    /// </summary>
    public static async Task<KeyValuePair<string, string>> WriteAsync(SessionTempDirectory.Scratch scratch, string list, CancellationToken cancellationToken)
    {
        var file = Path.Combine(scratch.Path, "steps");
        await File.WriteAllBytesAsync(file, ListEncoding.GetBytes(list), cancellationToken);
        return new("sequence.editor", "cp " + Quote(file));
    }

    /// <summary>
    /// Settings for a continue or skip that keep whole messages. git takes the message that it prepared, with the names of the
    /// conflicted files or the messages of squashed commits as comments, and with them go the lines of the message itself that
    /// look like comments. So the commit gets its own message in place of git's, and only messages with git's comments lose them.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="scratch">Holds the message until git ends.</param>
    /// <param name="stoppedAt">The commit that the rebase stopped at.</param>
    /// <param name="makesCommit">Something is staged. Without a commit to make, the message would go to the next one whose message git lets edit.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public static async Task<IReadOnlyList<KeyValuePair<string, string>>> KeepMessagesAsync(
        WriteSession session,
        SessionTempDirectory.Scratch scratch,
        string? stoppedAt,
        bool makesCommit,
        CancellationToken cancellationToken)
    {
        var file = Path.Combine(scratch.Path, "message");
        var message = makesCommit ? await OwnMessageAsync(session, stoppedAt, cancellationToken) : null;
        if (message is not null)
        {
            await File.WriteAllBytesAsync(file, message, cancellationToken);
        }
        else if (makesCommit)
        {
            await File.WriteAllBytesAsync(file + ".comments", [], cancellationToken);
        }

        var (own, comments, stripped) = (Quote(file), Quote(file + ".comments"), Quote(file + ".stripped"));
        var combined = await CombinedHeadingAsync(session, cancellationToken) is { } heading ? $"|{QuoteText(heading)}" : "";

        // git would cut a message at its own scissors. Without them git's help would stay in the messages, so git leaves it out.
        IReadOnlyList<KeyValuePair<string, string>> cleanup = (message is not null && HasScissors(message)) || await HasScissorsLaterAsync(session, cancellationToken)
            ? [new("commit.cleanup", "whitespace"), new("commit.status", "false")]
            : [KeepCommentLines];
        return
        [
            new("core.editor",
                $"strip() {{ git stripspace --strip-comments <\"$1\" >{stripped} && cat {stripped} >\"$1\"; }}; " +
                $"edit() {{ if test -f {own}; then cat {own} >\"$1\" && rm {own}; elif test -f {comments}; then rm {comments} && strip \"$1\"; " +
                $"else read -r first <\"$1\"; case $first in *' This is a combination of '[0-9]*' commits.'*{combined}) strip \"$1\";; esac; fi; }}; edit"),
            .. cleanup,
        ];
    }

    private static bool HasScissors(byte[] message) => OperationDetails.HasScissors(Encoding.UTF8.GetString(message));

    /// <summary>Whether git would cut the message of a commit that it lets edit later.</summary>
    private static async Task<bool> HasScissorsLaterAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var commits = (await ReadAsync(session, Rest, cancellationToken)).Where(step => step.EditsMessage).Select(step => step.Commit).OfType<string>().ToList();
        if (commits.Count == 0)
        {
            return false;
        }

        using var input = new MemoryStream(ListEncoding.GetBytes(string.Join('\n', commits)));
        try
        {
            var messages = await session.ReadAsync(["log", "--no-walk=unsorted", "--encoding=UTF-8", "--format=tformat:%B", "--stdin"], input, cancellationToken);
            return HasScissors(messages.StandardOutput.ToArray());
        }
        catch (GitCommandFailedException)
        {
            // git does not go on with a list that names something else than commits, and says what is wrong with it.
            return false;
        }
    }

    /// <summary>
    /// The first line of HEAD's message when git wrote it for squashed commits that more are to be added to. The git that
    /// started the rebase may write another language than the one that Burl runs, and may have counted the next commit already.
    /// </summary>
    private static async Task<string?> CombinedHeadingAsync(WriteSession session, CancellationToken cancellationToken)
    {
        if (await ReadFileAsync(session, "message-squash", cancellationToken) is not { } next)
        {
            return null;
        }

        var heading = FirstLineOf(await MessageOfAsync(session, "HEAD", cancellationToken));
        return heading.Any(char.IsAsciiDigit) && WithoutDigits(heading) == WithoutDigits(FirstLineOf(next)) ? heading : null;

        static string FirstLineOf(byte[] message) => Encoding.UTF8.GetString(message).Split('\n')[0].Trim();

        static string WithoutDigits(string line) => string.Concat(line.Where(character => !char.IsAsciiDigit(character)));
    }

    /// <returns><see langword="null"/> when git has to put the message together.</returns>
    private static async Task<byte[]?> OwnMessageAsync(WriteSession session, string? stoppedAt, CancellationToken cancellationToken)
    {
        var last = await LastDoneAsync(session, cancellationToken);
        if (stoppedAt is null || last?.Commit != stoppedAt)
        {
            return null;
        }

        if (last.Command == "edit" && await ReadFileAsync(session, "amend", cancellationToken) is not null)
        {
            // The commit is made already, and what is staged is added to it.
            return await MessageOfAsync(session, "HEAD", cancellationToken);
        }

        if (await ReadFileAsync(session, "signoff", cancellationToken) is not null)
        {
            return null;
        }

        return last switch
        {
            { IsPick: true } or { Command: "edit" or "merge" } => await MessageOfAsync(session, stoppedAt, cancellationToken),

            // The message of the commit that the others are squashed into, as long as git takes nothing from theirs.
            { Command: "fixup", Option: null } => await ReadFileAsync(session, "message-fixup", cancellationToken),
            _ => null,
        };
    }

    /// <summary>
    /// Call it before a rebase goes on although nothing is left of the commit it stopped at, because it is skipped or
    /// resolved so.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="scratch">Holds the list of steps.</param>
    /// <param name="stoppedAt">The commit that the rebase stopped at.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>For <see cref="TakeBackUnusedAsync"/>; <see langword="null"/> when there is nothing to take back.</returns>
    /// <exception cref="GitRefusedException">What follows was written elsewhere and has no meaning without the commit.</exception>
    public static async Task<Change?> PrepareForNothingLeftAsync(
        WriteSession session,
        SessionTempDirectory.Scratch scratch,
        string? stoppedAt,
        CancellationToken cancellationToken)
    {
        if (stoppedAt is null || await LastDoneAsync(session, cancellationToken) is not { } last || last.Commit != stoppedAt)
        {
            return null;
        }

        var rest = (await ReadAsync(session, Rest, cancellationToken)).ToList();
        var before = TextOf(rest);

        // At an "edit" without a conflict the commit is made already.
        var isMissing = last.IsPick || (last.Command == "edit" && await ReadFileAsync(session, "amend", cancellationToken) is null);
        if (isMissing && await KeepSquashesOffTheCommitBeforeAsync(session, rest, stoppedAt, cancellationToken))
        {
            await EditAsync(session, scratch, TextOf(rest), cancellationToken);
            return new Change(before, await ReadFileAsync(session, Rest, cancellationToken));
        }

        // Harmless when git then does nothing: the commit gets this message in any case.
        if (last is { Command: "fixup", Option: null } && await KeepMessageOfSquashedAsync(session, rest, cancellationToken))
        {
            await EditAsync(session, scratch, TextOf(rest), cancellationToken);
        }

        return null;
    }

    /// <summary>
    /// Gives git its list back when it refused to go on: the commit can still be made, and what follows is meant for it.
    /// </summary>
    public static async Task TakeBackUnusedAsync(WriteSession session, SessionTempDirectory.Scratch scratch, Change change)
    {
        if (change.After is not null && await ReadFileAsync(session, Rest, CancellationToken.None) is { } now && now.AsSpan().SequenceEqual(change.After))
        {
            await EditAsync(session, scratch, change.Before, CancellationToken.None);
        }
    }

    private static async Task EditAsync(WriteSession session, SessionTempDirectory.Scratch scratch, string list, CancellationToken cancellationToken) =>
        await session.RunAsync(["rebase", "--edit-todo"], new WriteInput(null, null, ConfigOverrides: [await WriteAsync(scratch, list, cancellationToken)]), cancellationToken);

    private static string TextOf(IEnumerable<Step> steps) => string.Concat(steps.Select(step => step.Line + "\n"));

    /// <summary>
    /// git squashes the commits meant for the missing one into the one before, and gives that its new message; that commit may
    /// not even be a part of the rebase. The first of them takes the place of the missing one instead.
    /// </summary>
    /// <returns>Whether the list changed.</returns>
    private static async Task<bool> KeepSquashesOffTheCommitBeforeAsync(WriteSession session, List<Step> rest, string missing, CancellationToken cancellationToken)
    {
        var followers = rest.TakeWhile(step => step.IsSquash || !step.MakesCommit).Where(step => step.IsSquash).ToList();
        if (followers.Count == 0 || followers.Exists(step => step.Commit is null) || await HasNewCommitAsync(session, cancellationToken))
        {
            return false;
        }

        foreach (var step in followers)
        {
            var place = rest.IndexOf(step);
            if (await HasChangesAsync(session, step.Commit!, cancellationToken))
            {
                rest[place] = step.Option is null
                    ? step with { Line = "pick " + step.Commit }
                    : throw new GitRefusedException(
                        $"Nothing was done: git would change the commit before {missing[..7]} with {step.Commit![..7]}, which was meant for {missing[..7]}. Keep something of {missing[..7]}, or edit the steps with 'git rebase --edit-todo'.");
                break;
            }

            rest[place] = step with { Line = "drop " + step.Commit };
        }

        return true;
    }

    /// <summary>
    /// When the last of several squashed commits is left out, git cleans up the message without an editor, so its lines that
    /// look like comments would be lost. One more step gives the commit its message.
    /// </summary>
    /// <returns>Whether the list changed.</returns>
    private static async Task<bool> KeepMessageOfSquashedAsync(WriteSession session, List<Step> rest, CancellationToken cancellationToken)
    {
        if (rest.FirstOrDefault(step => step.Command.Length > 0) is { IsSquash: true }
            || await ReadFileAsync(session, "message-fixup", cancellationToken) is not { } message
            || await session.ResolveAsync("HEAD", cancellationToken) is not { } squashed
            || (await MessageOfAsync(session, squashed, cancellationToken)).AsSpan().TrimEnd("\n"u8).SequenceEqual(message.AsSpan().TrimEnd("\n"u8))
            || await HasNewCommitAsync(session, cancellationToken)
            || !await CanChangeMessagesAsync(session, cancellationToken))
        {
            return false;
        }

        rest.Insert(0, Step.Parse("fixup -C " + await MessageCommitAsync(session, squashed, message, cancellationToken)));
        return true;
    }

    public static async Task<bool> CanChangeMessagesAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var version = await session.ReadAsync(["version"], cancellationToken);
        return !GitVersion.TryParse(Encoding.UTF8.GetString(version.StandardOutput.Span), out var git) || git >= MinimumForMessages;
    }

    /// <summary>
    /// A commit without changes on top of <paramref name="commit"/> that only carries a message, for <c>fixup -C</c>. No ref
    /// points to it. git takes the message without a subject that starts with <c>amend!</c>, so it has one besides the real one.
    /// </summary>
    public static async Task<string> MessageCommitAsync(WriteSession session, string commit, ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream([.. Encoding.ASCII.GetBytes($"amend! {commit}\n\n"), .. message.Span, (byte)'\n']);
        var result = await session.RunAsync(["commit-tree", "-F", "-", "-p", commit, commit + "^{tree}"], new WriteInput(input, null), cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
    }

    private static async Task<byte[]> MessageOfAsync(WriteSession session, string commit, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["log", "-1", "--encoding=UTF-8", "--format=tformat:%B", commit, "--"], cancellationToken)).StandardOutput.ToArray();

    /// <summary>
    /// Whether HEAD has left the commit where the rebase stopped: somebody committed the resolved conflict, and that commit is
    /// the one that the squashes are for.
    /// </summary>
    /// <returns><see langword="false"/> also when the repository keeps no log of HEAD.</returns>
    private static async Task<bool> HasNewCommitAsync(WriteSession session, CancellationToken cancellationToken)
    {
        try
        {
            var moves = await session.ReadAsync(
                ["log", "-z", "--walk-reflogs", $"--max-count={LookedAtMoves}", "--format=tformat:%H%x00%gs", "HEAD", "--"], cancellationToken);
            var byRebase = Encoding.UTF8.GetString(moves.StandardOutput.Span).Split('\0').Chunk(2)
                .FirstOrDefault(move => move is [_, var reason] && (reason.StartsWith("rebase", StringComparison.Ordinal) || reason.StartsWith("pull", StringComparison.Ordinal)));
            return byRebase is not null && byRebase[0] != await session.ResolveAsync("HEAD", cancellationToken);
        }
        catch (GitCommandFailedException)
        {
            return false;
        }
    }

    /// <summary>A file for a command that git runs in its shell.</summary>
    private static string Quote(string file) => QuoteText(file.Replace('\\', '/'));

    private static string QuoteText(string text) => $"'{text.Replace("'", @"'\''", StringComparison.Ordinal)}'";

    private static async Task<bool> HasChangesAsync(WriteSession session, string commit, CancellationToken cancellationToken) =>
        await session.ResolveAsync(commit + "^{tree}", cancellationToken) != await session.ResolveAsync(commit + "^^{tree}", cancellationToken);

    private static async Task<Step?> LastDoneAsync(WriteSession session, CancellationToken cancellationToken) =>
        (await ReadAsync(session, "done", cancellationToken)).LastOrDefault(step => step.Command.Length > 0);

    private static async Task<IReadOnlyList<Step>> ReadAsync(WriteSession session, string name, CancellationToken cancellationToken) =>
        await ReadFileAsync(session, name, cancellationToken) is { } content
            ? [.. ListEncoding.GetString(content).Split('\n').Where(line => line.Length > 0).Select(Step.Parse)]
            : [];

    /// <returns><see langword="null"/> when there is no such file.</returns>
    private static async Task<byte[]?> ReadFileAsync(WriteSession session, string name, CancellationToken cancellationToken)
    {
        var files = session.Repository.Files;
        var file = await files.ReadAsync(files.Combine(session.Repository.GitDirectory, Directory, name), MaxBytes, cancellationToken);
        return file is { Content: null, Exists: true } ? throw new GitOutputException($"The file {Directory}/{name} of the rebase is too large to read.") : file.Content;
    }

    /// <param name="Before">The list as git had it.</param>
    /// <param name="After">The file with the list that git has now.</param>
    internal sealed record Change(string Before, byte[]? After);

    /// <summary>One line of the list.</summary>
    /// <param name="Line">The line itself.</param>
    /// <param name="Command">Its command by the full name; empty for a comment.</param>
    /// <param name="Option"><c>-C</c> or <c>-c</c>: a fixup takes the message of the commit too, and a merge has no other.</param>
    /// <param name="Commit">Full id of the commit that a pick, reword, edit, fixup, squash or merge names; none in a line that git refuses.</param>
    private sealed record Step(string Line, string Command, string? Option, string? Commit)
    {
        public bool IsPick => Command is "pick" or "reword";

        public bool IsSquash => Command is "fixup" or "squash";

        /// <summary>Whether git opens the editor with the message of the commit.</summary>
        public bool EditsMessage => Command == "reword" || (Command == "merge" && Option == "-c");

        /// <summary>Whether what follows belongs to another commit than what comes before.</summary>
        public bool MakesCommit => Command is not ("" or "drop" or "exec" or "break" or "label" or "noop" or "update-ref");

        public static Step Parse(string line)
        {
            var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var command = words.FirstOrDefault() switch
            {
                "p" => "pick",
                "r" => "reword",
                "e" => "edit",
                "f" => "fixup",
                "s" => "squash",
                "d" => "drop",
                "x" => "exec",
                "b" => "break",
                "l" => "label",
                "m" => "merge",
                "u" => "update-ref",
                { } word when char.IsAsciiLetterLower(word[0]) => word,
                _ => "",
            };
            var option = command is "fixup" or "squash" or "merge" && words is [_, "-C" or "-c", ..] ? words[1] : null;
            var commit = command is "pick" or "reword" or "edit" or "fixup" or "squash" || (command == "merge" && option is not null)
                ? words.ElementAtOrDefault(option is null ? 1 : 2)
                : null;
            return new Step(line, command, option, commit is ['-', ..] ? null : commit);
        }
    }
}
