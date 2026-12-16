namespace Burl.Core.Content;

public enum FileSideKind
{
    WorkingTree,
    Index,
    Revision,
}

/// <summary>Where a file version comes from: the working tree, the index, or a revision.</summary>
public sealed record FileSide(FileSideKind Kind, string? Revision = null)
{
    public static FileSide WorkingTree { get; } = new(FileSideKind.WorkingTree);

    public static FileSide Index { get; } = new(FileSideKind.Index);

    /// <summary><c>worktree</c>, <c>index</c>, or a revision expression (<c>HEAD~2</c>, a branch, an object id).</summary>
    /// <exception cref="ArgumentException">The revision could be read as an option or would change the object name.</exception>
    public static FileSide Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return value switch
        {
            "worktree" => WorkingTree,
            "index" => Index,
            _ when value.StartsWith('-') || value.Contains(':', StringComparison.Ordinal) || value.Any(char.IsWhiteSpace) || value.Any(char.IsControl)
                => throw new ArgumentException($"'{value}' is not a valid revision.", nameof(value)),
            _ => new FileSide(FileSideKind.Revision, value),
        };
    }

    /// <summary>The object name of <paramref name="path"/> on this side, for <c>git cat-file</c>.</summary>
    public string ObjectName(string path) => Kind switch
    {
        FileSideKind.Index => ":" + path,
        FileSideKind.Revision => Revision + ":" + path,
        _ => throw new InvalidOperationException("The working tree has no object names."),
    };
}
