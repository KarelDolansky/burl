using System.Text.Json;

namespace Burl.Host.GitHub;

/// <summary>A user access token from the device flow and what renews it; kept in the <see cref="ITokenStore"/> as JSON.</summary>
/// <param name="AccessToken">Sent to the GitHub API.</param>
/// <param name="ExpiresAt">When the access token stops working; null when it does not expire.</param>
/// <param name="RefreshToken">Gets a new access token after it expired; null when the token does not expire.</param>
/// <param name="RefreshExpiresAt">When the refresh token stops working.</param>
public sealed record GitHubCredential(string AccessToken, DateTimeOffset? ExpiresAt, string? RefreshToken, DateTimeOffset? RefreshExpiresAt)
{
    /// <summary>Renewed this long before it expires, so a request does not fail on the way.</summary>
    public static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(2);

    public bool NeedsRenewal(DateTimeOffset now) => ExpiresAt is { } expiresAt && now >= expiresAt - RenewalMargin;

    public bool CanRenew(DateTimeOffset now) => RefreshToken is not null && (RefreshExpiresAt is not { } until || now < until);

    public string Serialize() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <returns><see langword="null"/> when the stored text is not a credential, for example written by a later version.</returns>
    public static GitHubCredential? Deserialize(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<GitHubCredential>(text, JsonSerializerOptions.Web) is { AccessToken.Length: > 0 } credential ? credential : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
