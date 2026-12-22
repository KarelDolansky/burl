using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Burl.Host.GitHub;

/// <summary>How Burl signs in to github.com (plan 10).</summary>
internal sealed class GitHubOptions
{
    public const string SectionName = "Burl:GitHub";

    /// <summary>Off: Burl never contacts github.com, runs the GitHub CLI or reads the credential store.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Client id of the GitHub App Burl signs in through, with the device flow enabled. Without it Burl uses only the
    /// sign-in of the GitHub CLI.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>Time limit of one request to github.com.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

internal sealed partial class GitHubOptionsValidator : IValidateOptions<GitHubOptions>
{
    public ValidateOptionsResult Validate(string? name, GitHubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.ClientId is { } clientId && !ClientIdPattern().IsMatch(clientId))
        {
            return ValidateOptionsResult.Fail($"{GitHubOptions.SectionName}:ClientId must be a GitHub client id (letters, digits, '.', '_', '-'), got '{clientId}'.");
        }

        return options.RequestTimeout < TimeSpan.FromSeconds(1)
            ? ValidateOptionsResult.Fail($"{GitHubOptions.SectionName}:RequestTimeout must be at least one second, got {options.RequestTimeout}.")
            : ValidateOptionsResult.Success;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex ClientIdPattern();
}
