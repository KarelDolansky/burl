using Burl.Core.GitHub;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Host.GitHub;

namespace Burl.Host.Features.GitHub;

internal static class GitHubEndpoints
{
    public static IEndpointRouteBuilder MapGitHubEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/repos/{repoId}").WithTags("GitHub");

        group.MapGet("/github", GetAsync)
            .WithName("GetGitHubRepository")
            .WithDescription("The repository on github.com that origin, or else the first remote on github.com, points to; null when no remote does.");

        group.MapPost("/github/checks", GetChecksAsync)
            .WithName("GetCommitChecks")
            .WithDescription($"The checks of up to {GitHubReader.MaxCommits} commits (full ids); commits without checks are left out. "
                + "404 no-github-repository or github-repository-not-accessible; 409 github-not-signed-in; 429 github-rate-limited with until; 502 github-unreachable.");

        group.MapGet("/github/issues/{number:int}", GetIssueAsync)
            .WithName("GetGitHubIssue")
            .WithDescription("The title and state of an issue or pull request. 404 github-issue-not-found; otherwise the problems of GetCommitChecks.");

        return app.MapGitHubAccountEndpoints();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<GitHubResponse> GetAsync(string repoId, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        var gitHub = await FindAsync(registry.Get(repoId), cancellationToken);
        return new GitHubResponse(gitHub is null ? null : GitHubRepositoryInfo.From(gitHub));
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commits.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="reader">Reads github.com.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<CommitChecksResponse> GetChecksAsync(
        string repoId, CommitChecksRequest request, RepositoryRegistry registry, GitHubReader reader, CancellationToken cancellationToken)
    {
        var gitHub = await RequireAsync(registry.Get(repoId), cancellationToken);
        return new CommitChecksResponse(await reader.GetChecksAsync(gitHub, request.Commits, cancellationToken));
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="number">The issue or pull request number.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="reader">Reads github.com.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<GitHubIssue> GetIssueAsync(
        string repoId, int number, RepositoryRegistry registry, GitHubReader reader, CancellationToken cancellationToken)
    {
        var gitHub = await RequireAsync(registry.Get(repoId), cancellationToken);
        return await reader.GetIssueAsync(gitHub, number, cancellationToken);
    }

    private static async Task<GitHubRepository?> FindAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        GitHubRepository.Of(await RemoteService.ListAsync(repository.Runner, repository.CommandDirectory, cancellationToken));

    private static async Task<GitHubRepository> RequireAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await FindAsync(repository, cancellationToken) ?? throw new NoGitHubRepositoryException();
}

/// <summary>No remote of the repository points to github.com.</summary>
public sealed class NoGitHubRepositoryException() : Exception("No remote of the repository points to github.com.");

/// <summary>Commits to read the checks of.</summary>
/// <param name="Commits">Full commit ids.</param>
public sealed record CommitChecksRequest(IReadOnlyList<string> Commits);

/// <summary>The checks of the commits that have any.</summary>
public sealed record CommitChecksResponse(IReadOnlyList<CommitChecks> Commits);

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
