using System.ComponentModel.DataAnnotations;
using Burl.Core.Files;
using Burl.Core.Repositories;
using Burl.Host.Features.Settings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.AppState;

internal static class AppStateEndpoints
{
    public static IEndpointRouteBuilder MapAppStateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/app-state").WithTags("App state");

        group.MapGet("/previous-tabs", async (AppStateStore store, IPathProbe probe, CancellationToken cancellationToken) =>
                new PreviousTabsResponse(await RecentRepository.FromAsync((await store.GetPreviousTabsAsync(cancellationToken)).Tabs.Select(tab => tab.Path), probe, cancellationToken)))
            .WithName("GetPreviousTabs")
            .WithDescription("The tabs open when the last session ended, until they are restored.");

        group.MapPost("/previous-tabs/restore", (TabRestorer restorer, CancellationToken cancellationToken) => restorer.RestoreAsync(cancellationToken))
            .WithName("RestorePreviousTabs")
            .WithDescription("Opens the repositories of the last session's tabs again; afterwards only tabs whose server or drive was not reached are previous tabs.");

        group.MapDelete("/previous-tabs", ForgetPreviousTabsAsync)
            .WithName("ForgetPreviousTabs")
            .WithDescription("Forgets the last session's tabs that were not opened again.");

        group.MapPost("/previous-tabs/restore-at-startup", RestoreAtStartupAsync)
            .WithName("RestorePreviousTabsAtStartup")
            .WithDescription("Restores the last session's tabs once per run, and only when the launch opened no repository. Tabs on a server, or on a drive that does not answer at once, stay previous tabs, for a call of restore.");

        group.MapGet("/tabs", GetTabsAsync)
            .WithName("GetTabs")
            .WithDescription("The open tabs as they were saved last in this run, for a page that is loaded again; none at the start of a run.");

        group.MapPut("/tabs", SaveTabsAsync)
            .WithName("SaveTabs")
            .WithDescription("Saves the open tabs and their views for the next start.");

        return app;
    }

    private static async Task<RestoredTabs> RestoreAtStartupAsync(
        AppStateStore store,
        RepositoryRegistry registry,
        TabRestorer restorer,
        CancellationToken cancellationToken) =>
        store.ClaimStartupRestore() && registry.List().Count == 0
            ? await restorer.RestoreNearAsync(cancellationToken)
            : RestoredTabs.None;

    private static async Task<NoContent> ForgetPreviousTabsAsync(AppStateStore store, CancellationToken cancellationToken)
    {
        await store.ForgetPreviousTabsAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<TabsResponse> GetTabsAsync(AppStateStore store, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        var (tabs, groups) = await store.GetTabsAsync(cancellationToken);
        var open = registry.List()
            .DistinctBy(repository => repository.Context.Location, StringComparer.Ordinal)
            .ToDictionary(repository => repository.Context.Location, repository => repository.Id, StringComparer.Ordinal);
        return new TabsResponse(
            [.. tabs.Where(tab => open.ContainsKey(tab.Path)).Select(tab => new TabEntry(open[tab.Path], tab.View, tab.GroupId))],
            [.. groups.Select(group => new TabGroupEntry(group.Id, group.Name, group.Color, group.Collapsed))]);
    }

    private static async Task<NoContent> SaveTabsAsync(
        TabsRequest request,
        AppStateStore store,
        RepositoryRegistry registry,
        CancellationToken cancellationToken)
    {
        var open = registry.List().ToDictionary(repository => repository.Id, repository => repository.Context.Location, StringComparer.Ordinal);
        var groups = (request.Groups ?? [])
            .DistinctBy(group => group.Id, StringComparer.Ordinal)
            .Select(group => new SavedTabGroup(group.Id, group.Name, group.Color, group.Collapsed))
            .ToList();
        var groupIds = groups.Select(group => group.Id).ToHashSet(StringComparer.Ordinal);
        var tabs = request.Tabs
            .Where(tab => open.ContainsKey(tab.RepoId))
            .Select(tab => new SavedTab(open[tab.RepoId], tab.View, tab.GroupId is { } groupId && groupIds.Contains(groupId) ? groupId : null))
            .ToList();
        var active = request.ActiveRepoId is { } id && open.TryGetValue(id, out var path) ? path : null;
        await store.SaveTabsAsync(tabs, active, groups, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <summary>The tabs of the last session, with whether their folders still exist.</summary>
public sealed record PreviousTabsResponse(IReadOnlyList<RecentRepository> Tabs);

/// <summary>Open tabs and their groups.</summary>
/// <param name="Tabs">One entry per tab.</param>
/// <param name="Groups">The groups that the tabs name.</param>
public sealed record TabsResponse(IReadOnlyList<TabEntry> Tabs, IReadOnlyList<TabGroupEntry> Groups);

/// <summary>The open tabs in the order shown.</summary>
/// <param name="Tabs">One entry per tab.</param>
/// <param name="ActiveRepoId">The tab shown, if any.</param>
/// <param name="Groups">The tab groups; a tab naming no listed group is ungrouped.</param>
public sealed record TabsRequest(
    [property: MaxLength(500)] IReadOnlyList<TabEntry> Tabs,
    string? ActiveRepoId,
    [property: MaxLength(500)] IReadOnlyList<TabGroupEntry>? Groups);

/// <summary>A tab and the view it shows.</summary>
/// <param name="RepoId">Id of the open repository.</param>
/// <param name="View">The route below <c>/repo/{id}/</c>, with its query.</param>
/// <param name="GroupId">The group the tab belongs to, if any.</param>
public sealed record TabEntry(string RepoId, [property: MaxLength(16 * 1024)] string? View, [property: MaxLength(64)] string? GroupId);

/// <summary>A group of tabs.</summary>
/// <param name="Id">Id of the group.</param>
/// <param name="Name">Name shown on the group's label; may be empty.</param>
/// <param name="Color">Index of the lane colour (0–7).</param>
/// <param name="Collapsed">Whether the group's tabs are hidden behind its label.</param>
public sealed record TabGroupEntry(
    [property: Required, MaxLength(64)] string Id,
    [property: MaxLength(100)] string Name,
    [property: Range(0, SavedTabGroup.MaxColor)] int Color,
    bool Collapsed);
