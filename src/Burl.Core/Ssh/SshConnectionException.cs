namespace Burl.Core.Ssh;

/// <summary>Why ssh could not run a command on the server.</summary>
public enum SshFailure
{
    /// <summary>The server refused every key or credential; Burl never asks for a password.</summary>
    Authentication,

    /// <summary>The server's host key is unknown or changed; it is verified once with ssh in a terminal.</summary>
    HostKey,

    /// <summary>The host name did not resolve, or the server did not answer or refused the connection.</summary>
    Connection,
}

/// <summary>ssh failed before or instead of running git on the server (exit code 255).</summary>
public sealed class SshConnectionException(SshDestination destination, SshFailure failure, string standardError)
    : Exception(Describe(destination, failure, standardError))
{
    public SshDestination Destination { get; } = destination;

    public SshFailure Failure { get; } = failure;

    /// <summary>ssh's error output.</summary>
    public string StandardError { get; } = standardError;

    /// <summary>Classifies ssh's error output.</summary>
    public static SshFailure Classify(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        if (standardError.Contains("Host key verification failed", StringComparison.Ordinal)
            || standardError.Contains("REMOTE HOST IDENTIFICATION HAS CHANGED", StringComparison.Ordinal))
        {
            return SshFailure.HostKey;
        }

        return standardError.Contains("Permission denied", StringComparison.Ordinal)
            || standardError.Contains("Too many authentication failures", StringComparison.Ordinal)
                ? SshFailure.Authentication
                : SshFailure.Connection;
    }

    private static string Describe(SshDestination destination, SshFailure failure, string standardError)
    {
        var reason = failure switch
        {
            SshFailure.Authentication => $"{destination.Host} refused the SSH keys. Burl uses your SSH agent, keys and ~/.ssh/config and never asks for a password; check that `ssh {destination.Target}` signs in without a prompt.",
            SshFailure.HostKey => $"The host key of {destination.Host} is not known or has changed. Connect once with `ssh {destination.Target}` in a terminal to check and accept it.",
            _ => $"Cannot connect to {destination}.",
        };
        var detail = standardError.Trim();
        return detail.Length == 0 ? reason : $"{reason}\n{detail}";
    }
}
