using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>Switches, creates, deletes and renames local branches.</summary>
public static partial class BranchService
{
    /// <summary>Switches the working tree to a local branch. Local changes stay; git refuses when they would be lost.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">Name of an existing local branch (without <c>refs/heads/</c>).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The branch does not exist or the name is not valid.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    public static Task SwitchAsync(RepositoryWriter writer, RepositoryContext repository, string branch, CancellationToken cancellationToken)
    {
        StagingService.EnsureWorkingTree(repository);
        RefName.ValidateBranch(branch);
        return RunAsync(writer, repository, async (session, token) =>
        {
            await EnsureBranchAsync(session, branch, token);
            await RefusableAsync(session, ["switch", "--quiet", "--no-guess", branch], token);
        }, cancellationToken);
    }

    /// <summary>Checks out a commit without a branch (detached HEAD).</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="commit">Full or abbreviated object id of a commit.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The id is not a commit id of this repository.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    public static Task DetachAsync(RepositoryWriter writer, RepositoryContext repository, string commit, CancellationToken cancellationToken)
    {
        StagingService.EnsureWorkingTree(repository);
        ArgumentNullException.ThrowIfNull(commit);
        if (!ObjectId().IsMatch(commit))
        {
            throw new ArgumentException($"'{commit}' is not a commit id.", nameof(commit));
        }

        return RunAsync(writer, repository, async (session, token) =>
        {
            var id = await ResolveCommitAsync(session, commit, token);
            await RefusableAsync(session, ["switch", "--quiet", "--detach", id], token);
        }, cancellationToken);
    }

    /// <summary>Creates a local branch at a start point and optionally switches to it.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="name">The new branch's name.</param>
    /// <param name="startPoint">A commit id, or a full ref name (<c>refs/heads/…</c>, <c>refs/remotes/…</c>, <c>refs/tags/…</c>).</param>
    /// <param name="switchTo">Switch the working tree to the new branch.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <remarks>A branch created from <c>refs/remotes/…</c> tracks it (pull and push go there); any other start point is not tracked.</remarks>
    /// <exception cref="ArgumentException">The name or the start point is not valid.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the branch exists or, when switching, because local changes would be overwritten; there is no new branch then.</exception>
    public static Task CreateAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string name,
        string startPoint,
        bool switchTo,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(startPoint);
        RefName.ValidateBranch(name);
        if (switchTo)
        {
            StagingService.EnsureWorkingTree(repository);
        }

        var tracking = startPoint.StartsWith("refs/remotes/", StringComparison.Ordinal) ? "--track" : "--no-track";
        string[] command = switchTo
            ? ["switch", "--quiet", tracking, "--create", name, startPoint]
            : ["branch", tracking, name, startPoint];
        if (!ObjectId().IsMatch(startPoint) && !FullRef().IsMatch(startPoint))
        {
            throw new ArgumentException($"'{startPoint}' is not a commit id or a full ref name.", nameof(startPoint));
        }

        return RunAsync(writer, repository, async (session, token) =>
        {
            await ResolveCommitAsync(session, startPoint, token);
            await RefusableAsync(session, command, token);
        }, cancellationToken);
    }

    /// <summary>Deletes a local branch. Without <paramref name="force"/> git refuses a branch whose commits are not merged.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="branch">Name of the local branch.</param>
    /// <param name="force">Delete it even when its commits are not merged (they stay reachable through the reflog for a while).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The branch does not exist or the name is not valid.</exception>
    /// <exception cref="BranchNotMergedException">The branch has commits that are not merged and <paramref name="force"/> is false.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because the branch is checked out.</exception>
    public static Task DeleteAsync(RepositoryWriter writer, RepositoryContext repository, string branch, bool force, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        RefName.ValidateBranch(branch);
        return RunAsync(writer, repository, async (session, token) =>
        {
            await EnsureBranchAsync(session, branch, token);
            string[] command = force ? ["branch", "--delete", "--force", branch] : ["branch", "--delete", branch];
            try
            {
                await RefusableAsync(session, command, token);
            }
            catch (GitRefusedException refused) when (refused.Output.Contains("is not fully merged", StringComparison.Ordinal))
            {
                throw new BranchNotMergedException(branch, refused.Output);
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
    /// <exception cref="GitRefusedException">git refused, for example because the new name exists.</exception>
    public static Task RenameAsync(RepositoryWriter writer, RepositoryContext repository, string branch, string newName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        RefName.ValidateBranch(branch);
        RefName.ValidateBranch(newName);
        return RunAsync(writer, repository, async (session, token) =>
        {
            await EnsureBranchAsync(session, branch, token);
            await RefusableAsync(session, ["branch", "--move", branch, newName], token);
        }, cancellationToken);
    }

    private static Task RunAsync(RepositoryWriter writer, RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.RunAsync(repository, write, cancellationToken);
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

    private static async Task EnsureBranchAsync(WriteSession session, string branch, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(
            ["rev-parse", "--verify", "--quiet", "refs/heads/" + branch],
            new HashSet<int> { 0, 1, 128 },
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ArgumentException($"There is no local branch '{branch}'.", nameof(branch));
        }
    }

    private static async Task<string> ResolveCommitAsync(WriteSession session, string revision, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(
            ["rev-parse", "--verify", "--quiet", revision + "^{commit}"],
            new HashSet<int> { 0, 1, 128 },
            cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ArgumentException($"'{revision}' is not a commit of this repository.", nameof(revision));
        }

        return System.Text.Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
    }

    [GeneratedRegex("^[0-9a-f]{4,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectId();

    [GeneratedRegex("^refs/(heads|remotes|tags)/[^-]", RegexOptions.CultureInvariant)]
    private static partial Regex FullRef();
}

/// <summary>The branch has commits that are merged neither into HEAD nor into its upstream.</summary>
public sealed class BranchNotMergedException(string branch, string output)
    : Exception($"The branch '{branch}' has commits that are not merged. Delete it anyway only if you no longer need them.")
{
    public string Branch => branch;

    public string Output => output;
}
