using System.Security.Cryptography;

namespace Burl.Core.Repositories;

/// <summary>An open repository with the id the API uses for it.</summary>
public sealed record OpenRepository(string Id, RepositoryContext Context);

/// <summary>
/// The repositories open in this session, by server-assigned id, in the order they were opened. Opening the same
/// repository twice returns the existing entry.
/// </summary>
public sealed class RepositoryRegistry(RepositoryOpener opener) : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, OpenRepository> _byId = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <exception cref="NotARepositoryException">The path is not inside a repository.</exception>
    public async Task<OpenRepository> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var context = await opener.OpenAsync(path, cancellationToken);
        OpenRepository? existing;
        lock (_lock)
        {
            existing = _byId.Values.FirstOrDefault(r => SameLocation(r.Context, context));
            if (existing is null)
            {
                var opened = new OpenRepository(NewId(), context);
                _byId[opened.Id] = opened;
                _order.Add(opened.Id);
                return opened;
            }
        }

        await context.DisposeAsync();
        return existing;
    }

    /// <summary>The open repositories, in the order they were opened.</summary>
    public IReadOnlyList<OpenRepository> List()
    {
        lock (_lock)
        {
            return [.. _order.Select(id => _byId[id])];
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

    /// <summary>Opens the repository again under the same id, for example after its trust changed.</summary>
    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="id"/>, or it was closed meanwhile.</exception>
    public async Task<RepositoryContext> ReopenAsync(string id, CancellationToken cancellationToken)
    {
        var context = await opener.OpenAsync(Get(id).Location, cancellationToken);
        OpenRepository? previous;
        lock (_lock)
        {
            if (_byId.TryGetValue(id, out previous))
            {
                _byId[id] = new OpenRepository(id, context);
            }
        }

        if (previous is null)
        {
            await context.DisposeAsync();
            throw NotOpen(id);
        }

        await previous.Context.DisposeAsync();
        return context;
    }

    public async Task CloseAsync(string id)
    {
        OpenRepository? removed;
        lock (_lock)
        {
            _byId.Remove(id, out removed);
            _order.Remove(id);
        }

        if (removed is not null)
        {
            await removed.Context.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<OpenRepository> all;
        lock (_lock)
        {
            all = [.. _byId.Values];
            _byId.Clear();
            _order.Clear();
        }

        foreach (var repository in all)
        {
            await repository.Context.DisposeAsync();
        }
    }

    private static bool SameLocation(RepositoryContext a, RepositoryContext b) =>
        Equals(a.Remote, b.Remote)
        && string.Equals(a.GitDirectory, b.GitDirectory, OperatingSystem.IsWindows() && !a.IsRemote ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static RepositoryNotFoundException NotOpen(string id) => new($"No repository is open with id '{id}'.");

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
}
