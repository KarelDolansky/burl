using Burl.Core.Git;
using Burl.Core.Writing;

namespace Burl.Core.Remotes;

/// <summary>The remote asked for credentials that git could not get without a prompt, or refused them, or ssh does not know the server.</summary>
public sealed class RemoteAuthenticationFailedException(string output, GitCommandFailedException inner)
    : Exception(IsHostKeyFailure(output)
        ? "The host key of the server is not known on this computer, or it has changed. Connect to the server once with ssh in a terminal to check and accept the key."
        : "The remote did not accept the credentials. Set up a credential helper or an SSH agent for it; Burl never asks for passwords.", inner)
{
    private const string HostKeyMarker = "Host key verification failed";

    /// <summary>ssh ended before it sent any credentials, because it does not know the server.</summary>
    public bool IsHostKeyUnknown => IsHostKeyFailure(output);

    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;

    /// <summary>git's or ssh's messages for missing or refused credentials (stable in the C locale).</summary>
    internal static bool IsAuthenticationFailure(string standardError) =>
        Markers.Any(marker => standardError.Contains(marker, StringComparison.Ordinal));

    private static bool IsHostKeyFailure(string output) => output.Contains(HostKeyMarker, StringComparison.Ordinal);

    private static readonly string[] Markers =
    [
        "terminal prompts disabled",
        "could not read Username",
        "could not read Password",
        "Authentication failed",
        "Permission denied (publickey",
        HostKeyMarker,
    ];
}

/// <summary>
/// A refspec of the remote lets a fetch replace local branches, or delete them when it prunes, the current one included,
/// also when their commits are nowhere else. Nothing was fetched.
/// </summary>
public sealed class FetchOverwritesBranchesException(string remote, string refspec)
    : Exception($"A fetch from '{remote}' may replace or delete your local branches, also those with commits that are nowhere else, because git is set to 'remote.{remote}.fetch = {refspec}'. Nothing was fetched. Set it to '+refs/heads/*:refs/remotes/{remote}/*' to keep your branches apart from those of '{remote}'.");

/// <summary>
/// The remote has branches or tags whose names differ only in letter case, and the disk does not tell it apart. git has the
/// commits of all of them then, but cannot store where each of them is.
/// </summary>
/// <param name="names">The names.</param>
/// <param name="isPull">Something was going to be merged.</param>
/// <param name="refused">What git said.</param>
public sealed class RemoteNamesCollideException(IReadOnlyList<string> names, bool isPull, GitRefusedException refused)
    : Exception($"The remote has names that differ only in upper and lower case: {string.Join(", ", names.Select(name => $"'{name}'"))}. This disk does not tell it apart, so git cannot store where each of them is.{(isPull ? " Nothing was merged." : string.Empty)} Rename one of them on the remote.", refused)
{
    public IReadOnlyList<string> Names => names;

    /// <summary>git's explanation (its standard error).</summary>
    public string Output => refused.Output;
}

/// <summary>HEAD is detached or its branch has no commits yet, so there is no branch to pull into or push.</summary>
public sealed class NoCurrentBranchException()
    : Exception("Check out a branch with commits first.");

/// <summary>
/// The current branch has no upstream to pull from or push to, or its upstream has another name (pushing there could
/// replace an unrelated branch, as git's <c>push.default=simple</c> refuses too).
/// </summary>
public sealed class UpstreamMissingException(string branch, string? upstream)
    : Exception(upstream is null
        ? $"The branch '{branch}' has no upstream. Push it to a remote to give it one."
        : $"The branch '{branch}' tracks '{upstream}', which has another name. Choose the remote to push it to under its own name.")
{
    public string Branch => branch;

    /// <summary>The upstream with another name (<c>remote/branch</c>), or null when there is none.</summary>
    public string? Upstream => upstream;
}

/// <summary>The local branch and its upstream have both moved on: a pull that only fast-forwards cannot combine them.</summary>
public sealed class PullNotFastForwardException(string branch, string output, GitCommandFailedException inner)
    : Exception("Your branch and its upstream have both new commits. Merge or rebase to combine them.", inner)
{
    public string Branch => branch;

    public string Output => output;

    /// <summary>git's messages when a pull cannot fast-forward (stable in the C locale).</summary>
    internal static bool IsNotFastForward(string standardError) =>
        standardError.Contains("Not possible to fast-forward", StringComparison.Ordinal)
        || standardError.Contains("divergent branches", StringComparison.Ordinal);
}

/// <summary>Why the remote refused a pushed branch.</summary>
public enum PushRejection
{
    /// <summary>The remote branch has commits this repository has not fetched.</summary>
    FetchFirst,

    /// <summary>The remote branch has commits the local branch does not contain.</summary>
    NonFastForward,

    /// <summary>A push with lease found the remote branch somewhere else than this repository last saw it.</summary>
    StaleInfo,

    /// <summary>A push with lease found the remote branch at a commit that was fetched but never part of the local branch.</summary>
    NotIntegrated,

    /// <summary>The remote itself refused (for example a protected branch or a hook).</summary>
    RemoteRejected,

    /// <summary>Another reason git reported.</summary>
    Other,
}

/// <summary>The commits that only the remote branch has. A forced push takes them away from it.</summary>
/// <param name="Count">How many there are.</param>
/// <param name="Latest">The newest of them, newest first.</param>
/// <param name="IsWholeBranch">The local branch has no commit in common with the remote one.</param>
public sealed record ReplacedCommits(long Count, IReadOnlyList<ReplacedCommit> Latest, bool IsWholeBranch);

/// <summary>A commit that only the remote branch has.</summary>
public sealed record ReplacedCommit(string Id, string Author, string Subject);

/// <summary>The remote refused the push.</summary>
/// <param name="branch">The pushed branch.</param>
/// <param name="reason">Why.</param>
/// <param name="output">git's report.</param>
/// <param name="replaced">What forcing the push would delete, when that is known here.</param>
public sealed class PushRejectedException(string branch, PushRejection reason, string output, ReplacedCommits? replaced = null)
    : Exception(reason switch
    {
        PushRejection.FetchFirst => "The remote branch has commits that are not here yet. Pull first.",
        PushRejection.NonFastForward =>
            "The remote branch has commits that your branch does not have. Pull first, or force the push if you mean to replace them.",
        PushRejection.NotIntegrated => "The remote branch has commits that your branch never had. Pull first; Burl does not replace them.",
        PushRejection.StaleInfo => "The remote branch has moved since the last fetch. Fetch and check it before forcing the push again.",
        _ => "The remote refused the push.",
    })
{
    public string Branch => branch;

    public PushRejection Reason => reason;

    /// <summary>git's report of the refused branch and its standard error.</summary>
    public string Output => output;

    /// <summary>What forcing the push would delete from the remote; null when git cannot tell.</summary>
    public ReplacedCommits? Replaced => replaced;
}
