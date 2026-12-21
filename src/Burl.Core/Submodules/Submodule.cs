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
}

/// <summary>A submodule of the repository, from <c>git submodule status</c>.</summary>
/// <param name="Path">Repository-relative path of the submodule.</param>
/// <param name="Commit">
/// Full id of the commit checked out in the submodule; the recorded commit when it is not initialised (and a zero id
/// for a conflict, which records no single commit).
/// </param>
/// <param name="State">How the checkout relates to the recorded commit.</param>
/// <param name="Description">The checked-out commit described by the nearest ref (<c>v1.2-3-gabc1234</c>); <see langword="null"/> when not initialised.</param>
public sealed record Submodule(string Path, string Commit, SubmoduleCheckoutState State, string? Description);
