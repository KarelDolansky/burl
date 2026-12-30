using System.Text;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Remotes;

/// <summary>What a remote had of a branch when this repository heard of it the last time.</summary>
public enum RemoteBranchState
{
    /// <summary>Nothing was fetched that would tell.</summary>
    Unknown,

    /// <summary>It has no branch of that name, so a push creates one.</summary>
    Missing,

    /// <summary>The local branch has all its commits and more.</summary>
    Behind,

    /// <summary>It is at the same commit.</summary>
    Same,

    /// <summary>It has commits that the local branch does not have, so git refuses the push.</summary>
    HasOthers,
}

/// <summary>What a push of the current branch to a remote would do. It only reads this repository and asks no server.</summary>
/// <param name="Branch">The branch; it has the same name on the remote.</param>
/// <param name="Commit">Full id of its last commit, which the push takes to be sure that nothing else is sent.</param>
/// <param name="Addresses">Where git pushes to: a remote can have several addresses, and others than for fetching. Without passwords and tokens.</param>
/// <param name="State">What the remote had.</param>
/// <param name="TrackingBranch">Short name of the branch that stands for the remote one here; null when the configuration has none.</param>
/// <param name="Commits">The commits that the remote branch, or a remote without that branch, did not have.</param>
/// <param name="SendsTags">git also sends the annotated tags of the commits (<c>push.followTags</c>).</param>
public sealed record PushPreview(
    string Branch,
    string Commit,
    IReadOnlyList<string> Addresses,
    RemoteBranchState State,
    string? TrackingBranch,
    CommitList Commits,
    bool SendsTags)
{
    private const string LocalBranches = "refs/heads/";
    private const string RemoteBranches = "refs/remotes/";
    private static readonly IReadOnlySet<int> AnswerExitCodes = new HashSet<int> { 0, 1 };

    /// <param name="repository">The repository.</param>
    /// <param name="branch">The branch the user saw as the current one.</param>
    /// <param name="remote">A configured remote.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The remote is not configured.</exception>
    /// <exception cref="BranchChangedException">Another branch is checked out.</exception>
    /// <exception cref="NoCurrentBranchException">The branch has no commits.</exception>
    public static async Task<PushPreview> ReadAsync(RepositoryContext repository, string branch, string remote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        RefName.ValidateBranch(branch);
        var config = await RepositoryConfig.ReadAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
        RemoteService.EnsureIsConfigured(config, remote);

        Task<GitResult> ReadAsync(IReadOnlyList<string> arguments) => repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        Task<GitResult> AskAsync(IReadOnlyList<string> arguments) =>
            repository.Runner.RunAsync(repository.Request(arguments) with { SuccessExitCodes = AnswerExitCodes }, cancellationToken);
        async Task<string?> ResolveAsync(string name) =>
            Encoding.ASCII.GetString((await AskAsync(["rev-parse", "--verify", "--quiet", name + "^{commit}"])).StandardOutput.Span).Trim() is { Length: > 0 } commit ? commit : null;

        var head = await AskAsync(["symbolic-ref", "--quiet", "HEAD"]);
        ExpectedBranch.Ensure(branch, HeadPosition.ShortName(Encoding.UTF8.GetString(head.StandardOutput.Span).Trim()));
        var source = LocalBranches + branch;
        var commit = await ResolveAsync(source) ?? throw new NoCurrentBranchException();

        var addresses = await ReadAsync(["remote", "get-url", "--push", "--all", remote]);
        var tracking = FetchTargets.TrackingRefOf(config, remote, source);
        IReadOnlyList<string> known;
        RemoteBranchState state;
        if (tracking is not null && await ResolveAsync(tracking) is { } there)
        {
            known = [tracking];
            state = there == commit ? RemoteBranchState.Same
                : (await AskAsync(["merge-base", "--is-ancestor", there, commit])).ExitCode == 0 ? RemoteBranchState.Behind
                : RemoteBranchState.HasOthers;
        }
        else
        {
            known = await FetchedAsync();
            state = tracking is null || known.Count == 0 ? RemoteBranchState.Unknown : RemoteBranchState.Missing;
        }

        return new PushPreview(
            branch,
            commit,
            [.. Encoding.UTF8.GetString(addresses.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(RemoteUrl.WithoutCredentials).Distinct(StringComparer.Ordinal)],
            state,
            tracking?.StartsWith(RemoteBranches, StringComparison.Ordinal) == true ? tracking[RemoteBranches.Length..] : null,
            await CommitList.ReadAsync(ReadAsync, [commit, "--not", .. known]),
            config.LastOrDefault(entry => entry.Key == "push.followtags") is { } tags && RepositoryConfig.IsTrue(tags.Value));

        async Task<IReadOnlyList<string>> FetchedAsync()
        {
            var fetched = new List<string>();
            foreach (var target in FetchTargets.TrackingOf(config, remote))
            {
                var star = target.IndexOf('*', StringComparison.Ordinal);
                if (star < 0)
                {
                    if (await ResolveAsync(target) is not null)
                    {
                        fetched.Add(target);
                    }
                }
                else if (!(await ReadAsync(["for-each-ref", "--count=1", "--format=%(refname)", target[..(target.LastIndexOf('/', star) + 1)]])).StandardOutput.IsEmpty)
                {
                    fetched.Add("--glob=" + target);
                }
            }

            return fetched;
        }
    }
}
