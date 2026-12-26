using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Stashes;

/// <summary>
/// Stashes that <c>git stash list</c> does not show although they are whole. The list is the reflog of <c>refs/stash</c>, which
/// git writes without waiting for the disk: after a power failure its end can be missing or full of zeros, and the next
/// stash gets lost at that place too. The ref still names the last stash, and each entry the one before it.
/// </summary>
internal static class UnlistedStashes
{
    private const string Ref = StashList.Ref;
    private const long MaxLogBytes = 16 * 1024 * 1024;
    private const int AddAttempts = 2;
    private const string NoWalk = "--no-walk=unsorted";

    private static readonly IReadOnlySet<int> ExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>The commit that is made for a moment gets no name of the user, who may have set none.</summary>
    private static readonly IReadOnlyList<KeyValuePair<string, string>> Identity = [new("user.name", "git"), new("user.email", "git@stash")];

    /// <returns>The ids that the ref and its reflog name, also those that are in the list.</returns>
    public static async Task<IReadOnlyList<string>> NamedAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var tip = repository.Runner.RunAsync(repository.Request("rev-parse", "--verify", "--quiet", Ref) with { SuccessExitCodes = ExitCodes }, cancellationToken);
        var log = repository.Files.ReadAsync(repository.Files.Combine(repository.CommonDirectory, "logs", "refs", "stash"), MaxLogBytes, cancellationToken);
        await Task.WhenAll(tip, log);
        IEnumerable<string> named = tip.Result.ExitCode == 0 ? [Encoding.ASCII.GetString(tip.Result.StandardOutput.Span).Trim()] : [];
        return [.. named.Concat(ReflogParser.IdsInFile(log.Result.Content)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Reads stashes that the list does not have.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="commits">Their ids; those that git deleted or cannot read are left out.</param>
    /// <param name="listed">The list. A copy of a stash in it is not missing.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<StashEntry>> ReadAsync(
        RepositoryContext repository,
        IReadOnlyList<string> commits,
        IReadOnlyList<StashEntry> listed,
        CancellationToken cancellationToken)
    {
        var existing = new List<string>(commits.Count);
        foreach (var commit in commits)
        {
            if (await repository.Objects.GetInfoAsync(commit, cancellationToken) is { Type: "commit" })
            {
                existing.Add(commit);
            }
        }

        if (existing.Count == 0)
        {
            return [];
        }

        var result = await repository.Runner.RunAsync(
            repository.Request(["log", NoWalk, "--min-parents=2", "--max-parents=3", "-z", "--format=" + StashParser.Format, .. existing, "--"]) with { SuccessExitCodes = ExitCodes },
            cancellationToken);
        IReadOnlyList<StashEntry> found = result.ExitCode == 0 ? StashParser.Parse(result.StandardOutput.Span) : [];
        return
        [
            .. (await WithoutCopiesAsync(repository, found, listed, cancellationToken))
                .Select(stash => stash with { Name = "not listed", Message = stash.Commit.Subject, IsListed = false }),
        ];
    }

    /// <summary>Leaves out those that have the same contents as another one: <see cref="AddToListAsync"/> can leave a copy.</summary>
    private static async Task<IReadOnlyList<StashEntry>> WithoutCopiesAsync(
        RepositoryContext repository,
        IReadOnlyList<StashEntry> found,
        IReadOnlyList<StashEntry> listed,
        CancellationToken cancellationToken)
    {
        if (found.Count == 0)
        {
            return found;
        }

        StashEntry[] all = [.. listed, .. found];
        var output = await repository.Runner.RunAsync(
            repository.Request(["log", NoWalk, "--format=%T %P", .. all.Select(stash => stash.Commit.Id), "--"]),
            cancellationToken);
        var contents = Encoding.ASCII.GetString(output.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return [.. all.Zip(contents).DistinctBy(stash => stash.Second).Select(stash => stash.First).Except(listed)];
    }

    /// <summary>
    /// Adds all of them again, the newest last. A push of git deletes the ref when it has no reflog, and with it the last
    /// thing that names a missing stash.
    /// </summary>
    /// <exception cref="GitRefusedException">git did not add one, for example because the ref is damaged.</exception>
    public static async Task AddAllToListAsync(WriteSession session, CancellationToken cancellationToken)
    {
        foreach (var stash in (await StashService.ListAsync(session.Repository, cancellationToken)).Where(stash => !stash.IsListed).Reverse())
        {
            await AddToListAsync(session, stash.Commit.Id);
        }
    }

    /// <summary>
    /// Adds a stash to the list again. git adds no entry for the stash that the ref names already, so a copy of it comes
    /// before it, which is deleted then. An entry that follows a damaged end of the reflog is not in the list, but it
    /// ends the damaged line, so the next one is.
    /// </summary>
    /// <exception cref="GitRefusedException">git did not add it, for example because the ref is damaged.</exception>
    public static async Task AddToListAsync(WriteSession session, string commit)
    {
        var message = await StashList.MessageOfAsync(session, commit);
        var copies = new List<string>();
        try
        {
            for (var attempt = 0; attempt < AddAttempts && !await IsListedAsync(commit); attempt++)
            {
                if (await session.ResolveAsync(Ref, CancellationToken.None) == commit)
                {
                    copies.Add(await CopyAsync(session, commit, message));
                    await StashList.StoreAsync(session, copies[^1], message);
                }

                await StashList.StoreAsync(session, commit, message);
            }

            foreach (var copy in copies)
            {
                if (await IsListedAsync(copy))
                {
                    await StashList.DropAsync(session, copy);
                }
            }
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }

        async Task<bool> IsListedAsync(string stash) => (await StashList.ReadAsync(session, CancellationToken.None)).Contains(stash);
    }

    private static async Task<string> CopyAsync(WriteSession session, string commit, string message)
    {
        var parents = await session.ReadAsync(["log", "-1", "--format=%P", commit, "--"], CancellationToken.None);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(message));
        var result = await session.RunAsync(
            [
                "commit-tree", "-F", "-",
                .. Encoding.ASCII.GetString(parents.StandardOutput.Span).Trim().Split(' ').SelectMany(parent => new[] { "-p", parent }),
                commit + "^{tree}",
            ],
            WriteInput.None with { StandardInput = input, ConfigOverrides = Identity },
            CancellationToken.None);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
    }
}
