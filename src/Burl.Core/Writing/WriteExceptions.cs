using Burl.Core.Git;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>The repository defines something that could make git run a program, and the user has not trusted it.</summary>
public sealed class WritesNotAllowedException(TrustAssessment assessment)
    : Exception("This repository has hooks or settings that can make git run programs. Trust it to change it from Burl.")
{
    public TrustAssessment Assessment => assessment;
}

/// <summary>Burl only reads repositories opened over SSH: it neither runs git writes nor changes files there.</summary>
public sealed class RemoteRepositoryReadOnlyException()
    : Exception("This repository was opened over SSH, which Burl only reads. Change it on the server, or open a local clone.")
{
    /// <exception cref="RemoteRepositoryReadOnlyException"><paramref name="repository"/> is remote.</exception>
    public static void ThrowIfRemote(Repositories.RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsRemote)
        {
            throw new RemoteRepositoryReadOnlyException();
        }
    }
}

/// <summary>A local program (external editor, file manager) cannot open the files of a repository opened over SSH.</summary>
public sealed class NotOnThisComputerException()
    : Exception("The files of this repository are on the server, not on this computer.")
{
    /// <exception cref="NotOnThisComputerException"><paramref name="repository"/> is remote.</exception>
    public static void ThrowIfRemote(Repositories.RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsRemote)
        {
            throw new NotOnThisComputerException();
        }
    }
}

/// <summary>Another git process holds a lock file of the repository (for example <c>index.lock</c> or <c>config.lock</c>).</summary>
public sealed class RepositoryLockedException(string message, GitCommandFailedException inner) : Exception(message, inner)
{
    /// <summary>git's messages when it cannot create a lock file because one exists (stable in the C locale).</summary>
    internal static bool IsLockFailure(string standardError) =>
        standardError.Contains(".lock': File exists", StringComparison.Ordinal)
        || (standardError.Contains("could not lock config file", StringComparison.Ordinal) && standardError.Contains("File exists", StringComparison.Ordinal));
}

/// <summary>git does not know who the author or committer is: <c>user.name</c> or <c>user.email</c> is not set.</summary>
public sealed class IdentityMissingException(GitCommandFailedException inner)
    : Exception("git does not know your name and e-mail. Set user.name and user.email in your git config, then try again.", inner)
{
    /// <summary>git's message when the identity is missing (stable in the C locale).</summary>
    internal static bool IsIdentityFailure(string standardError) =>
        standardError.Contains("identity unknown", StringComparison.Ordinal);
}

/// <summary>A repository cannot be created in the directory: it is not empty, already a repository, or in use.</summary>
public sealed class DirectoryNotUsableException(string message) : Exception(message);

/// <summary>git could not clone or create a repository and said why.</summary>
public sealed class RepositoryNotCreatedException(string output, GitCommandFailedException inner)
    : Exception("git could not create the repository.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}

/// <summary>git refused a write and said why (for example local changes that a switch would overwrite).</summary>
public sealed class GitRefusedException(string output, GitCommandFailedException inner)
    : Exception("git refused the change.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}

/// <summary>git made the change, but the repository's <c>post-checkout</c> hook failed; git ends with the hook's exit code as its own.</summary>
public class CheckoutHookFailedException(string output, Exception inner)
    : Exception("The change was made, but the post-checkout hook of the repository failed.", inner)
{
    /// <summary>What the hook wrote.</summary>
    public string Output => output;
}
