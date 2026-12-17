namespace Burl.Core.Refs;

public enum RefKind
{
    Branch,
    RemoteBranch,
    Tag,
}

/// <summary>A branch, remote-tracking branch or tag that points at a commit.</summary>
/// <param name="Kind">Namespace of the ref.</param>
/// <param name="Name">Name without its namespace: <c>main</c>, <c>origin/main</c>, <c>v1.0</c>.</param>
/// <param name="FullName">Full ref name, for example <c>refs/heads/main</c>.</param>
/// <param name="Commit">Full id of the commit the ref points at; an annotated tag is peeled.</param>
/// <param name="IsHead">The branch is checked out.</param>
public sealed record GitRef(RefKind Kind, string Name, string FullName, string Commit, bool IsHead)
{
    /// <summary>The branch's upstream; <see langword="null"/> when it has none (always for remote branches and tags).</summary>
    public UpstreamTracking? Upstream { get; init; }
}

/// <summary>How a local branch relates to its upstream.</summary>
/// <param name="Name">Short name of the upstream, for example <c>origin/main</c>.</param>
/// <param name="Gone">The upstream is configured but no longer exists.</param>
/// <param name="Ahead">Commits on the branch that the upstream does not have.</param>
/// <param name="Behind">Commits on the upstream that the branch does not have.</param>
public sealed record UpstreamTracking(string Name, bool Gone, int Ahead, int Behind);
