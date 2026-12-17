using System.ComponentModel.DataAnnotations;
using Burl.Core.Repositories;
using Burl.Host.Features.Settings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.AppState;

internal static class AppStateEndpoints
{
    public static IEndpointRouteBuilder MapAppStateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/app-state").WithTags("App state");

        group.MapGet("/previous-tabs", async (AppStateStore store, CancellationToken cancellationToken) =>
                new PreviousTabsResponse([.. (await store.GetPreviousTabsAsync(cancellationToken)).Tabs.Select(tab => RecentRepository.From(tab.Path))]))
            .WithName("GetPreviousTabs")
            .WithDescription("The tabs open when the last session ended, until they are restored.");

        group.MapPost("/previous-tabs/restore", (TabRestorer restorer, CancellationToken cancellationToken) => restorer.RestoreAsync(cancellationToken))
            .WithName("RestorePreviousTabs")
            .WithDescription("Opens the repositories of the last session's tabs again; afterwards there are no previous tabs.");

        group.MapPost("/previous-tabs/restore-at-startup", RestoreAtStartupAsync)
            .WithName("RestorePreviousTabsAtStartup")
            .WithDescription("Restores the last session's tabs once per run, and only when the launch opened no repository.");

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
            ? await restorer.RestoreAsync(cancellationToken)
            : RestoredTabs.None;

    private static async Task<NoContent> SaveTabsAsync(
        TabsRequest request,
        AppStateStore store,
        RepositoryRegistry registry,
        CancellationToken cancellationToken)
    {
        var open = registry.List().ToDictionary(repository => repository.Id, repository => repository.Context.CommandDirectory, StringComparer.Ordinal);
        var tabs = request.Tabs
            .Where(tab => open.ContainsKey(tab.RepoId))
            .Select(tab => new SavedTab(open[tab.RepoId], tab.View))
            .ToList();
        var active = request.ActiveRepoId is { } id && open.TryGetValue(id, out var path) ? path : null;
        await store.SaveTabsAsync(tabs, active, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <summary>The tabs of the last session, with whether their folders still exist.</summary>
public sealed record PreviousTabsResponse(IReadOnlyList<RecentRepository> Tabs);

/// <summary>The open tabs in the order shown.</summary>
/// <param name="Tabs">One entry per tab.</param>
/// <param name="ActiveRepoId">The tab shown, if any.</param>
public sealed record TabsRequest([property: MaxLength(500)] IReadOnlyList<TabEntry> Tabs, string? ActiveRepoId);

/// <summary>A tab and the view it shows.</summary>
/// <param name="RepoId">Id of the open repository.</param>
/// <param name="View">The route below <c>/repo/{id}/</c>, with its query.</param>
public sealed record TabEntry(string RepoId, [property: MaxLength(4096)] string? View);
