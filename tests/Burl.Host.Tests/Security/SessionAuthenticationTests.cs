using System.Net;
using System.Net.Http.Json;
using Burl.Host.Features.App;
using Burl.Host.Security;
using Burl.Host.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Security;

public sealed class SessionAuthenticationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/app/info")]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/openapi/v1.json")]
    public async Task Request_without_token_is_rejected_with_401(string path)
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Request_with_wrong_token_is_rejected_with_401()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(SessionAuthenticationHandler.HeaderName, "not-the-token");

        using var response = await client.GetAsync("/api/app/info", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Request_with_token_header_is_served()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();

        var info = await client.GetFromJsonAsync<AppInfoResponse>("/api/app/info", Ct);

        info.ShouldNotBeNull();
        info.Version.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Auth_endpoint_exchanges_a_valid_token_for_an_http_only_strict_cookie()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateClient();

        using var response = await client.GetAsync($"/auth?token={host.Token}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri("/", UriKind.Relative));
        var setCookie = response.Headers.GetValues("Set-Cookie").ShouldHaveSingleItem();
        setCookie.ShouldStartWith($"{host.CookieName}={host.Token};", Case.Sensitive);
        setCookie.ShouldContain("httponly");
        setCookie.ShouldContain("samesite=strict");
        setCookie.ShouldContain("path=/");
    }

    [Fact]
    public async Task Session_cookie_authenticates_requests()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{host.CookieName}={host.Token}");

        using var response = await client.GetAsync("/api/app/info", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?token=")]
    [InlineData("?token=wrong")]
    public async Task Auth_endpoint_rejects_a_missing_or_wrong_token(string query)
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateClient();

        using var response = await client.GetAsync($"/auth{query}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task Unknown_api_route_returns_404_not_the_spa()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();

        using var response = await client.GetAsync("/api/does-not-exist", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_fallback_for_unknown_api_routes_matches_only_below_api()
    {
        await using var host = await TestBurlHost.StartAsync();

        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

        routes.ShouldContain(route => route.Order == int.MaxValue && route.RoutePattern.RawText == "/api/{**path}");
    }
}
