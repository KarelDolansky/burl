using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Burl.Host.GitHub;

namespace Burl.Host.Tests.GitHub;

/// <summary>Stands in for github.com: the device flow, token renewal and the signed-in user.</summary>
internal sealed class FakeGitHub(TimeProvider time) : HttpMessageHandler
{
    public const string DeviceCode = "device-code-1";
    public const string UserCode = "WDJB-MJHT";

    private readonly ConcurrentQueue<string> _tokenAnswers = new();

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    /// <summary>Tokens github.com accepts, with the login each belongs to.</summary>
    public ConcurrentDictionary<string, string> Users { get; } = new();

    public string DeviceCodeAnswer { get; set; } =
        $$"""{"device_code":"{{DeviceCode}}","user_code":"{{UserCode}}","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}""";

    public bool Offline { get; set; }

    /// <summary>Called when the token endpoint is asked, before the answer.</summary>
    public Action? TokenRequested { get; set; }

    /// <summary>Answers a GraphQL request whose token is one of <see cref="Users"/>; <c>{"data":{}}</c> without it.</summary>
    public Func<RecordedRequest, HttpResponseMessage>? GraphQl { get; set; }

    /// <summary>Answers of the token endpoint in order; <c>authorization_pending</c> once they run out.</summary>
    public void AnswerToken(params string[] answers)
    {
        foreach (var answer in answers)
        {
            _tokenAnswers.Enqueue(answer);
        }
    }

    public static string Token(string accessToken, int expiresIn = 0, string? refreshToken = null, int refreshExpiresIn = 0) =>
        refreshToken is null
            ? $$"""{"access_token":"{{accessToken}}","token_type":"bearer","scope":""}"""
            : $$"""{"access_token":"{{accessToken}}","expires_in":{{expiresIn}},"refresh_token":"{{refreshToken}}","refresh_token_expires_in":{{refreshExpiresIn}},"token_type":"bearer","scope":""}""";

    public static string Error(string error, int? interval = null) =>
        interval is null ? $$"""{"error":"{{error}}"}""" : $$"""{"error":"{{error}}","interval":{{interval}}}""";

    public IReadOnlyList<RecordedRequest> To(Uri uri) => [.. Requests.Where(request => request.Uri == uri)];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(
            request.Method,
            request.RequestUri!,
            request.Headers.ToDictionary(header => header.Key, header => string.Join(", ", header.Value), StringComparer.OrdinalIgnoreCase),
            body,
            time.GetUtcNow());
        Requests.Enqueue(recorded);

        if (Offline)
        {
            throw new HttpRequestException("No route to host.");
        }

        if (request.RequestUri == GitHubAuthClient.DeviceCodeUri)
        {
            return Json(DeviceCodeAnswer);
        }

        if (request.RequestUri == GitHubAuthClient.AccessTokenUri)
        {
            TokenRequested?.Invoke();
            return Json(_tokenAnswers.TryDequeue(out var answer) ? answer : Error("authorization_pending"));
        }

        if (request.RequestUri == GitHubGraphQlClient.Endpoint)
        {
            var token = request.Headers.Authorization?.Parameter;
            return token is null || !Users.ContainsKey(token)
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"message":"Bad credentials"}""") }
                : GraphQl?.Invoke(recorded) ?? Json("""{"data":{}}""");
        }

        if (request.RequestUri == GitHubAuthClient.UserUri)
        {
            var token = request.Headers.Authorization?.Parameter;
            return token is not null && Users.TryGetValue(token, out var login)
                ? Json($$"""{"login":"{{login}}","id":1}""")
                : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"message":"Bad credentials"}""") };
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string Body, DateTimeOffset At)
{
    public IReadOnlyDictionary<string, string> Form =>
        Body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));
}

internal sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
        var http = new HttpClient(handler, disposeHandler: false);
        GitHubAuthClient.Configure(http, TimeSpan.FromSeconds(30));
        return http;
    }
}

internal sealed class FakeCliToken : IGitHubCliToken
{
    public string? Token { get; set; }

    public bool IsInstalled { get; set; } = true;

    public int Reads { get; private set; }

    public Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(Token);
    }
}

internal sealed class FailingTokenStore : ITokenStore
{
    public bool IsPersistent => true;

    public Task<string?> ReadAsync(CancellationToken cancellationToken) => throw Failure();

    public Task WriteAsync(string token, CancellationToken cancellationToken) => throw Failure();

    public Task DeleteAsync(CancellationToken cancellationToken) => throw Failure();

    private static TokenStoreUnavailableException Failure() => new("The keyring is locked.");
}
