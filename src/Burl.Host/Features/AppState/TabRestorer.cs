using System.Collections.Concurrent;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Core.Watching;
using Microsoft.Extensions.Options;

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
/// Its server or its drive could not be reached: the tab stays among the previous tabs, for another try now or at the
/// next start.
/// </param>
/// <param name="DamagedHead">What its damaged HEAD can have named, for a repair before it is opened; null when that is not the reason.</param>
public sealed record SkippedTab(string Path, string Reason, bool CanRetry, HeadChoices? DamagedHead);

/// <summary>The result of restoring the last session's tabs.</summary>
/// <param name="Tabs">The opened tabs, in the saved order.</param>
/// <param name="ActiveRepoId">The tab to show: the saved active tab, or else the last opened one; null while the saved one is among the waiting.</param>
/// <param name="Skipped">Tabs whose repository is gone, cannot be opened or is on a server or a drive that was not reached.</param>
/// <param name="Groups">The groups of the opened tabs.</param>
/// <param name="Waiting">How many tabs were not tried yet, because their server or drive may take long to answer.</param>
public sealed record RestoredTabs(
    IReadOnlyList<RestoredTab> Tabs,
    string? ActiveRepoId,
    IReadOnlyList<SkippedTab> Skipped,
    IReadOnlyList<SavedTabGroup> Groups,
    int Waiting)
{
    public static readonly RestoredTabs None = new([], null, [], [], 0);
}

/// <summary>Opens the repositories of the last session's tabs again, each under its own trust decision.</summary>
internal sealed class TabRestorer(
    AppStateStore store,
    RepositoryRegistry registry,
    RepositoryWatchers watchers,
    IPathProbe probe,
    IOptions<GitOptions> options)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Longest wait for a drive before the other tabs are shown without its tabs.</summary>
    private static readonly TimeSpan NearLimit = TimeSpan.FromSeconds(1);

    /// <summary>The repositories opened here, by the path of the tab: one that comes later takes its place among them.</summary>
    private readonly ConcurrentDictionary<string, string> _opened = new(PathComparer);

    /// <summary>Opens the tabs on this computer whose drive answers at once; the others stay previous tabs.</summary>
    public Task<RestoredTabs> RestoreNearAsync(CancellationToken cancellationToken) => RestoreAsync(nearOnly: true, cancellationToken);

    public Task<RestoredTabs> RestoreAsync(CancellationToken cancellationToken) => RestoreAsync(nearOnly: false, cancellationToken);

    private async Task<RestoredTabs> RestoreAsync(bool nearOnly, CancellationToken cancellationToken)
    {
        var previous = await store.TakePreviousTabsAsync(cancellationToken);
        if (previous.Tabs.Count == 0)
        {
            return RestoredTabs.None;
        }

        var waiting = new Queue<SavedTab>(previous.Tabs);
        var tabs = new List<RestoredTab>();
        var skipped = new List<SkippedTab>();
        var unavailable = new List<SavedTab>();
        var later = new List<SavedTab>();
        var unreached = new Dictionary<SshDestination, string>();
        string? activeRepoId = null;

        void Skip(SavedTab tab, string reason, bool canRetry, HeadChoices? damagedHead = null)
        {
            skipped.Add(new SkippedTab(tab.Path, reason, canRetry, damagedHead));
            if (canRetry)
            {
                unavailable.Add(tab);
            }
        }

        try
        {
            var limit = nearOnly ? NearLimit : options.Value.DriveTimeout;
            var kinds = new Queue<Task<PathKind>?>(previous.Tabs.Select(tab => LookAsync(tab.Path, limit, cancellationToken)));
            while (waiting.TryPeek(out var tab))
            {
                var kind = kinds.Dequeue();
                try
                {
                    if (nearOnly && kind is null)
                    {
                        later.Add(tab);
                    }
                    else if (SshLocation.TryParse(tab.Path, out var remote) && unreached.TryGetValue(remote.Destination, out var reason))
                    {
                        Skip(tab, reason, canRetry: true);
                    }
                    else if (kind is not null && await kind is not PathKind.Directory)
                    {
                        var isDriveMissing = await kind is PathKind.DriveMissing;
                        Skip(tab, isDriveMissing ? "The drive is not connected." : "The folder no longer exists.", isDriveMissing);
                    }
                    else
                    {
                        var repoId = await OpenAsync(tab.Path, previous.Order, cancellationToken);
                        tabs.Add(new RestoredTab(repoId, tab.View, tab.GroupId));
                        if (PathComparer.Equals(tab.Path, previous.ActiveTab))
                        {
                            activeRepoId = repoId;
                        }
                    }
                }
                catch (SshConnectionException ex)
                {
                    unreached[ex.Destination] = ex.Message;
                    Skip(tab, ex.Message, canRetry: true);
                }
                catch (DriveNotRespondingException) when (nearOnly)
                {
                    later.Add(tab);
                }
                catch (DriveNotRespondingException)
                {
                    Skip(tab, "The drive does not answer.", canRetry: true);
                }
                catch (Exception ex) when (ex is GitException or InvalidRepositoryPathException or IOException or UnauthorizedAccessException)
                {
                    Skip(tab, ex.Message, canRetry: false, (ex as HeadDamagedException)?.Choices);
                }

                waiting.Dequeue();
            }
        }
        finally
        {
            // A cancelled restore leaves the tabs it did not come to.
            await store.EndRestoreAsync(previous with { Tabs = [.. unavailable, .. later, .. waiting] }, CancellationToken.None);
        }

        var used = tabs.Select(tab => tab.GroupId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!later.Any(tab => PathComparer.Equals(tab.Path, previous.ActiveTab)))
        {
            activeRepoId ??= tabs.LastOrDefault()?.RepoId;
        }

        if (activeRepoId is not null)
        {
            watchers.WarmUp(activeRepoId);
        }

        return new RestoredTabs(tabs, activeRepoId, skipped, [.. previous.Groups.Where(group => used.Contains(group.Id))], later.Count);
    }

    /// <summary>Asks for all local tabs at once, so that the start waits for a drive that does not answer only once.</summary>
    private Task<PathKind>? LookAsync(string path, TimeSpan limit, CancellationToken cancellationToken) =>
        SshLocation.TryParse(path, out _) ? null : probe.LookAsync(path, limit, cancellationToken);

    /// <summary>Opens the repository of a tab, in front of those opened before whose tabs came after it.</summary>
    private async Task<string> OpenAsync(string path, IReadOnlyList<string> order, CancellationToken cancellationToken)
    {
        var id = (await registry.OpenAsync(path, cancellationToken)).Id;
        _opened[path] = id;
        registry.MoveBefore(id, order.SkipWhile(other => !PathComparer.Equals(other, path)).Skip(1).Select(other => _opened.GetValueOrDefault(other)).OfType<string>());
        return id;
    }
}
