namespace Burl.Core.Git;

/// <summary>
/// git refuses the repository because another user owns it (<c>safe.directory</c>). Burl never adds the exception
/// itself; it shows git's message and the command the user can run if they trust the repository.
/// </summary>
public sealed class DubiousOwnershipException : GitException
{
    private const string Marker = "detected dubious ownership in repository at '";

    public DubiousOwnershipException()
    {
    }

    public DubiousOwnershipException(string message)
        : base(message)
    {
    }

    public DubiousOwnershipException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    private DubiousOwnershipException(string repositoryPath, string safeDirectoryCommand, string gitMessage, Exception innerException)
        : base(gitMessage, innerException)
    {
        RepositoryPath = repositoryPath;
        SafeDirectoryCommand = safeDirectoryCommand;
    }

    public string RepositoryPath { get; } = string.Empty;

    /// <summary>The command git suggests, for example <c>git config --global --add safe.directory /path</c>.</summary>
    public string SafeDirectoryCommand { get; } = string.Empty;

    /// <summary>Recognises git's refusal in a failed command.</summary>
    public static bool TryCreate(GitCommandFailedException failure, out DubiousOwnershipException exception)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var stderr = failure.StandardError;
        var start = stderr.IndexOf(Marker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : stderr.IndexOf('\'', start + Marker.Length);
        if (end < 0)
        {
            exception = new DubiousOwnershipException();
            return false;
        }

        var path = stderr[(start + Marker.Length)..end];
        var command = stderr.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("git config --global --add safe.directory ", StringComparison.Ordinal))
            ?? $"git config --global --add safe.directory '{path}'";

        exception = new DubiousOwnershipException(path, command, stderr.Trim(), failure);
        return true;
    }
}
