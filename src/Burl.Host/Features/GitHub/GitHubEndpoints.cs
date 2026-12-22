using Burl.Core.GitHub;
using Burl.Core.Remotes;
using Burl.Core.Repositories;

namespace Burl.Host.Features.GitHub;

internal static class GitHubEndpoints
{
    public static IEndpointRouteBuilder MapGitHubEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/repos/{repoId}").WithTags("GitHub")
            .MapGet("/github", GetAsync)
            .WithName("GetGitHubRepository")
            .WithDescription("The repository on github.com that origin, or else the first remote on github.com, points to; null when no remote does.");

        return app.MapGitHubAccountEndpoints();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<GitHubResponse> GetAsync(string repoId, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        var remotes = await RemoteService.ListAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
        return new GitHubResponse(GitHubRepository.Of(remotes) is { } gitHub ? GitHubRepositoryInfo.From(gitHub) : null);
    }
}

/// <summary>The GitHub side of a repository.</summary>
/// <param name="Repository">The repository on github.com; null when no remote points to github.com.</param>
public sealed record GitHubResponse(GitHubRepositoryInfo? Repository);

/// <summary>A repository on github.com.</summary>
/// <param name="Remote">The remote that points to it.</param>
/// <param name="Owner">The user or organization that owns it.</param>
/// <param name="Name">Its name.</param>
/// <param name="Url">Its page.</param>
public sealed record GitHubRepositoryInfo(string Remote, string Owner, string Name, Uri Url)
{
    internal static GitHubRepositoryInfo From(GitHubRepository repository) =>
        new(repository.Remote, repository.Owner, repository.Name, repository.WebUrl);
}
