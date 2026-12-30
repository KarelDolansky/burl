using Burl.Core.GitSettings;
using Burl.Core.Repositories;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Settings;

/// <summary>Shows and changes the settings of git, for all repositories or for one.</summary>
internal static class GitSettingsEndpoints
{
    private const string Refusals =
        "Only settings on Burl's list, all of them or none; without a value the setting is taken out of the file. Only that is different in the file afterwards, and the earlier file is kept for a while. "
        + "400 for a value that git does not take. 409 git-setting-not-changed when something else would change too, an included file overrides it, the file has the key more than once, or another program or a running write is in the way, and nothing is done. "
        + "409 git-setting-not-checked when git could not read the settings after the change and the earlier file could not come back; the message says where it is.";

    public static IEndpointRouteBuilder MapGitSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var all = app.MapGroup("/api/git-settings").WithTags("GitSettings");

        all.MapGet("/", (GitSettingsService settings, CancellationToken cancellationToken) => settings.ReadAsync(cancellationToken))
            .WithName("GetGitSettings")
            .WithDescription("The settings of git for all repositories: those that Burl changes, and everything that git reads, without what looks like a secret.");

        all.MapPost("/", ChangeAsync)
            .WithName("ChangeGitSettings")
            .WithDescription("Changes settings in the user's config file. " + Refusals);

        all.MapPost("/undo", UndoAsync)
            .WithName("UndoGitSettings")
            .WithDescription("Brings the user's config file back as it was before a change. 409 git-settings-not-undone when it has changed since or the earlier one is not kept any more, and nothing is done.");

        var repo = app.MapGroup("/api/repos/{repoId}/git-settings").WithTags("GitSettings");

        repo.MapGet("/", (string repoId, RepositoryRegistry registry, GitSettingsService settings, CancellationToken cancellationToken) =>
                settings.ReadAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetRepositoryGitSettings")
            .WithDescription("The settings of git as they hold in the repository, and where each comes from.");

        repo.MapPost("/", (string repoId, ChangeGitSettingsRequest request, RepositoryRegistry registry, GitSettingsService settings, CancellationToken cancellationToken) =>
                settings.ChangeAsync(registry.Get(repoId), request.Changes, cancellationToken))
            .WithName("ChangeRepositoryGitSettings")
            .WithDescription("Changes settings in the config of the repository. " + Refusals + " 409 writes-not-allowed and repository-locked like every write.");

        repo.MapPost("/undo", UndoInRepositoryAsync)
            .WithName("UndoRepositoryGitSettings")
            .WithDescription("Brings the config of the repository back as it was before a change. 409 git-settings-not-undone as for all repositories.");

        return app;
    }

    private static async Task<SettingsChanged> ChangeAsync(ChangeGitSettingsRequest request, GitSettingsService settings, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        var changed = await settings.ChangeAsync(request.Changes, cancellationToken);
        if (changed.Id is not null && request.Changes.Any(change => change.Name == EditableSettingName.DiffAlgorithm))
        {
            registry.ExpireLocal();
        }

        return changed;
    }

    private static async Task<NoContent> UndoAsync(UndoGitSettingsRequest request, GitSettingsService settings, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        await settings.UndoAsync(request.Id, cancellationToken);
        registry.ExpireLocal();
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> UndoInRepositoryAsync(
        string repoId,
        UndoGitSettingsRequest request,
        RepositoryRegistry registry,
        GitSettingsService settings,
        CancellationToken cancellationToken)
    {
        await settings.UndoAsync(registry.Get(repoId), request.Id, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <param name="Changes">The settings with their new values.</param>
public sealed record ChangeGitSettingsRequest(IReadOnlyList<SettingChange> Changes);

/// <param name="Id">The id of the change.</param>
public sealed record UndoGitSettingsRequest(string Id);
