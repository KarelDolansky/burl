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
public sealed record GitRef(RefKind Kind, string Name, string FullName, string Commit, bool IsHead);
