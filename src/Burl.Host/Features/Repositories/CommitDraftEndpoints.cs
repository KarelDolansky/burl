using Burl.Core.Repositories;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>The commit message being written, kept by Burl and not in the repository.</summary>
internal static class CommitDraftEndpoints
{
    public static IEndpointRouteBuilder MapCommitDraftEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}/commit-draft").WithTags("Changes");

        repo.MapGet("/", (string repoId, RepositoryRegistry registry, CommitDraftStore store, CancellationToken cancellationToken) =>
                store.GetAsync(registry.Get(repoId).Location, cancellationToken))
            .WithName("GetCommitDraft")
            .WithDescription("The commit message being written in this working tree, and the commit it amends, as they were saved last; also after a restart of Burl.");

        repo.MapPut("/", SaveAsync)
            .WithName("SaveCommitDraft")
            .WithDescription("Saves the commit message being written for a restart of Burl; one without a message and an amendment removes what is saved.");

        return app;
    }

    private static async Task<NoContent> SaveAsync(
        string repoId,
        CommitDraft draft,
        RepositoryRegistry registry,
        CommitDraftStore store,
        CancellationToken cancellationToken)
    {
        await store.SaveAsync(registry.Get(repoId).Location, draft, cancellationToken);
        return TypedResults.NoContent();
    }
}
