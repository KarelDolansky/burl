using Burl.Host.GitHub;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.GitHub;

internal static class GitHubAccountEndpoints
{
    public static IEndpointRouteBuilder MapGitHubAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/github").WithTags("GitHub");

        group.MapGet("/account", GetAccountAsync)
            .WithName("GetGitHubAccount")
            .WithDescription("The github.com account Burl reads with: its own sign-in, else the GitHub CLI's. 502 github-unreachable when the token cannot be checked.");

        group.MapDelete("/account", SignOutAsync)
            .WithName("SignOutOfGitHub")
            .WithDescription("Forgets Burl's sign-in and stops using the GitHub CLI's. 503 credential-store-unavailable when the stored token could not be deleted.");

        group.MapPut("/account/cli-sign-in", async (GitHubAccount account, CancellationToken cancellationToken) =>
            {
                await account.UseCliSignInAsync(cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("UseGitHubCliSignIn")
            .WithDescription("Uses the GitHub CLI's sign-in again whenever Burl has none of its own.");

        group.MapPost("/sign-in", StartSignInAsync)
            .WithName("StartGitHubSignIn")
            .WithDescription("Starts a device-flow sign-in: the user enters the returned code on the returned page. 409 github-sign-in-unavailable without a configured GitHub App; 502 github-unreachable.");

        group.MapGet("/sign-in", Results<Ok<GitHubSignInProgress>, ProblemHttpResult> (GitHubAccount account) =>
                account.SignInProgress is { } progress
                    ? TypedResults.Ok(progress)
                    : TypedResults.Problem(
                        statusCode: StatusCodes.Status404NotFound,
                        title: "No sign-in",
                        detail: "No GitHub sign-in was started.",
                        type: ProblemTypes.Base + "no-github-sign-in"))
            .WithName("GetGitHubSignIn")
            .WithDescription("How far the last device-flow sign-in got. 404 no-github-sign-in when none was started.");

        group.MapDelete("/sign-in", (GitHubAccount account) =>
            {
                account.CancelSignIn();
                return TypedResults.NoContent();
            })
            .WithName("CancelGitHubSignIn")
            .WithDescription("Stops waiting for the device-flow sign-in.");

        return app;
    }

    private static async Task<Results<Ok<GitHubAccountStatus>, ProblemHttpResult>> GetAccountAsync(GitHubAccount account, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.Ok(await account.GetStatusAsync(cancellationToken));
        }
        catch (GitHubUnreachableException e)
        {
            return Unreachable(e);
        }
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SignOutAsync(GitHubAccount account, CancellationToken cancellationToken)
    {
        try
        {
            await account.SignOutAsync(cancellationToken);
            return TypedResults.NoContent();
        }
        catch (TokenStoreUnavailableException e)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Credential store unavailable",
                detail: e.Message,
                type: ProblemTypes.Base + "credential-store-unavailable");
        }
    }

    private static async Task<Results<Ok<GitHubSignInProgress>, ProblemHttpResult>> StartSignInAsync(GitHubAccount account, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.Ok(await account.StartSignInAsync(cancellationToken));
        }
        catch (GitHubSignInUnavailableException e)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Sign-in unavailable",
                detail: e.Message,
                type: ProblemTypes.Base + "github-sign-in-unavailable");
        }
        catch (GitHubUnreachableException e)
        {
            return Unreachable(e);
        }
    }

    private static ProblemHttpResult Unreachable(GitHubUnreachableException e) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status502BadGateway,
            title: "GitHub unreachable",
            detail: e.Message,
            type: ProblemTypes.Base + "github-unreachable");
}
