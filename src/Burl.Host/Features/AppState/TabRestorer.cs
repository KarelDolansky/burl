using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Core.Watching;

namespace Burl.Host.Features.AppState;

/// <summary>A tab opened again from the last session.</summary>
/// <param name="RepoId">Id of the opened repository.</param>
/// <param name="View">The view the tab showed, below <c>/repo/{id}/</c>.</param>
/// <param name="GroupId">The group the tab belongs to, if any.</param>
public sealed record RestoredTab(string RepoId, string? View, string? GroupId);

/// <summary>A tab of the last session that could not be opened again.</summary>
/// <param name="Path">Directory the repository was opened from.</param>
/// <param name="Reason">Why it was not opened.</param>
/// <param name="CanRetry">
/// Its server could not be reached: the tab stays among the previous tabs, for another try now or at the next start.
/// </param>
public sealed record SkippedTab(string Path, string Reason, bool CanRetry);

/// <summary>The result of restoring the last session's tabs.</summary>
/// <param name="Tabs">The opened tabs, in the saved order.</param>
/// <param name="ActiveRepoId">The tab to show: the saved active tab, or else the last opened one.</param>
/// <param name="Skipped">Tabs whose repository is gone, cannot be opened or is on a server that was not reached.</param>
/// <param name="Groups">The groups of the opened tabs.</param>
public sealed record RestoredTabs(IReadOnlyList<RestoredTab> Tabs, string? ActiveRepoId, IReadOnlyList<SkippedTab> Skipped, IReadOnlyList<SavedTabGroup> Groups)
{
    public static readonly RestoredTabs None = new([], null, [], []);
}

/// <summary>Opens the repositories of the last session's tabs again, each under its own trust decision.</summary>
internal sealed class TabRestorer(AppStateStore store, RepositoryRegistry registry, RepositoryWatchers watchers)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public async Task<RestoredTabs> RestoreAsync(CancellationToken cancellationToken)
    {
        var previous = await store.TakePreviousTabsAsync(cancellationToken);
        var waiting = new Queue<SavedTab>(previous.Tabs);
        var tabs = new List<RestoredTab>();
        var skipped = new List<SkippedTab>();
        var unavailable = new List<SavedTab>();
        var unreached = new Dictionary<SshDestination, string>();
        string? activeRepoId = null;
        try
        {
            while (waiting.TryPeek(out var tab))
            {
                var isRemote = SshLocation.TryParse(tab.Path, out var remote);
                if (isRemote && unreached.TryGetValue(remote!.Destination, out var reason))
                {
                    unavailable.Add(tab);
                    skipped.Add(new SkippedTab(tab.Path, reason, CanRetry: true));
                }
                else if (!isRemote && !Directory.Exists(tab.Path))
                {
                    skipped.Add(new SkippedTab(tab.Path, "The folder no longer exists.", CanRetry: false));
                }
                else
                {
                    try
                    {
                        var opened = await registry.OpenAsync(tab.Path, cancellationToken);
                        tabs.Add(new RestoredTab(opened.Id, tab.View, tab.GroupId));
                        if (PathComparer.Equals(tab.Path, previous.ActiveTab))
                        {
                            activeRepoId = opened.Id;
                        }
                    }
                    catch (SshConnectionException ex)
                    {
                        unreached[ex.Destination] = ex.Message;
                        unavailable.Add(tab);
                        skipped.Add(new SkippedTab(tab.Path, ex.Message, CanRetry: true));
                    }
                    catch (Exception ex) when (ex is GitException or InvalidRepositoryPathException or IOException or UnauthorizedAccessException)
                    {
                        skipped.Add(new SkippedTab(tab.Path, ex.Message, CanRetry: false));
                    }
                }

                waiting.Dequeue();
            }
        }
        finally
        {
            // A cancelled restore leaves the tabs it did not come to.
            if (unavailable.Count + waiting.Count > 0)
            {
                await store.KeepPreviousTabsAsync(previous with { Tabs = [.. unavailable, .. waiting] }, CancellationToken.None);
            }
        }

        var used = tabs.Select(tab => tab.GroupId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        activeRepoId ??= tabs.LastOrDefault()?.RepoId;
        if (activeRepoId is not null)
        {
            watchers.WarmUp(activeRepoId);
        }

        return new RestoredTabs(tabs, activeRepoId, skipped, [.. previous.Groups.Where(group => used.Contains(group.Id))]);
    }
}
