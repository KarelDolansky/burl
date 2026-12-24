namespace Burl.Core.Watching;

/// <summary>What changed in a repository since the last notification.</summary>
[Flags]
public enum RepositoryChanges
{
    None = 0,

    /// <summary>Working tree, index, ignore rules or an operation in progress: status and file contents.</summary>
    Status = 1,

    /// <summary>Branches, tags, remote-tracking branches or their configuration.</summary>
    Refs = 2,

    /// <summary>HEAD points to another branch or commit.</summary>
    Head = 4,

    All = Status | Refs | Head,

    /// <summary>
    /// The repository was opened again, because its config changed or another one took its place: its trust and
    /// everything read from it may differ.
    /// </summary>
    Reopened = 8,
}
