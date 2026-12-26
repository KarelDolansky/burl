namespace Burl.Core.Git;

/// <summary>Base of all failures of a git invocation. The message names the command; the UI shows it with stderr.</summary>
public class GitException : Exception
{
    public GitException()
    {
    }

    public GitException(string message)
        : base(message)
    {
    }

    public GitException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The command is not on the read-only allowlist. Thrown before any process starts.</summary>
public sealed class GitCommandNotAllowedException : GitException
{
    public GitCommandNotAllowedException()
    {
    }

    public GitCommandNotAllowedException(string message)
        : base(message)
    {
    }

    public GitCommandNotAllowedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>git exited with an exit code the request does not accept.</summary>
public sealed class GitCommandFailedException : GitException
{
    public GitCommandFailedException()
    {
    }

    public GitCommandFailedException(string message)
        : base(message)
    {
    }

    public GitCommandFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public GitCommandFailedException(string command, int exitCode, string standardError)
        : base($"{command} failed with exit code {exitCode}: {standardError.Trim()}")
    {
        Command = command;
        ExitCode = exitCode;
        StandardError = standardError;
    }

    public string Command { get; } = string.Empty;

    public int ExitCode { get; }

    public string StandardError { get; } = string.Empty;

    /// <summary>
    /// The signal that ended git, or a hook whose exit code git took over. Linux reports it as the exit code 128 and the
    /// signal; git's own codes end at 129. <see langword="null"/> for none, and always on Windows, which has no such code.
    /// </summary>
    public int? Signal => !OperatingSystem.IsWindows() && ExitCode is > 129 and <= 128 + LastSignal ? ExitCode - 128 : null;

    private const int LastSignal = 64;
}

/// <summary>git ended in the middle of a write: it crashed, or the system or another program stopped it.</summary>
public sealed class GitStoppedException : GitException
{
    public GitStoppedException()
    {
    }

    public GitStoppedException(string message)
        : base(message)
    {
    }

    public GitStoppedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>git did not finish within the request's time limit; the process was killed.</summary>
public sealed class GitTimeoutException : GitException
{
    public GitTimeoutException()
    {
    }

    public GitTimeoutException(string message)
        : base(message)
    {
    }

    public GitTimeoutException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>git is missing or too old.</summary>
public sealed class GitUnavailableException : GitException
{
    public GitUnavailableException()
    {
    }

    public GitUnavailableException(string message)
        : base(message)
    {
    }

    public GitUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The object is larger than <see cref="GitOptions.MaxObjectBytes"/> and was not read.</summary>
public sealed class GitObjectTooLargeException : GitException
{
    public GitObjectTooLargeException()
    {
    }

    public GitObjectTooLargeException(string message)
        : base(message)
    {
    }

    public GitObjectTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public GitObjectTooLargeException(GitObjectInfo info, int limit)
        : base($"Object {info.ObjectId} has {info.Size} bytes, more than the limit of {limit} bytes.")
    {
        Info = info;
    }

    public GitObjectInfo? Info { get; }
}
