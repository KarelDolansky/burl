namespace Burl.Host.Shell;

/// <summary>The UI cannot be shown on this machine (for example a missing system library).</summary>
public sealed class ShellUnavailableException : Exception
{
    public ShellUnavailableException()
    {
    }

    public ShellUnavailableException(string message)
        : base(message)
    {
    }

    public ShellUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
