using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Host.Features.AppState;

/// <summary>A tab opened again from the last session.</summary>
/// <param name="RepoId">Id of the opened repository.</param>
/// <param name="View">The view the tab showed, below <c>/repo/{id}/</c>.</param>
/// <param name="GroupId">The group the tab belongs to, if any.</param>
public sealed record RestoredTab(string RepoId, string? View, string? GroupId);

/// <summary>A tab of the last session that could not be opened again.</summary>
/// <param name="Path">Directory the repository was opened from.</param>
/// <param name="Reason">Why it was not opened.</param>
public sealed record SkippedTab(string Path, string Reason);

/// <summary>The result of restoring the last session's tabs.</summary>
/// <param name="Tabs">The opened tabs, in the saved order.</param>
/// <param name="ActiveRepoId">The tab to show: the saved active tab, or else the last opened one.</param>
/// <param name="Skipped">Tabs whose repository is gone or cannot be opened.</param>
/// <param name="Groups">The groups of the opened tabs.</param>
public sealed record RestoredTabs(IReadOnlyList<RestoredTab> Tabs, string? ActiveRepoId, IReadOnlyList<SkippedTab> Skipped, IReadOnlyList<SavedTabGroup> Groups)
{
    public static readonly RestoredTabs None = new([], null, [], []);
}

/// <summary>Opens the repositories of the last session's tabs again, each under its own trust decision.</summary>
internal sealed class TabRestorer(AppStateStore store, RepositoryRegistry registry)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public async Task<RestoredTabs> RestoreAsync(CancellationToken cancellationToken)
    {
        var previous = await store.TakePreviousTabsAsync(cancellationToken);
        var tabs = new List<RestoredTab>();
        var skipped = new List<SkippedTab>();
        string? activeRepoId = null;
        foreach (var tab in previous.Tabs)
        {
            if (!Directory.Exists(tab.Path))
            {
                skipped.Add(new SkippedTab(tab.Path, "The folder no longer exists."));
                continue;
            }

            try
            {
                var opened = await registry.OpenAsync(tab.Path, cancellationToken);
                tabs.Add(new RestoredTab(opened.Id, tab.View, tab.GroupId));
                if (PathComparer.Equals(tab.Path, previous.ActiveTab))
                {
                    activeRepoId = opened.Id;
                }
            }
            catch (Exception ex) when (ex is GitException or InvalidRepositoryPathException or IOException or UnauthorizedAccessException)
            {
                skipped.Add(new SkippedTab(tab.Path, ex.Message));
            }
        }

        var used = tabs.Select(tab => tab.GroupId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new RestoredTabs(tabs, activeRepoId ?? tabs.LastOrDefault()?.RepoId, skipped, [.. previous.Groups.Where(group => used.Contains(group.Id))]);
    }
}
