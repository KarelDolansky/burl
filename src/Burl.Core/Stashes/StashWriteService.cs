using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Stashes;

/// <summary>An applied or popped stash.</summary>
/// <param name="Conflicts">The stash conflicted with the working tree; conflicted files are left to resolve, and a popped stash is kept.</param>
public sealed record StashApplyResult(bool Conflicts);

/// <summary>Saves local changes as a stash, applies or pops a stash, and drops one.</summary>
public static class StashWriteService
{
    private static readonly IReadOnlySet<int> RefusableExitCodes = new HashSet<int> { 0, 1 };
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>Saves the staged and unstaged changes (and untracked files when asked) and cleans the working tree.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="message">The stash message; null or blank for git's own (<c>WIP on &lt;branch&gt;: …</c>).</param>
    /// <param name="includeUntracked">Also stash untracked files (ignored files stay).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <returns>False when there was nothing to stash.</returns>
    /// <exception cref="GitRefusedException">git refused, for example before the first commit.</exception>
    public static Task<bool> PushAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? message,
        bool includeUntracked,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        return writer.RunAsync(repository, async (session, token) =>
        {
            var before = await StashTipAsync(session, token);
            List<string> command = ["stash", "push", "--quiet"];
            if (includeUntracked)
            {
                command.Add("--include-untracked");
            }

            if (text is not null)
            {
                command.AddRange(["--message", text]);
            }

            await RefusableAsync(session, command, token);
            return await StashTipAsync(session, token) != before;
        }, cancellationToken);
    }

    /// <summary>Applies a stash to the working tree, and drops it afterwards when <paramref name="pop"/> is set.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="commit">The stash's commit id (stash names shift when stashes are added or dropped).</param>
    /// <param name="pop">Drop the stash once it applied without conflicts.</param>
    /// <param name="restoreIndex">Stage again what was staged when the stash was made.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="StashNotFoundException">No stash has this commit.</exception>
    /// <exception cref="StashIndexConflictException">The staged part cannot be restored; applying without it may work.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    public static Task<StashApplyResult> ApplyAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string commit,
        bool pop,
        bool restoreIndex,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(repository, async (session, token) =>
        {
            var name = await ResolveAsync(session, commit, token);
            List<string> command = ["stash", pop ? "pop" : "apply", "--quiet"];
            if (restoreIndex)
            {
                command.Add("--index");
            }

            command.Add(name);
            GitResult result;
            try
            {
                result = await session.RunAsync(command, new WriteInput(null, null, RefusableExitCodes), token);
            }
            catch (GitCommandFailedException failed) when (StashIndexConflictException.IsIndexConflict(failed.StandardError))
            {
                throw new StashIndexConflictException(failed.StandardError.Trim(), failed);
            }
            catch (GitCommandFailedException failed)
            {
                throw new GitRefusedException(failed.StandardError.Trim(), failed);
            }

            if (result.ExitCode == 0)
            {
                return new StashApplyResult(Conflicts: false);
            }

            if (await HasUnmergedFilesAsync(session, token))
            {
                return new StashApplyResult(Conflicts: true);
            }

            var failure = new GitCommandFailedException(string.Join(' ', command), result.ExitCode, result.StandardError);
            throw new GitRefusedException(OutputOf(result), failure);
        }, cancellationToken);
    }

    /// <summary>Deletes a stash. Its commit stays in the object database until git prunes it.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="commit">The stash's commit id.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="StashNotFoundException">No stash has this commit.</exception>
    public static Task DropAsync(RepositoryWriter writer, RepositoryContext repository, string commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.RunAsync(repository, async (session, token) =>
        {
            var name = await ResolveAsync(session, commit, token);
            await RefusableAsync(session, ["stash", "drop", "--quiet", name], token);
        }, cancellationToken);
    }

    private static async Task<string> ResolveAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(commit);
        var result = await session.ReadAsync(["stash", "list", "-z", "--format=%H"], cancellationToken);
        var ids = Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var index = Array.IndexOf(ids, commit);
        return index < 0 ? throw new StashNotFoundException(commit) : $"stash@{{{index}}}";
    }

    private static async Task<string?> StashTipAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["rev-parse", "--verify", "--quiet", "refs/stash"], VerifyExitCodes, cancellationToken);
        return result.ExitCode == 0 ? Encoding.ASCII.GetString(result.StandardOutput.Span).Trim() : null;
    }

    private static async Task<bool> HasUnmergedFilesAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["ls-files", "--unmerged", "-z"], cancellationToken);
        return !result.StandardOutput.IsEmpty;
    }

    private static async Task RefusableAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        try
        {
            await session.RunAsync(command, cancellationToken);
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }
    }

    private static string OutputOf(GitResult result)
    {
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        var error = result.StandardError.Trim();
        return string.Join('\n', new[] { output, error }.Where(part => part.Length > 0));
    }
}

/// <summary>No stash has the given commit (it was dropped or popped in the meantime).</summary>
public sealed class StashNotFoundException(string commit)
    : Exception($"There is no stash {commit[..Math.Min(commit.Length, 12)]}. It may have been dropped or applied in the meantime.");

/// <summary>The staged part of a stash cannot be restored on top of the current index.</summary>
public sealed class StashIndexConflictException(string output, GitCommandFailedException inner)
    : Exception("The staged changes of the stash cannot be restored. Apply it without restoring them: all its changes stay unstaged.", inner)
{
    public string Output => output;

    /// <summary>git's message when <c>--index</c> cannot be applied (stable in the C locale).</summary>
    internal static bool IsIndexConflict(string output) =>
        output.Contains("Try without --index", StringComparison.Ordinal);
}
