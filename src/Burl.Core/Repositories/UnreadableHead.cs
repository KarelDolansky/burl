using System.Text;
using Burl.Core.Git;
using Burl.Core.Refs;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds out whether git can read the commit that is checked out. After a power failure the branch can name none or be gone,
/// and git then takes it for a branch without commits and all files for new ones; or the commit can be damaged, and git
/// only fails.
/// </summary>
internal static class UnreadableHead
{
    private const string Heads = "refs/heads/";
    private const string Reference = "ref: ";

    /// <summary>What the file HEAD names when the refs are not in files.</summary>
    private const string NoBranch = "refs/heads/.invalid";

    private const int MaxFileBytes = 4096;

    private static readonly IReadOnlySet<int> ExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>Takes a few commands, so it is for a repository in which something else was wrong already.</summary>
    /// <returns><see langword="null"/> when git can read the commit and its directories, or when there is none yet.</returns>
    /// <exception cref="ConfigDamagedException">git does not know the format of the repository any more.</exception>
    /// <exception cref="RefsDamagedException">The branch got lost with all the others.</exception>
    public static async Task<HeadUnreadableException?> FindAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        DamagedConfigFile.EnsureNone(repository);
        DamagedRefFiles.EnsureNone(repository);
        var branch = await ReadAsync(repository, ["symbolic-ref", "--quiet", "HEAD"], cancellationToken) ?? await ReadFileAsync(repository, cancellationToken);
        var isReadable = await ReadAsync(repository, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken) is { Length: > 0 } commit
            ? await IsReadableAsync(repository, commit, cancellationToken)
            : branch is null || !(await HadCommitsAsync(repository, branch, cancellationToken) || await IsDamagedAsync(repository, branch, cancellationToken));
        return isReadable ? null : new HeadUnreadableException(branch is not null && branch.StartsWith(Heads, StringComparison.Ordinal) ? branch[Heads.Length..] : null);
    }

    /// <summary>Whether a branch without a commit had some. git deletes the reflog of a branch with the branch, so one that is left tells.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="branch">The full name.</param>
    /// <param name="cancellationToken">Cancels the command.</param>
    public static async Task<bool> HadCommitsAsync(RepositoryContext repository, string branch, CancellationToken cancellationToken) =>
        await ReadAsync(repository, ["reflog", "exists", branch], cancellationToken) is not null;

    private static async Task<bool> IsDamagedAsync(RepositoryContext repository, string branch, CancellationToken cancellationToken) =>
        (await UnreadableRefService.CheckAsync(repository, cancellationToken)).Unreadable.Any(unreadable => unreadable.FullName == branch);

    /// <summary>Whether git can read a commit and all its directories, which a partial clone may not have.</summary>
    public static async Task<bool> IsReadableAsync(RepositoryContext repository, string commit, CancellationToken cancellationToken) =>
        await ReadAsync(
            repository,
            repository.IsPartialClone ? ["log", "-1", "--format=%H", commit, "--"] : ["ls-tree", "-r", "-d", "--name-only", commit],
            cancellationToken) is not null;

    /// <summary>What the file HEAD says: git names no branch whose own file is damaged.</summary>
    private static async Task<string?> ReadFileAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var file = await repository.Files.ReadAsync(repository.Files.Combine(repository.GitDirectory, "HEAD"), MaxFileBytes, cancellationToken);
        var content = Encoding.UTF8.GetString(file.Content ?? []);
        return content.StartsWith(Reference, StringComparison.Ordinal) && content[Reference.Length..].Trim() is var branch and not NoBranch ? branch : null;
    }

    private static async Task<string?> ReadAsync(RepositoryContext repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(repository.Request(arguments) with { SuccessExitCodes = ExitCodes }, cancellationToken);
        return result.ExitCode == 0 ? Encoding.UTF8.GetString(result.StandardOutput.Span).Trim() : null;
    }
}

/// <summary>git cannot read the commit that is checked out, so it cannot tell what changed since.</summary>
/// <param name="branch">The current branch; <see langword="null"/> when HEAD is detached.</param>
public sealed class HeadUnreadableException(string? branch)
    : Exception($"git cannot read the last commit of {(branch is null ? "the detached HEAD" : $"the branch '{branch}'")}, as after a power failure, so it cannot tell what changed. Your files are as they were. To go on, create a branch from an earlier commit and switch to it: that changes no files, and what is staged stays staged.")
{
    public string? Branch => branch;
}
