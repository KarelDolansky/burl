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
    /// <summary>Short name of the branch's upstream (<c>origin/main</c>); <see langword="null"/> when it has none (always for remote branches and tags).</summary>
    public string? Upstream { get; init; }

    /// <summary>The commit the ref points at, for listing the ref with its last change.</summary>
    public required RefTip Tip { get; init; }
}

/// <summary>The refs of a repository.</summary>
/// <param name="Refs">Local branches, then remote-tracking branches, then tags, each sorted by name.</param>
/// <param name="Unreadable">Refs left out because git cannot follow them to an object.</param>
public sealed record RefList(IReadOnlyList<GitRef> Refs, IReadOnlyList<UnreadableRef> Unreadable);

/// <summary>The commit a ref points at.</summary>
/// <param name="Subject">First line of the commit message.</param>
/// <param name="AuthorName">Name of the author.</param>
/// <param name="CommittedAt">Committer date.</param>
public sealed record RefTip(string Subject, string AuthorName, DateTimeOffset CommittedAt);

/// <summary>How a local branch relates to its upstream.</summary>
/// <param name="Branch">Full name of the branch.</param>
/// <param name="Upstream">Short name of the upstream, for example <c>origin/main</c>.</param>
/// <param name="Gone">The upstream is configured but no longer exists.</param>
/// <param name="Ahead">Commits on the branch that the upstream does not have.</param>
/// <param name="Behind">Commits on the upstream that the branch does not have.</param>
public sealed record UpstreamTracking(string Branch, string Upstream, bool Gone, int Ahead, int Behind);
