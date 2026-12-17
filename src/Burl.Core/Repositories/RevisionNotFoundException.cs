namespace Burl.Core.Repositories;

/// <summary>A revision from a request does not name a commit in the repository.</summary>
public sealed class RevisionNotFoundException : Exception
{
    public RevisionNotFoundException()
    {
    }

    public RevisionNotFoundException(string message)
        : base(message)
    {
    }

    public RevisionNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
