using Burl.Core.Git;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>The repository defines programs that git would run, and the user has not trusted it.</summary>
public sealed class WritesNotAllowedException(TrustAssessment assessment)
    : Exception("This repository defines programs that git runs (hooks, filters or drivers). Trust it to change it from Burl.")
{
    public TrustAssessment Assessment => assessment;
}

/// <summary>Another git process holds a lock file of the repository (for example <c>index.lock</c>).</summary>
public sealed class RepositoryLockedException(string message, GitCommandFailedException inner) : Exception(message, inner)
{
    /// <summary>git's message when it cannot create a lock file because one exists (stable in the C locale).</summary>
    internal static bool IsLockFailure(string standardError) =>
        standardError.Contains(".lock': File exists", StringComparison.Ordinal);
}
