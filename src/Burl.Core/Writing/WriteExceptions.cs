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

/// <summary>git does not know who the author or committer is: <c>user.name</c> or <c>user.email</c> is not set.</summary>
public sealed class IdentityMissingException(GitCommandFailedException inner)
    : Exception("git does not know your name and e-mail. Set user.name and user.email in your git config, then commit again.", inner)
{
    /// <summary>git's message when the identity is missing (stable in the C locale).</summary>
    internal static bool IsIdentityFailure(string standardError) =>
        standardError.Contains("identity unknown", StringComparison.Ordinal);
}

/// <summary>git refused a write and said why (for example local changes that a switch would overwrite).</summary>
public sealed class GitRefusedException(string output, GitCommandFailedException inner)
    : Exception("git refused the change.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}
