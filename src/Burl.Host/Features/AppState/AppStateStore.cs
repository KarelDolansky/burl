using System.Globalization;
using Burl.Core.Storage;
using Burl.Host.Cli;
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
public sealed record SavedTabGroup(string Id, string Name, int Color, bool Collapsed)
{
    public const int MaxColor = 7;
}

/// <summary>The tabs of the last session that are not open again.</summary>
/// <param name="Tabs">Those tabs.</param>
/// <param name="ActiveTab">Path of the active tab of the last session.</param>
/// <param name="Groups">The groups of the last session.</param>
/// <param name="Order">The paths of all tabs of the last session, in the order shown.</param>
public sealed record PreviousTabs(
    IReadOnlyList<SavedTab> Tabs,
    string? ActiveTab,
    IReadOnlyList<SavedTabGroup> Groups,
    IReadOnlyList<string> Order)
{
    public static readonly PreviousTabs None = new([], null, [], []);
}

/// <summary>The app state file, loaded once and written after every change, except in <c>burl difftool</c>.</summary>
internal sealed class AppStateStore(AppPaths paths, IDamagedFiles damagedFiles, LaunchOptions options) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SavedAppState? _state;
    private PreviousTabs _previous = PreviousTabs.None;
    private bool _keepsPrevious;
    private bool _isRestoring;
    private bool _areTabsOfThisRun;
    private int _startupRestoreClaimed;

    public async Task<WindowPlacement?> GetWindowAsync(CancellationToken cancellationToken) =>
        (await UpdateAsync(state => state, save: false, cancellationToken)).Window;

    public Task SaveWindowAsync(WindowPlacement placement, CancellationToken cancellationToken) =>
        UpdateAsync(state => state with { Window = placement }, save: true, cancellationToken);

    /// <summary>The tabs open when the last session ended and not restored since; none while they are being restored.</summary>
    public async Task<PreviousTabs> GetPreviousTabsAsync(CancellationToken cancellationToken)
    {
        var previous = PreviousTabs.None;
        await UpdateAsync(
            state =>
            {
                previous = _isRestoring ? PreviousTabs.None : _previous;
                return state;
            },
            save: false,
            cancellationToken);
        return previous;
    }

    /// <summary>
    /// Returns the tabs of the last session for a restore, which ends with <see cref="EndRestoreAsync"/>. Until then
    /// nobody else gets them, and those not open yet are saved with the open tabs.
    /// </summary>
    public async Task<PreviousTabs> TakePreviousTabsAsync(CancellationToken cancellationToken)
    {
        var previous = PreviousTabs.None;
        await UpdateAsync(
            state =>
            {
                if (!_isRestoring && _previous.Tabs.Count > 0)
                {
                    previous = _previous;
                    _isRestoring = _keepsPrevious = true;
                }

                return state;
            },
            save: false,
            cancellationToken);
        return previous;
    }

    /// <summary>
    /// Ends the restore of taken tabs. The given ones could not be tried or their server was not reached: they are saved
    /// with the open tabs until they are taken again, opened or forgotten, so the next start tries them too.
    /// </summary>
    public Task EndRestoreAsync(PreviousTabs left, CancellationToken cancellationToken) =>
        UpdateAsync(
            state =>
            {
                _previous = left;
                _keepsPrevious = left.Tabs.Count > 0;
                _isRestoring = false;
                return WithKeptTabs(state);
            },
            save: left.Tabs.Count > 0,
            cancellationToken);

    /// <summary>Forgets the tabs of the last session that are not open.</summary>
    public Task ForgetPreviousTabsAsync(CancellationToken cancellationToken) =>
        UpdateAsync(
            state =>
            {
                var forgotten = _keepsPrevious ? _previous.Tabs.Select(tab => tab.Path).ToHashSet(StringComparer.Ordinal) : [];
                _previous = PreviousTabs.None;
                _keepsPrevious = false;
                return WithUsedGroups(state with { Tabs = [.. state.Tabs.Where(tab => !forgotten.Contains(tab.Path))] });
            },
            save: true,
            cancellationToken);

    /// <summary>Saves the tabs; only groups that a tab belongs to are kept.</summary>
    public Task SaveTabsAsync(IReadOnlyList<SavedTab> tabs, string? activeTab, IReadOnlyList<SavedTabGroup> groups, CancellationToken cancellationToken) =>
        UpdateAsync(
            state =>
            {
                if (_keepsPrevious)
                {
                    var open = tabs.Select(tab => tab.Path).ToHashSet(StringComparer.Ordinal);
                    _previous = _previous with { Tabs = [.. _previous.Tabs.Where(tab => !open.Contains(tab.Path))] };
                }

                _areTabsOfThisRun = true;
                return WithKeptTabs(state with { Tabs = tabs, ActiveTab = activeTab, Groups = groups });
            },
            save: true,
            cancellationToken);

    /// <summary>The tabs and groups as they were saved last in this run; none before that.</summary>
    public async Task<(IReadOnlyList<SavedTab> Tabs, IReadOnlyList<SavedTabGroup> Groups)> GetTabsAsync(CancellationToken cancellationToken)
    {
        var isOfThisRun = false;
        var saved = await UpdateAsync(
            state =>
            {
                isOfThisRun = _areTabsOfThisRun;
                return state;
            },
            save: false,
            cancellationToken);
        return isOfThisRun ? (saved.Tabs, saved.Groups) : ([], []);
    }

    /// <summary><see langword="true"/> for the first caller only: the start of the UI decides once about restoring.</summary>
    public bool ClaimStartupRestore() => Interlocked.Exchange(ref _startupRestoreClaimed, 1) == 0;

    public void Dispose() => _gate.Dispose();

    private static string? FindInvalid(SavedAppState state)
    {
        var group = state.Groups.ToList().FindIndex(group => group.Color is < 0 or > SavedTabGroup.MaxColor);
        return group < 0 ? null : string.Create(CultureInfo.InvariantCulture, $"$.{nameof(SavedAppState.Groups)}[{group}]");
    }

    private SavedAppState WithKeptTabs(SavedAppState state)
    {
        if (!_keepsPrevious)
        {
            return WithUsedGroups(state);
        }

        return WithUsedGroups(state with
        {
            Tabs = InOldPlace(state.Tabs, _previous),
            ActiveTab = state.ActiveTab ?? _previous.ActiveTab,
            Groups = [.. state.Groups.Concat(_previous.Groups).DistinctBy(group => group.Id, StringComparer.Ordinal)],
        });
    }

    /// <summary>Adds the kept tabs to the open ones, each in front of the nearest tab that came after it in the last session.</summary>
    private static List<SavedTab> InOldPlace(IReadOnlyList<SavedTab> open, PreviousTabs kept)
    {
        var tabs = open.ToList();
        foreach (var tab in kept.Tabs.Reverse().Where(tab => !open.Any(other => other.Path == tab.Path)))
        {
            var next = kept.Order.SkipWhile(path => path != tab.Path).Skip(1)
                .Select(path => tabs.FindIndex(other => other.Path == path))
                .FirstOrDefault(index => index >= 0, tabs.Count);
            tabs.Insert(next, tab);
        }

        return tabs;
    }

    private static SavedAppState WithUsedGroups(SavedAppState state)
    {
        var used = state.Tabs.Select(tab => tab.GroupId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return state with { Groups = [.. state.Groups.Where(group => used.Contains(group.Id))] };
    }

    /// <summary>Applies the change under the gate, which also guards the previous tabs.</summary>
    private async Task<SavedAppState> UpdateAsync(Func<SavedAppState, SavedAppState> change, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_state is null)
            {
                _state = await JsonFile.ReadOrSetAsideAsync<SavedAppState>(paths.AppStateFile, damagedFiles, FindInvalid, cancellationToken) ?? new SavedAppState();
                _previous = new PreviousTabs(_state.Tabs, _state.ActiveTab, _state.Groups, [.. _state.Tabs.Select(tab => tab.Path)]);
            }

            var current = _state;
            var updated = change(current);
            if (save && options.Difftool is null)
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
}
