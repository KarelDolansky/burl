using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>Switches, creates, deletes and renames local branches.</summary>
public static partial class BranchService
{
    private const string Heads = "refs/heads/";

    /// <summary>Switches the working tree to a local branch. Local changes stay; git refuses when they would be lost.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">Name of an existing local branch (without <c>refs/heads/</c>).</param>
    /// <param name="leftCommit">The commit of a <see cref="CommitsLeftBehindException"/> when the user agreed to leave it; null to leave none.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The branch does not exist or the name is not valid.</exception>
    /// <exception cref="RefFileSharedException">git takes the branch for another one, whose name differs only in letter case.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="CommitsLeftBehindException">No branch or tag would have the commits that were made without a branch.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    /// <exception cref="CheckoutHookFailedException">It switched, but the repository's hook failed.</exception>
    public static Task SwitchAsync(RepositoryWriter writer, RepositoryContext repository, string branch, string? leftCommit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        RefName.ValidateBranch(branch);
        return writer.RunAsync(repository, async (session, token) =>
        {
            var commit = await EnsureBranchAsync(session, branch, token);
            if (session.Head is { HasCommit: false } && (await UnreadableHead.FindAsync(session.Repository, token))?.Stored == branch)
            {
                // Its files are checked out already.
                await RefusableAsync(session, ["symbolic-ref", "HEAD", Heads + branch], token);
                return;
            }

            await FilesInTheWay.EnsureNoneForCheckoutAsync(session, commit, token);
            await EnsureNoneLeftBehindAsync(session, commit, leftCommit, token);
            await SwitchToAsync(session, branch, token);
        }, cancellationToken);
    }

    /// <summary>Checks out a commit without a branch (detached HEAD).</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="commit">Full or abbreviated object id of a commit.</param>
    /// <param name="leftCommit">The commit of a <see cref="CommitsLeftBehindException"/> when the user agreed to leave it; null to leave none.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The id is not a commit id of this repository.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="CommitsLeftBehindException">No branch or tag would have the commits that were made without a branch.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    /// <exception cref="CheckoutHookFailedException">It switched, but the repository's hook failed.</exception>
    public static Task DetachAsync(RepositoryWriter writer, RepositoryContext repository, string commit, string? leftCommit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        ArgumentNullException.ThrowIfNull(commit);
        if (!ObjectId().IsMatch(commit))
        {
            throw new ArgumentException($"'{commit}' is not a commit id.", nameof(commit));
        }

        return writer.RunAsync(repository, async (session, token) =>
        {
            var id = await ResolveCommitAsync(session, commit, token);
            await FilesInTheWay.EnsureNoneForCheckoutAsync(session, id, token);
            await EnsureNoneLeftBehindAsync(session, id, leftCommit, token);
            await CheckOutAsync(session, ["switch", "--quiet", "--detach", id], id, token);
        }, cancellationToken);
    }

    /// <summary>Creates a local branch at a start point and optionally switches to it.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The new branch's name.</param>
    /// <param name="startPoint">A commit id, or a full ref name (<c>refs/heads/…</c>, <c>refs/remotes/…</c>, <c>refs/tags/…</c>).</param>
    /// <param name="switchTo">Switch the working tree to the new branch.</param>
    /// <param name="leftCommit">The commit of a <see cref="CommitsLeftBehindException"/> when the user agreed to leave it; null to leave none.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <remarks>
    /// A branch created from <c>refs/remotes/…</c> tracks it (pull and push go there); any other start point is not tracked.
    /// When git cannot read the commit that is checked out, the branch tracks nothing, and a switch changes neither files nor
    /// the index.
    /// </remarks>
    /// <exception cref="ArgumentException">The name or the start point is not valid.</exception>
    /// <exception cref="RefNameCollidesException">git would mix up the new branch with another one.</exception>
    /// <exception cref="RefFileSharedException">git takes the start point for another ref, whose name differs only in letter case.</exception>
    /// <exception cref="FilesInTheWayException">Switching would overwrite files that git does not track; there is no new branch.</exception>
    /// <exception cref="CommitsLeftBehindException">After switching no branch or tag would have the commits that were made without a branch; there is no new branch.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the branch exists or, when switching, because local changes would be overwritten; there is no new branch then.</exception>
    /// <exception cref="CheckoutHookFailedException">It created the branch and switched to it, but the repository's hook failed.</exception>
    public static Task CreateAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string name,
        string startPoint,
        bool switchTo,
        string? leftCommit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(startPoint);
        RefName.ValidateBranch(name);
        if (switchTo)
        {
            StagingService.EnsureWorkingTree(repository);
        }

        var tracking = startPoint.StartsWith("refs/remotes/", StringComparison.Ordinal) ? "--track" : "--no-track";
        if (!ObjectId().IsMatch(startPoint) && !FullRef().IsMatch(startPoint))
        {
            throw new ArgumentException($"'{startPoint}' is not a commit id or a full ref name.", nameof(startPoint));
        }

        return switchTo ? writer.RunAsync(repository, CreateAsync, cancellationToken) : writer.RunOnRefsAsync(repository, CreateAsync, cancellationToken);

        async Task CreateAsync(WriteSession session, CancellationToken token)
        {
            await SharedRefFiles.EnsureNewIsApartAsync(session, Heads + name, renamed: null, token);
            if (startPoint.StartsWith("refs/", StringComparison.Ordinal))
            {
                await SharedRefFiles.EnsureIsOwnAsync(session, startPoint, token);
            }

            var commit = await ResolveCommitAsync(session, startPoint, token);
            if (switchTo && !await IsSwitchCheckedAsync(session, commit, leftCommit, token))
            {
                if (!await UnreadableHead.IsReadableAsync(session.Repository, commit, token))
                {
                    throw new GitRefusedException($"git cannot read all directories of the commit {commit[..12]} either.");
                }

                await RefusableAsync(session, ["update-ref", Heads + name, commit, string.Empty], token);
                await RefusableAsync(session, ["symbolic-ref", "HEAD", Heads + name], token);
                return;
            }

            if (switchTo && await HeadAsync(session, token) is null)
            {
                // Before the first commit HEAD may name this very branch, which would then exist without its files.
                await CheckOutAsync(session, ["switch", "--quiet", tracking, "--create", name, startPoint], Heads + name, token);
                return;
            }

            await RefusableAsync(session, ["branch", tracking, name, startPoint], token);
            if (switchTo)
            {
                await SwitchToNewAsync(session, name, token);
            }
        }
    }

    /// <summary>Checks that nothing gets lost when the files of a commit are checked out.</summary>
    /// <returns>
    /// False when git cannot read the commit that is checked out. It could then only refuse to switch, because it does not
    /// know which files have changes. When HEAD names the new branch instead, all files and the index stay as they are.
    /// </returns>
    /// <exception cref="OperationInProgressException">git cannot read the commit, and an operation goes on from it.</exception>
    private static async Task<bool> IsSwitchCheckedAsync(WriteSession session, string commit, string? leftCommit, CancellationToken cancellationToken)
    {
        try
        {
            if (await session.ResolveAsync("HEAD^{commit}", cancellationToken) is not null || await UnreadableHead.FindAsync(session.Repository, cancellationToken) is null)
            {
                await FilesInTheWay.EnsureNoneForCheckoutAsync(session, commit, cancellationToken);
                await EnsureNoneLeftBehindAsync(session, commit, leftCommit, cancellationToken);
                return true;
            }
        }
        catch (GitCommandFailedException)
        {
            if (await UnreadableHead.FindAsync(session.Repository, cancellationToken) is null)
            {
                throw;
            }
        }

        return await StatusService.DetectOperationAsync(session.Repository, cancellationToken) is { } running
            ? throw new OperationInProgressException(running, "branch")
            : false;
    }

    /// <summary>
    /// Switches to a branch that was just created, or deletes it. <c>switch --create</c> would write the files and the
    /// index first and only then find out that the branch cannot be created, and leave them so.
    /// </summary>
    private static async Task SwitchToNewAsync(WriteSession session, string name, CancellationToken cancellationToken)
    {
        try
        {
            await SwitchToAsync(session, name, cancellationToken);
        }
        catch (Exception exception) when (exception is not CheckoutHookFailedException)
        {
            // A hook that ran out of time has the branch checked out already.
            if (await HeadAsync(session, CancellationToken.None) != Heads + name)
            {
                await RefusableAsync(session, ["branch", "--delete", "--force", name], CancellationToken.None);
            }

            throw;
        }
    }

    /// <summary>
    /// Deletes a local branch. git refuses one whose commits are not merged, unless the user agreed to lose them: git deletes
    /// the branch's reflog too, so commits made after the question must not go with it.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="branch">Name of the local branch.</param>
    /// <param name="unmergedCommit">Full id of the last commit when the user agreed to delete the branch unmerged; null to delete only a merged one.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The branch does not exist or the name is not valid.</exception>
    /// <exception cref="RefFileSharedException">git takes the branch for another one, whose name differs only in letter case.</exception>
    /// <exception cref="BranchNotMergedException">The branch has commits that are not merged and <paramref name="unmergedCommit"/> is null.</exception>
    /// <exception cref="BranchMovedException">The branch is not at <paramref name="unmergedCommit"/> any more.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the branch is checked out.</exception>
    public static Task DeleteAsync(RepositoryWriter writer, RepositoryContext repository, string branch, string? unmergedCommit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(repository);
        RefName.ValidateBranch(branch);
        return writer.RunOnRefsAsync(repository, async (session, token) =>
        {
            var commit = await EnsureBranchAsync(session, branch, token);
            if (unmergedCommit is not null && commit != unmergedCommit)
            {
                throw new BranchMovedException(branch, "deleted");
            }

            await SharedRefFiles.EnsureNotCheckedOutOtherwiseAsync(session, Heads + branch, token);

            string[] command = unmergedCommit is null ? ["branch", "--delete", branch] : ["branch", "--delete", "--force", branch];
            try
            {
                await RefusableAsync(session, command, token);
            }
            catch (GitRefusedException refused) when (refused.Output.Contains("is not fully merged", StringComparison.Ordinal))
            {
                throw new BranchNotMergedException(branch, commit, refused.Output);
            }
        }, cancellationToken);
    }

    /// <summary>Renames a local branch; its upstream and reflog move with it.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="branch">Name of the local branch.</param>
    /// <param name="newName">The new name; git refuses when a branch has it.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The branch does not exist or a name is not valid.</exception>
    /// <exception cref="RefFileSharedException">git takes the branch for another one, whose name differs only in letter case.</exception>
    /// <exception cref="RefNameCollidesException">git would mix up the new name with another branch.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the new name exists.</exception>
    public static Task RenameAsync(RepositoryWriter writer, RepositoryContext repository, string branch, string newName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(repository);
        RefName.ValidateBranch(branch);
        RefName.ValidateBranch(newName);
        return writer.RunOnRefsAsync(repository, async (session, token) =>
        {
            await EnsureBranchAsync(session, branch, token);
            await SharedRefFiles.EnsureNotCheckedOutOtherwiseAsync(session, Heads + branch, token);
            await SharedRefFiles.EnsureNewIsApartAsync(session, Heads + newName, renamed: Heads + branch, token);

            // Where file names ignore case, git takes the branch itself for one that has the new name already.
            var changesCase = string.Equals(branch, newName, StringComparison.OrdinalIgnoreCase) && !await SharedRefFiles.IsListedAsync(session, Heads + newName, token);
            await RefusableAsync(session, changesCase ? ["branch", "--move", "--force", branch, newName] : ["branch", "--move", branch, newName], token);
        }, cancellationToken);
    }

    /// <summary>
    /// git says so only after the switch. A stash made on such a commit does not keep it: it goes when the stash is applied.
    /// While an operation waits for the user git refuses to switch at all, except during a bisect.
    /// </summary>
    /// <exception cref="CommitsLeftBehindException">Neither <paramref name="target"/> nor a branch or tag has the commit of a HEAD without a branch.</exception>
    private static async Task EnsureNoneLeftBehindAsync(WriteSession session, string target, string? agreed, CancellationToken cancellationToken)
    {
        if (await HeadAsync(session, cancellationToken) is not { } head
            || head.StartsWith(Heads, StringComparison.Ordinal)
            || head == agreed
            || await StatusService.DetectOperationAsync(session.Repository, cancellationToken) is not (null or OperationInProgress.Bisect))
        {
            return;
        }

        int? count = null;
        try
        {
            var result = await UnreadableRefService.SkipUnreadableAsync(
                session.Repository,
                ["rev-list", "--count", head, "^" + target, "--not", "--exclude=refs/stash", UnreadableRefService.EveryRef],
                command => session.ReadAsync(command, cancellationToken),
                cancellationToken);
            count = int.Parse(Encoding.ASCII.GetString(result.StandardOutput.Span), CultureInfo.InvariantCulture);
        }
        catch (GitCommandFailedException)
        {
            // Nobody knows then, so the user is asked.
        }

        if (count != 0)
        {
            throw new CommitsLeftBehindException(head, count);
        }
    }

    private static Task SwitchToAsync(WriteSession session, string branch, CancellationToken cancellationToken) =>
        CheckOutAsync(session, ["switch", "--quiet", "--no-guess", branch], Heads + branch, cancellationToken);

    /// <summary>
    /// Runs a <c>switch</c>. It ends with the exit code of the <c>post-checkout</c> hook, which runs after the switch, so
    /// HEAD tells a failed hook from a refusal.
    /// </summary>
    private static async Task CheckOutAsync(WriteSession session, IReadOnlyList<string> command, string target, CancellationToken cancellationToken)
    {
        var before = await HeadAsync(session, cancellationToken);
        try
        {
            await RefusableAsync(session, command, cancellationToken);
        }
        catch (GitRefusedException refused)
        {
            if (before != target && await HeadAsync(session, cancellationToken) == target)
            {
                throw new CheckoutHookFailedException(refused.Output, refused);
            }

            throw;
        }
    }

    /// <summary>The full name of the checked-out branch, or the commit id without one; <see langword="null"/> before the first commit.</summary>
    private static async Task<string?> HeadAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var commit = await session.ResolveAsync("HEAD^{commit}", cancellationToken);
        if (commit is null)
        {
            return null;
        }

        var result = await session.ReadAsync(["rev-parse", "--symbolic-full-name", "HEAD"], cancellationToken);
        var name = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return name.StartsWith(Heads, StringComparison.Ordinal) ? name : commit;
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

    /// <returns>The id of the branch's last commit.</returns>
    private static async Task<string> EnsureBranchAsync(WriteSession session, string branch, CancellationToken cancellationToken)
    {
        await SharedRefFiles.EnsureIsOwnAsync(session, Heads + branch, cancellationToken);
        return await session.ResolveAsync(Heads + branch, cancellationToken)
            ?? throw new ArgumentException($"There is no local branch '{branch}'.", nameof(branch));
    }

    private static async Task<string> ResolveCommitAsync(WriteSession session, string revision, CancellationToken cancellationToken) =>
        await session.ResolveAsync(revision + "^{commit}", cancellationToken)
            ?? throw new ArgumentException($"'{revision}' is not a commit of this repository.", nameof(revision));

    [GeneratedRegex("^[0-9a-f]{4,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectId();

    [GeneratedRegex("^refs/(heads|remotes|tags)/[^-]", RegexOptions.CultureInvariant)]
    private static partial Regex FullRef();
}

/// <summary>A switch would leave commits that were made without a branch. Only the reflog of HEAD would name them.</summary>
public sealed class CommitsLeftBehindException(string commit, int? count)
    : Exception("The checked-out commits are on no branch or tag, so after the switch no list would show them. Create a branch for them first.")
{
    /// <summary>Full id of the last of them.</summary>
    public string Commit => commit;

    /// <summary>How many there are; <see langword="null"/> when git could not tell.</summary>
    public int? Count => count;
}

/// <summary>The branch has commits that are merged neither into HEAD nor into its upstream.</summary>
public sealed class BranchNotMergedException(string branch, string commit, string output)
    : Exception($"The branch '{branch}' has commits that are not merged. Delete it anyway only if you no longer need them.")
{
    public string Branch => branch;

    /// <summary>Full id of the branch's last commit.</summary>
    public string Commit => commit;

    public string Output => output;
}

/// <summary>The branch got or lost commits after the user agreed to delete or push it.</summary>
/// <param name="branch">The branch.</param>
/// <param name="notDone">What was not done to it.</param>
public sealed class BranchMovedException(string branch, string notDone)
    : Exception($"The branch '{branch}' has moved to another commit since, so it was not {notDone}. Look at it again first.")
{
    public string Branch => branch;
}
