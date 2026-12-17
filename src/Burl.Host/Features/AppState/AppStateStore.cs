using System.Text.Json;
using Burl.Core.Storage;
using Burl.Host.Hosting;

namespace Burl.Host.Features.AppState;

/// <summary>What the app restores at the next start (<see cref="AppPaths.AppStateFile"/>).</summary>
public sealed record SavedAppState
{
    public WindowPlacement? Window { get; init; }

    /// <summary>The open repository tabs, in the order shown.</summary>
    public IReadOnlyList<SavedTab> Tabs { get; init; } = [];

    /// <summary>Path of the active tab.</summary>
    public string? ActiveTab { get; init; }

    /// <summary>Groups of tabs; a tab names its group by <see cref="SavedTab.GroupId"/>.</summary>
    public IReadOnlyList<SavedTabGroup> Groups { get; init; } = [];
}

/// <summary>A repository tab: the directory it was opened from and the view it showed.</summary>
/// <param name="Path">Directory the repository was opened from.</param>
/// <param name="View">The tab's route below <c>/repo/{id}/</c>, with its query, for example <c>changes?change=…</c>.</param>
/// <param name="GroupId">The group the tab belongs to, if any.</param>
public sealed record SavedTab(string Path, string? View, string? GroupId = null);

/// <summary>A named, coloured group of tabs in the title bar.</summary>
/// <param name="Id">Id of the group, unique among the groups.</param>
/// <param name="Name">Name shown on the group's label; may be empty.</param>
/// <param name="Color">Index of the lane colour (0–7).</param>
/// <param name="Collapsed">Whether the group's tabs are hidden behind its label.</param>
public sealed record SavedTabGroup(string Id, string Name, int Color, bool Collapsed);

/// <summary>The tabs of the last session.</summary>
public sealed record PreviousTabs(IReadOnlyList<SavedTab> Tabs, string? ActiveTab, IReadOnlyList<SavedTabGroup> Groups)
{
    public static readonly PreviousTabs None = new([], null, []);
}

/// <summary>
/// The app state file, loaded once and written after every change. A damaged file is logged and replaced:
/// losing the last window placement must not stop Burl from starting.
/// </summary>
internal sealed partial class AppStateStore(AppPaths paths, ILogger<AppStateStore> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SavedAppState? _state;
    private PreviousTabs _previous = PreviousTabs.None;
    private int _startupRestoreClaimed;

    public async Task<WindowPlacement?> GetWindowAsync(CancellationToken cancellationToken) =>
        (await UpdateAsync(state => state, save: false, cancellationToken)).Window;

    public Task SaveWindowAsync(WindowPlacement placement, CancellationToken cancellationToken) =>
        UpdateAsync(state => state with { Window = placement }, save: true, cancellationToken);

    /// <summary>The tabs open when the last session ended, until they are taken.</summary>
    public async Task<PreviousTabs> GetPreviousTabsAsync(CancellationToken cancellationToken)
    {
        await UpdateAsync(state => state, save: false, cancellationToken);
        return _previous;
    }

    /// <summary>Returns the tabs of the last session and forgets them, so they are restored at most once.</summary>
    public async Task<PreviousTabs> TakePreviousTabsAsync(CancellationToken cancellationToken)
    {
        await UpdateAsync(state => state, save: false, cancellationToken);
        return Interlocked.Exchange(ref _previous, PreviousTabs.None);
    }

    /// <summary>Saves the tabs; only groups that a tab belongs to are kept.</summary>
    public Task SaveTabsAsync(IReadOnlyList<SavedTab> tabs, string? activeTab, IReadOnlyList<SavedTabGroup> groups, CancellationToken cancellationToken)
    {
        var used = tabs.Select(tab => tab.GroupId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return UpdateAsync(
            state => state with { Tabs = tabs, ActiveTab = activeTab, Groups = [.. groups.Where(group => used.Contains(group.Id))] },
            save: true,
            cancellationToken);
    }

    /// <summary><see langword="true"/> for the first caller only: the start of the UI decides once about restoring.</summary>
    public bool ClaimStartupRestore() => Interlocked.Exchange(ref _startupRestoreClaimed, 1) == 0;

    public void Dispose() => _gate.Dispose();

    private async Task<SavedAppState> UpdateAsync(Func<SavedAppState, SavedAppState> change, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_state is null)
            {
                _state = await LoadAsync(cancellationToken);
                _previous = new PreviousTabs(_state.Tabs, _state.ActiveTab, _state.Groups);
            }

            var current = _state;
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
