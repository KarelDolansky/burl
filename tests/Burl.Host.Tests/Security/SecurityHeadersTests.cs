using System.Net;
using Burl.Host.Tests.Infrastructure;

namespace Burl.Host.Tests.Security;

public sealed class SecurityHeadersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/app/info", HttpStatusCode.OK)]
    [InlineData("/api/repos/unknown/status", HttpStatusCode.NotFound)]
    [InlineData("/auth?token=wrong", HttpStatusCode.Unauthorized)]
    public async Task Every_response_forbids_foreign_content_frames_and_use_by_other_pages(string path, HttpStatusCode status)
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();

        using var response = await client.GetAsync(path, Ct);

        response.StatusCode.ShouldBe(status);
        var policy = response.Headers.GetValues("Content-Security-Policy").ShouldHaveSingleItem();
        policy.ShouldContain("default-src 'none'");
        policy.ShouldContain("frame-ancestors 'none'");
        response.Headers.GetValues("Cross-Origin-Resource-Policy").ShouldBe(["same-origin"]);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }
}
