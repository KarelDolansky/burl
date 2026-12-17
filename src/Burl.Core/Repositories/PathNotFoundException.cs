namespace Burl.Core.Repositories;

/// <summary>A path from a request does not exist, or is not of the asked kind, at the requested commit.</summary>
public sealed class PathNotFoundException : Exception
{
    public PathNotFoundException()
    {
    }

    public PathNotFoundException(string message)
        : base(message)
    {
    }

    public PathNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
