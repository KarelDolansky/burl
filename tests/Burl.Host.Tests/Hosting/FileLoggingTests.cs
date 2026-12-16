using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Hosting;

public sealed class FileLoggingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_app_logs_to_its_own_file_and_closes_it_when_disposed()
    {
        var first = await TestBurlHost.StartAsync(deleteStateDirectory: false);
        var second = await TestBurlHost.StartAsync(deleteStateDirectory: false);
        var firstLogs = first.Services.GetRequiredService<AppPaths>().LogDirectory;
        var secondLogs = second.Services.GetRequiredService<AppPaths>().LogDirectory;

        try
        {
            // A rejected Host header is logged with the header value: a marker per app.
            await SendWithHostAsync(first, "first.example.com");
            await SendWithHostAsync(second, "second.example.com");
            await second.DisposeAsync();
            await first.DisposeAsync();

            var firstLog = await ReadExclusivelyAsync(firstLogs);
            var secondLog = await ReadExclusivelyAsync(secondLogs);
            firstLog.ShouldContain("first.example.com");
            firstLog.ShouldNotContain("second.example.com");
            secondLog.ShouldContain("second.example.com");
            secondLog.ShouldNotContain("first.example.com");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(firstLogs)!, recursive: true);
            Directory.Delete(Path.GetDirectoryName(secondLogs)!, recursive: true);
        }
    }

    private static async Task SendWithHostAsync(TestBurlHost host, string hostHeader)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/app/info");
        request.Headers.Host = hostHeader;
        using var response = await client.SendAsync(request, Ct);
    }

    /// <summary>An exclusive open fails while a logger still holds the file.</summary>
    private static async Task<string> ReadExclusivelyAsync(string logDirectory)
    {
        var file = Directory.GetFiles(logDirectory, "burl-*.log").ShouldHaveSingleItem();
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Ct);
    }
}
