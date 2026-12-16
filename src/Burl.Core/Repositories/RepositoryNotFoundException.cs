namespace Burl.Core.Repositories;

/// <summary>No repository is open under the requested id.</summary>
public sealed class RepositoryNotFoundException : Exception
{
    public RepositoryNotFoundException()
    {
    }

    public RepositoryNotFoundException(string message)
        : base(message)
    {
    }

    public RepositoryNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
