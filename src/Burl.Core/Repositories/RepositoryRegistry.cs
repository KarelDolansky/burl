using System.Security.Cryptography;

namespace Burl.Core.Repositories;

/// <summary>An open repository with the id the API uses for it.</summary>
public sealed record OpenRepository(string Id, RepositoryContext Context);

/// <summary>The repository that was opened again, with its new context.</summary>
public sealed class RepositoryReopenedEventArgs(OpenRepository repository) : EventArgs
{
    public OpenRepository Repository { get; } = repository;
}

/// <summary>
/// The repositories open in this session, by server-assigned id, in the order they were opened unless one was moved.
/// Opening the same repository twice returns the existing entry.
/// </summary>
public sealed class RepositoryRegistry(RepositoryOpener opener) : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, OpenRepository> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _reopening = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <summary>What <see cref="_age"/> was when a repository of this computer was opened.</summary>
    private readonly Dictionary<string, int> _openedAt = new(StringComparer.Ordinal);

    private int _age;

    /// <summary>
    /// A repository was opened again under the same id. Raised on the thread that opened it, before its caller goes on.
    /// </summary>
    public event EventHandler<RepositoryReopenedEventArgs>? Reopened;

    /// <exception cref="NotARepositoryException">The path is not inside a repository.</exception>
    public async Task<OpenRepository> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var age = Volatile.Read(ref _age);
        var context = await opener.OpenAsync(path, cancellationToken);
        string existing;
        lock (_lock)
        {
            if (_byId.Values.FirstOrDefault(r => SameLocation(r.Context, context)) is not { } repository)
            {
                var opened = new OpenRepository(NewId(), context);
                _byId[opened.Id] = opened;
                _reopening[opened.Id] = new SemaphoreSlim(1, 1);
                _openedAt[opened.Id] = age;
                _order.Add(opened.Id);
                return opened;
            }

            existing = repository.Id;
        }

        await context.DisposeAsync();
        return new OpenRepository(existing, await GetCurrentAsync(existing, cancellationToken));
    }

    /// <summary>The open repositories, in the order they were opened unless one was moved.</summary>
    public IReadOnlyList<OpenRepository> List()
    {
        lock (_lock)
        {
            return [.. _order.Select(id => _byId[id])];
        }
    }

    /// <summary>Puts a repository in front of the first of the others that is open; without one it stays where it is.</summary>
    public void MoveBefore(string id, IEnumerable<string> others)
    {
        lock (_lock)
        {
            if (others.FirstOrDefault(other => other != id && _byId.ContainsKey(other)) is { } next && _order.Remove(id))
            {
                _order.Insert(_order.IndexOf(next), id);
            }
        }
    }

    /// <summary>Puts repositories in the given order. The places of the others stay the same, and ids that are not open do not count.</summary>
    public void Reorder(IEnumerable<string> ids)
    {
        lock (_lock)
        {
            var ordered = new Queue<string>(ids.Where(_byId.ContainsKey).Distinct(StringComparer.Ordinal));
            var moved = ordered.ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < _order.Count; i++)
            {
                if (moved.Contains(_order[i]))
                {
                    _order[i] = ordered.Dequeue();
                }
            }
        }
    }

    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="id"/>.</exception>
    public RepositoryContext Get(string id)
    {
        lock (_lock)
        {
            return _byId.TryGetValue(id, out var repository)
                ? repository.Context
                : throw NotOpen(id);
        }
    }

    /// <summary>
    /// The repository as it is on disk now: opened again under the same id when its config changed or it was replaced
    /// since it was opened.
    /// </summary>
    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="id"/>.</exception>
    /// <exception cref="NotARepositoryException">The repository no longer exists; it stays open under its id.</exception>
    public async Task<RepositoryContext> GetCurrentAsync(string id, CancellationToken cancellationToken)
    {
        var (context, isCurrent) = await FindCurrentAsync(id, cancellationToken);
        return isCurrent ? context : await ReopenAsync(id, unlessCurrent: true, cancellationToken);
    }

    /// <summary>
    /// Lets every repository of this computer be opened again before its next use: a setting for all repositories has changed that is
    /// read when one is opened.
    /// </summary>
    public void ExpireLocal() => Interlocked.Increment(ref _age);

    /// <summary>Opens the repository again under the same id, for example after its trust changed.</summary>
    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="id"/>, or it was closed meanwhile.</exception>
    /// <exception cref="NotARepositoryException">The repository no longer exists; it stays open under its id.</exception>
    public Task<RepositoryContext> ReopenAsync(string id, CancellationToken cancellationToken) =>
        ReopenAsync(id, unlessCurrent: false, cancellationToken);

    public async Task CloseAsync(string id)
    {
        OpenRepository? removed;
        lock (_lock)
        {
            _byId.Remove(id, out removed);
            _reopening.Remove(id);
            _openedAt.Remove(id);
            _order.Remove(id);
        }

        if (removed is not null)
        {
            await removed.Context.RetireAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<OpenRepository> all;
        lock (_lock)
        {
            all = [.. _byId.Values];
            _byId.Clear();
            _reopening.Clear();
            _openedAt.Clear();
            _order.Clear();
        }

        foreach (var repository in all)
        {
            await repository.Context.DisposeAsync();
        }
    }

    /// <summary>One at a time per repository, so that requests which notice the same change open it once.</summary>
    private async Task<RepositoryContext> ReopenAsync(string id, bool unlessCurrent, CancellationToken cancellationToken)
    {
        SemaphoreSlim? turn;
        lock (_lock)
        {
            _reopening.TryGetValue(id, out turn);
        }

        await (turn ?? throw NotOpen(id)).WaitAsync(cancellationToken);
        try
        {
            var (previous, isCurrent) = unlessCurrent ? await FindCurrentAsync(id, cancellationToken) : (Get(id), false);
            if (isCurrent)
            {
                return previous;
            }

            var age = Volatile.Read(ref _age);
            var context = await opener.OpenAsync(previous.Location, cancellationToken);
            await ReplaceAsync(id, previous, context, age);
            return context;
        }
        finally
        {
            turn.Release();
        }
    }

    private async Task<(RepositoryContext Context, bool IsCurrent)> FindCurrentAsync(string id, CancellationToken cancellationToken)
    {
        RepositoryContext context;
        bool isExpired;
        lock (_lock)
        {
            context = Get(id);
            isExpired = !context.IsRemote && _openedAt[id] != Volatile.Read(ref _age);
        }

        return (context, !isExpired && await context.IsCurrentAsync(cancellationToken));
    }

    private async Task ReplaceAsync(string id, RepositoryContext previous, RepositoryContext context, int age)
    {
        if (!string.Equals(previous.Location, context.Location, ComparisonFor(previous)))
        {
            await context.DisposeAsync();
            throw new NotARepositoryException($"'{previous.Location}' is no longer a git repository.");
        }

        var reopened = new OpenRepository(id, context);
        bool isOpen;
        lock (_lock)
        {
            isOpen = _byId.ContainsKey(id);
            if (isOpen)
            {
                _byId[id] = reopened;
                _openedAt[id] = age;
            }
        }

        if (!isOpen)
        {
            await context.DisposeAsync();
            throw NotOpen(id);
        }

        Reopened?.Invoke(this, new RepositoryReopenedEventArgs(reopened));
        await previous.RetireAsync();
    }

    private static bool SameLocation(RepositoryContext a, RepositoryContext b) =>
        Equals(a.Remote, b.Remote)
        && (string.Equals(a.GitDirectory, b.GitDirectory, ComparisonFor(a)) || string.Equals(a.Location, b.Location, ComparisonFor(a)));

    private static StringComparison ComparisonFor(RepositoryContext repository) =>
        OperatingSystem.IsWindows() && !repository.IsRemote ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static RepositoryNotFoundException NotOpen(string id) => new($"No repository is open with id '{id}'.");

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
}
