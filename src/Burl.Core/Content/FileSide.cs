namespace Burl.Core.Content;

public enum FileSideKind
{
    WorkingTree,
    Index,
    Revision,

    /// <summary>The common ancestor of a conflicted path, as git keeps it in the index (stage 1).</summary>
    ConflictBase,

    /// <summary>HEAD's version of a conflicted path (stage 2).</summary>
    ConflictHead,

    /// <summary>The incoming version of a conflicted path (stage 3).</summary>
    ConflictIncoming,
}

/// <summary>Where a file version comes from: the working tree, the index, a side of a conflict, or a revision.</summary>
public sealed record FileSide(FileSideKind Kind, string? Revision = null)
{
    public static FileSide WorkingTree { get; } = new(FileSideKind.WorkingTree);

    public static FileSide Index { get; } = new(FileSideKind.Index);

    public static FileSide ConflictBase { get; } = new(FileSideKind.ConflictBase);

    public static FileSide ConflictHead { get; } = new(FileSideKind.ConflictHead);

    public static FileSide ConflictIncoming { get; } = new(FileSideKind.ConflictIncoming);

    /// <summary><c>worktree</c>, <c>index</c>, <c>conflict:base</c>, <c>conflict:head</c>, <c>conflict:incoming</c>, or a revision expression (<c>HEAD~2</c>, a branch, an object id).</summary>
    /// <exception cref="ArgumentException">The revision could be read as an option or would change the object name.</exception>
    public static FileSide Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value switch
        {
            "worktree" => WorkingTree,
            "index" => Index,
            "conflict:base" => ConflictBase,
            "conflict:head" => ConflictHead,
            "conflict:incoming" => ConflictIncoming,
            _ when value.StartsWith('-') || value.Contains(':', StringComparison.Ordinal) || value.Any(char.IsWhiteSpace) || value.Any(char.IsControl)
                => throw new ArgumentException($"'{value}' is not a valid revision.", nameof(value)),
            _ => new FileSide(FileSideKind.Revision, value),
        };
    }

    /// <summary>The object name of <paramref name="path"/> on this side, for <c>git cat-file</c>.</summary>
    public string ObjectName(string path) => Kind switch
    {
        FileSideKind.Index => ":" + path,
        FileSideKind.ConflictBase => ":1:" + path,
        FileSideKind.ConflictHead => ":2:" + path,
        FileSideKind.ConflictIncoming => ":3:" + path,
        FileSideKind.Revision => Revision + ":" + path,
        _ => throw new InvalidOperationException("The working tree has no object names."),
    };
}
