using Burl.Core.Git;

namespace Burl.Core.Repositories;

/// <summary>The path is not inside a git repository.</summary>
public sealed class NotARepositoryException : GitException
{
    public NotARepositoryException()
    {
    }

    public NotARepositoryException(string message)
        : base(message)
    {
    }

    public NotARepositoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
