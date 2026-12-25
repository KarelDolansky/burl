using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// Checks before an operation that makes commits that git knows who the committer is. Without it git finds out only when
/// it writes the first commit and leaves the operation half done.
/// </summary>
internal static class CommitterIdentity
{
    /// <exception cref="IdentityMissingException"><c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static async Task EnsureKnownAsync(WriteSession session, CancellationToken cancellationToken)
    {
        try
        {
            await session.ReadAsync(["var", "GIT_COMMITTER_IDENT"], cancellationToken);
        }
        catch (GitCommandFailedException failed) when (IdentityMissingException.IsIdentityFailure(failed.StandardError))
        {
            throw new IdentityMissingException(failed);
        }
    }
}
