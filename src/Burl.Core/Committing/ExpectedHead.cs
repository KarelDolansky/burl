using System.Text;
using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>Writes that replace or drop commits run only while HEAD is still the commit the user saw.</summary>
internal static class ExpectedHead
{
    /// <param name="session">The write that is about to change the branch.</param>
    /// <param name="commit">Full id of the commit the user saw as HEAD.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="HeadMovedException">HEAD is another commit now, or there is none.</exception>
    public static async Task EnsureAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        if (!string.Equals(await session.ResolveAsync("HEAD^{commit}", cancellationToken), commit, StringComparison.Ordinal))
        {
            throw new HeadMovedException();
        }
    }
}

/// <summary>HEAD is no longer the commit the user saw.</summary>
public sealed class HeadMovedException()
    : Exception("The current branch has moved to another commit since. Look at it again first.");
