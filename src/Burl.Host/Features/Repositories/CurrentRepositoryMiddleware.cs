using Burl.Core.Repositories;

namespace Burl.Host.Features.Repositories;

/// <summary>The endpoint also works while the repository is missing or cannot be opened, because it does not read it.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class WorksWithoutRepositoryAttribute : Attribute;

/// <summary>
/// Before a request about a repository runs git, opens the repository again if its config changed or another repository
/// took its place, so that the trust decision always belongs to what git is about to read. A repository on a server is
/// checked by its polling watcher instead: here it would cost every request a connection.
/// </summary>
internal sealed class CurrentRepositoryMiddleware(RequestDelegate next, RepositoryRegistry registry)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetEndpoint()?.Metadata.GetMetadata<WorksWithoutRepositoryAttribute>() is null
            && context.GetRouteValue("repoId") is string repoId
            && !registry.Get(repoId).IsRemote)
        {
            await registry.GetCurrentAsync(repoId, context.RequestAborted);
        }

        await next(context);
    }
}
