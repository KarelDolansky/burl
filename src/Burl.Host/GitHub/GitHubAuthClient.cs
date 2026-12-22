using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Burl.Host.GitHub;

/// <summary>github.com cannot be reached, or answered with an unexpected failure.</summary>
public sealed class GitHubUnreachableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>github.com refused the token: it was revoked or has expired.</summary>
public sealed class GitHubUnauthorizedException() : Exception("GitHub refused the token.");

/// <summary>A device code waiting for the user to enter <see cref="UserCode"/> on <see cref="VerificationUri"/>.</summary>
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, Uri VerificationUri, TimeSpan ExpiresIn, TimeSpan Interval);

/// <summary>One answer while waiting for the user: a credential, or the OAuth error code (<c>authorization_pending</c>, <c>slow_down</c>, ...).</summary>
public sealed record DeviceTokenPoll(GitHubCredential? Credential, string? Error, TimeSpan? Interval);

/// <summary>The OAuth device flow and the signed-in user on github.com, with a generic User-Agent and nothing about the user sent.</summary>
public sealed class GitHubAuthClient(IHttpClientFactory httpClients, TimeProvider time)
{
    public const string HttpClientName = "GitHub";

    public static readonly Uri DeviceCodeUri = new("https://github.com/login/device/code");
    public static readonly Uri AccessTokenUri = new("https://github.com/login/oauth/access_token");
    public static readonly Uri UserUri = new("https://api.github.com/user");

    /// <summary>The interval GitHub asks for when its answer names none.</summary>
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    public static void Configure(HttpClient http, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Timeout = timeout;
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Burl", null));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    /// <exception cref="GitHubUnreachableException">No answer, or GitHub refused the client id.</exception>
    public async Task<DeviceAuthorization> RequestDeviceCodeAsync(string clientId, CancellationToken cancellationToken)
    {
        var answer = await PostAsync<DeviceCodeAnswer>(DeviceCodeUri, [new("client_id", clientId)], cancellationToken);
        if (answer is not { DeviceCode: { } deviceCode, UserCode: { } userCode, VerificationUri: { } verificationUri }
            || !Uri.TryCreate(verificationUri, UriKind.Absolute, out var verification)
            || verification.Scheme != Uri.UriSchemeHttps)
        {
            throw new GitHubUnreachableException(answer?.ErrorDescription ?? answer?.Error ?? "GitHub did not return a device code.");
        }

        return new DeviceAuthorization(deviceCode, userCode, verification, TimeSpan.FromSeconds(answer.ExpiresIn), Seconds(answer.Interval) ?? DefaultInterval);
    }

    /// <exception cref="GitHubUnreachableException">No answer.</exception>
    public async Task<DeviceTokenPoll> PollAsync(string clientId, string deviceCode, CancellationToken cancellationToken)
    {
        var answer = await PostAsync<TokenAnswer>(
            AccessTokenUri,
            [new("client_id", clientId), new("device_code", deviceCode), new("grant_type", "urn:ietf:params:oauth:grant-type:device_code")],
            cancellationToken);
        return new DeviceTokenPoll(CredentialOf(answer), answer?.Error, Seconds(answer?.Interval));
    }

    /// <returns>A new credential, or <see langword="null"/> when GitHub no longer accepts the refresh token.</returns>
    /// <exception cref="GitHubUnreachableException">No answer, or a refusal that says nothing about the refresh token.</exception>
    public async Task<GitHubCredential?> RenewAsync(string clientId, string refreshToken, CancellationToken cancellationToken)
    {
        var answer = await PostAsync<TokenAnswer>(
            AccessTokenUri,
            [new("client_id", clientId), new("grant_type", "refresh_token"), new("refresh_token", refreshToken)],
            cancellationToken);
        return CredentialOf(answer)
            ?? (answer?.Error == "bad_refresh_token"
                ? null
                : throw new GitHubUnreachableException($"GitHub did not renew the sign-in ({answer?.Error ?? "no token returned"})."));
    }

    /// <returns>The login of the user the token belongs to.</returns>
    /// <exception cref="GitHubUnauthorizedException">The token was refused.</exception>
    /// <exception cref="GitHubUnreachableException">No answer.</exception>
    public async Task<string> GetLoginAsync(string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UserUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GitHubUnauthorizedException();
        }

        var user = await ReadAsync<UserAnswer>(response, cancellationToken);
        return user?.Login is { Length: > 0 } login ? login : throw new GitHubUnreachableException("GitHub did not return the signed-in user.");
    }

    private async Task<T?> PostAsync<T>(Uri uri, KeyValuePair<string, string>[] form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new FormUrlEncodedContent(form) };
        using var response = await SendAsync(request, cancellationToken);
        return await ReadAsync<T>(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var http = httpClients.CreateClient(HttpClientName);
            return await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException e)
        {
            throw new GitHubUnreachableException("GitHub cannot be reached.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GitHubUnreachableException("GitHub did not answer in time.", e);
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubUnreachableException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new GitHubUnreachableException("GitHub returned an answer Burl does not understand.", e);
        }
    }

    private GitHubCredential? CredentialOf(TokenAnswer? answer)
    {
        if (answer?.AccessToken is not { Length: > 0 } accessToken)
        {
            return null;
        }

        var now = time.GetUtcNow();
        return new GitHubCredential(
            accessToken,
            answer.ExpiresIn > 0 ? now.AddSeconds(answer.ExpiresIn) : null,
            answer.RefreshToken is { Length: > 0 } refreshToken ? refreshToken : null,
            answer.RefreshTokenExpiresIn > 0 ? now.AddSeconds(answer.RefreshTokenExpiresIn) : null);
    }

    private static TimeSpan? Seconds(int? seconds) => seconds > 0 ? TimeSpan.FromSeconds(seconds.Value) : null;

    private sealed record DeviceCodeAnswer(
        [property: JsonPropertyName("device_code")] string? DeviceCode,
        [property: JsonPropertyName("user_code")] string? UserCode,
        [property: JsonPropertyName("verification_uri")] string? VerificationUri,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("interval")] int? Interval,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);

    private sealed record TokenAnswer(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("refresh_token_expires_in")] int RefreshTokenExpiresIn,
        [property: JsonPropertyName("interval")] int? Interval,
        [property: JsonPropertyName("error")] string? Error);

    private sealed record UserAnswer([property: JsonPropertyName("login")] string? Login);
}
