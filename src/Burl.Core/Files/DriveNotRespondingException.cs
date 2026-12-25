namespace Burl.Core.Files;

/// <summary>
/// The drive of a path does not answer, such as a network drive without a connection. Later it may: nothing is known
/// about the path.
/// </summary>
public sealed class DriveNotRespondingException : IOException
{
    public DriveNotRespondingException()
    {
    }

    public DriveNotRespondingException(string message)
        : base(message)
    {
    }

    public DriveNotRespondingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static DriveNotRespondingException For(string path, Exception innerException) =>
        new($"The drive of '{path}' does not answer. It may be a network drive without a connection, or a drive that is still starting.", innerException);
}
