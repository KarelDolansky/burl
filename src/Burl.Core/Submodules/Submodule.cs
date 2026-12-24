namespace Burl.Core.Submodules;

/// <summary>How a submodule's checkout relates to the commit the superproject records (the first column of <c>git submodule status</c>).</summary>
public enum SubmoduleCheckoutState
{
    /// <summary>Checked out at the recorded commit.</summary>
    UpToDate,

    /// <summary>Not initialised, so not checked out.</summary>
    NotInitialized,

    /// <summary>Checked out at another commit than the recorded one.</summary>
    CommitChanged,

    /// <summary>The submodule entry has merge conflicts.</summary>
    Conflict,

    /// <summary>git cannot tell: the submodule is not in <c>.gitmodules</c>, that file cannot be read, or the submodule's own repository is damaged.</summary>
    Unreadable,
}

/// <summary>A submodule of the repository, from <c>git submodule status</c>.</summary>
/// <param name="Path">Repository-relative path of the submodule.</param>
/// <param name="Commit">
/// Full id of the commit checked out in the submodule; the recorded commit when it is not initialised (and a zero id
/// for a conflict, which records no single commit). For an unreadable one the recorded commit too.
/// </param>
/// <param name="State">How the checkout relates to the recorded commit.</param>
/// <param name="Description">The checked-out commit described by the nearest ref (<c>v1.2-3-gabc1234</c>); <see langword="null"/> when not initialised.</param>
/// <param name="Problem">Why git cannot tell the state (its message) of an unreadable one.</param>
public sealed record Submodule(string Path, string Commit, SubmoduleCheckoutState State, string? Description, string? Problem = null);
