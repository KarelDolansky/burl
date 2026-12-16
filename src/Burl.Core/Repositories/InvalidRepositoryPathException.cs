namespace Burl.Core.Repositories;

/// <summary>A path from a request is not a plain path inside the repository.</summary>
public sealed class InvalidRepositoryPathException : Exception
{
    public InvalidRepositoryPathException()
    {
    }

    public InvalidRepositoryPathException(string message)
        : base(message)
    {
    }

    public InvalidRepositoryPathException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
