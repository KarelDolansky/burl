namespace Burl.Host.GitHub;

/// <summary>The token the GitHub CLI (<c>gh</c>) is signed in with, so a user of <c>gh</c> needs no second sign-in.</summary>
public interface IGitHubCliToken
{
    bool IsInstalled { get; }

    /// <returns>The token, or <see langword="null"/> when <c>gh</c> is missing or not signed in to github.com.</returns>
    Task<string?> ReadAsync(CancellationToken cancellationToken);
}

internal sealed partial class GitHubCliToken(IToolRunner tools, ILogger<GitHubCliToken> logger) : IGitHubCliToken
{
    public const string Program = "gh";

    public bool IsInstalled => tools.IsAvailable(Program);

    public async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await tools.RunAsync(Program, ["auth", "token", "--hostname", Core.GitHub.GitHubRepository.Host], input: null, cancellationToken);
            var token = result.Output.Trim();
            return result.ExitCode == 0 && token.Length > 0 ? token : null;
        }
        catch (ToolUnavailableException)
        {
            return null;
        }
        catch (TimeoutException e)
        {
            LogTimedOut(logger, e);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GitHub CLI did not return its token")]
    private static partial void LogTimedOut(ILogger logger, Exception exception);
}
