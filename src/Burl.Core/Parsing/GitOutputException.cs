using Burl.Core.Git;

namespace Burl.Core.Parsing;

/// <summary>git printed output in a shape the parser does not know (an unexpected git version or a bug).</summary>
public sealed class GitOutputException : GitException
{
    public GitOutputException()
    {
    }

    public GitOutputException(string message)
        : base(message)
    {
    }

    public GitOutputException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
