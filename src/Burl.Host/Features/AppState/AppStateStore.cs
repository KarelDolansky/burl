using System.Text.Json;
using Burl.Core.Storage;
using Burl.Host.Hosting;

namespace Burl.Host.Features.AppState;

/// <summary>What the app restores at the next start (<see cref="AppPaths.AppStateFile"/>).</summary>
public sealed record SavedAppState
{
    public WindowPlacement? Window { get; init; }
}

/// <summary>
/// The app state file, loaded once and written after every change. A damaged file is logged and replaced:
/// losing the last window placement must not stop Burl from starting.
/// </summary>
internal sealed partial class AppStateStore(AppPaths paths, ILogger<AppStateStore> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SavedAppState? _state;

    public async Task<WindowPlacement?> GetWindowAsync(CancellationToken cancellationToken) =>
        (await UpdateAsync(state => state, save: false, cancellationToken)).Window;

    public Task SaveWindowAsync(WindowPlacement placement, CancellationToken cancellationToken) =>
        UpdateAsync(state => state with { Window = placement }, save: true, cancellationToken);

    public void Dispose() => _gate.Dispose();

    private async Task<SavedAppState> UpdateAsync(Func<SavedAppState, SavedAppState> change, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = _state ?? await LoadAsync(cancellationToken);
            var updated = change(current);
            if (save)
            {
                await JsonFile.WriteAsync(paths.AppStateFile, updated, cancellationToken);
            }

            _state = updated;
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SavedAppState> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await JsonFile.ReadAsync<SavedAppState>(paths.AppStateFile, cancellationToken) ?? new SavedAppState();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            LogDamagedFile(logger, paths.AppStateFile, ex);
            return new SavedAppState();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The app state file {Path} cannot be read; starting with the defaults.")]
    private static partial void LogDamagedFile(ILogger logger, string path, Exception exception);
}
