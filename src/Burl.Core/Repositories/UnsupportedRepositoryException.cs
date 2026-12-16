using Burl.Core.Git;

namespace Burl.Core.Repositories;

/// <summary>The repository needs a feature the installed git lacks to be read safely.</summary>
public sealed class UnsupportedRepositoryException : GitException
{
    public UnsupportedRepositoryException()
    {
    }

    public UnsupportedRepositoryException(string message)
        : base(message)
    {
    }

    public UnsupportedRepositoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
