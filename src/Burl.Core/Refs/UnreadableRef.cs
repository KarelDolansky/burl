namespace Burl.Core.Refs;

public enum UnreadableRefReason
{
    /// <summary>The ref has no object id, for example an empty file after a power failure.</summary>
    Damaged,

    /// <summary>The name is not one git allows, for example a copy that a sync program made (<c>main (conflicted copy)</c>).</summary>
    InvalidName,

    /// <summary>The object it names, or the one its tag points at, is missing or damaged.</summary>
    MissingObject,
}

/// <summary>A ref that git cannot follow to an object.</summary>
/// <param name="FullName">Full ref name, for example <c>refs/heads/main</c>.</param>
/// <param name="Reason">What is wrong with it.</param>
public sealed record UnreadableRef(string FullName, UnreadableRefReason Reason);

/// <summary>Which refs of a repository git can follow to an object.</summary>
/// <param name="Readable">Full names of those it can.</param>
/// <param name="Unreadable">Those it cannot.</param>
public sealed record RefCheck(IReadOnlyList<string> Readable, IReadOnlyList<UnreadableRef> Unreadable);
