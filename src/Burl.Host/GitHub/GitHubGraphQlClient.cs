using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Burl.Host.GitHub;

/// <summary>GitHub's rate limit is used up; Burl sends nothing more until <see cref="Until"/>.</summary>
public sealed class GitHubRateLimitedException(DateTimeOffset until)
    : Exception($"GitHub's rate limit is reached until {until.ToString("u", CultureInfo.InvariantCulture)}.")
{
    public DateTimeOffset Until { get; } = until;
}

/// <summary>GitHub answered the query with errors and no data.</summary>
public sealed class GitHubQueryException(string message) : Exception(message);

/// <summary>
/// The GitHub GraphQL API. Respects the rate limits: once GitHub reports the limit used up, or asks to wait
/// (<c>Retry-After</c>), every query fails at once until the reset instead of being sent.
/// </summary>
public sealed class GitHubGraphQlClient(IHttpClientFactory httpClients, TimeProvider time)
{
    public static readonly Uri Endpoint = new("https://api.github.com/graphql");

    /// <summary>How long to wait when GitHub reports a limit without saying until when.</summary>
    private static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(1);

    private long _blockedUntilTicks;

    /// <returns>The <c>data</c> of the answer; parts GitHub could not resolve are null.</returns>
    /// <exception cref="GitHubUnauthorizedException">The token was refused.</exception>
    /// <exception cref="GitHubRateLimitedException">The rate limit is used up.</exception>
    /// <exception cref="GitHubQueryException">GitHub answered with errors only.</exception>
    /// <exception cref="GitHubUnreachableException">No answer.</exception>
    public async Task<JsonElement> QueryAsync(string token, string query, IReadOnlyDictionary<string, object> variables, CancellationToken cancellationToken)
    {
        var blockedUntil = new DateTimeOffset(Interlocked.Read(ref _blockedUntilTicks), TimeSpan.Zero);
        if (blockedUntil > time.GetUtcNow())
        {
            throw new GitHubRateLimitedException(blockedUntil);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(new { query, variables }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GitHubUnauthorizedException();
        }

        var reset = Reset(response);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests && (RetryAfter(response) ?? (Remaining(response) == 0 ? reset : null)) is { } until)
        {
            throw Block(until);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubUnreachableException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        if (Remaining(response) == 0 && reset is { } limitReset)
        {
            Block(limitReset);
        }

        using var answer = await ReadAsync(response, cancellationToken);
        var root = answer.RootElement;
        var errors = root.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array ? list : default;
        if (errors.ValueKind == JsonValueKind.Array && errors.EnumerateArray().Any(error => Type(error) == "RATE_LIMITED"))
        {
            throw Block(reset ?? time.GetUtcNow() + DefaultWait);
        }

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            var message = errors.ValueKind == JsonValueKind.Array
                ? errors.EnumerateArray().Select(error => error.TryGetProperty("message", out var text) ? text.GetString() : null).FirstOrDefault(text => text is not null)
                : null;
            throw new GitHubQueryException(message ?? "GitHub returned no data.");
        }

        return data.Clone();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var http = httpClients.CreateClient(GitHubAuthClient.HttpClientName);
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

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException e)
        {
            throw new GitHubUnreachableException("GitHub returned an answer Burl does not understand.", e);
        }
    }

    private GitHubRateLimitedException Block(DateTimeOffset until)
    {
        long current;
        do
        {
            current = Interlocked.Read(ref _blockedUntilTicks);
        }
        while (until.UtcTicks > current && Interlocked.CompareExchange(ref _blockedUntilTicks, until.UtcTicks, current) != current);

        return new GitHubRateLimitedException(until);
    }

    private static string? Type(JsonElement error) =>
        error.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;

    private static long? Remaining(HttpResponseMessage response) => Header(response, "x-ratelimit-remaining");

    private static DateTimeOffset? Reset(HttpResponseMessage response) =>
        Header(response, "x-ratelimit-reset") is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private DateTimeOffset? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => time.GetUtcNow() + delta,
        { Date: { } date } => date,
        _ => null,
    };

    private static long? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
