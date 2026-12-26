namespace Burl.Core.Writing;

/// <summary>What a merge does when the branch only has to move forward to the merged commit.</summary>
internal enum FastForward
{
    /// <summary>What <c>merge.ff</c> says.</summary>
    AsConfigured,

    /// <summary>It moves the branch, and makes a merge commit when that is not enough.</summary>
    Allowed,

    /// <summary>It always makes a merge commit.</summary>
    Never,

    /// <summary>It moves the branch and refuses anything else, before it changes files.</summary>
    Only,
}
