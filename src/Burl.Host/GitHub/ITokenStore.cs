namespace Burl.Host.GitHub;

/// <summary>Keeps the GitHub token Burl signed in with; nothing else is stored.</summary>
public interface ITokenStore
{
    /// <summary>The token survives a restart (an operating system credential store).</summary>
    bool IsPersistent { get; }

    /// <exception cref="TokenStoreUnavailableException">The store cannot be used.</exception>
    Task<string?> ReadAsync(CancellationToken cancellationToken);

    /// <exception cref="TokenStoreUnavailableException">The store cannot be used.</exception>
    Task WriteAsync(string token, CancellationToken cancellationToken);

    /// <exception cref="TokenStoreUnavailableException">The store cannot be used.</exception>
    Task DeleteAsync(CancellationToken cancellationToken);
}

/// <summary>The credential store of the operating system cannot be used.</summary>
public sealed class TokenStoreUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Keeps the token for this run only, where no credential store is available.</summary>
public sealed class MemoryTokenStore : ITokenStore
{
    private volatile string? _token;

    public bool IsPersistent => false;

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(_token);

    public Task WriteAsync(string token, CancellationToken cancellationToken)
    {
        _token = token;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        _token = null;
        return Task.CompletedTask;
    }
}
