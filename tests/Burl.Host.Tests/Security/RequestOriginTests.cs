using System.Net;
using Burl.Host.Tests.Infrastructure;

namespace Burl.Host.Tests.Security;

public sealed class RequestOriginTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:1")]
    [InlineData("attacker.example.com")]
    [InlineData("attacker.example.com:47123")]
    public async Task Request_with_another_host_header_is_rejected_with_400_even_with_the_token(string hostHeader)
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/app/info");
        request.Headers.Host = hostHeader;

        using var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("http://127.0.0.1:9999")]
    [InlineData("https://127.0.0.1:47123")]
    [InlineData("http://attacker.example.com")]
    [InlineData("null")]
    public async Task Request_from_a_foreign_origin_is_rejected_with_403(string origin)
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/ready");
        request.Headers.Add("Origin", origin);

        using var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Request_from_the_app_origin_is_served()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/ready");
        request.Headers.Add("Origin", $"http://127.0.0.1:{TestBurlHost.Port}");

        using var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Request_from_the_configured_dev_server_origin_is_served()
    {
        await using var host = await TestBurlHost.StartAsync(new Dictionary<string, string?>
        {
            ["Burl:Frontend:DevServerUrl"] = "http://127.0.0.1:5173",
        });
        using var client = host.CreateAuthenticatedClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/app/ready");
        request.Headers.Add("Origin", "http://127.0.0.1:5173");

        using var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}
