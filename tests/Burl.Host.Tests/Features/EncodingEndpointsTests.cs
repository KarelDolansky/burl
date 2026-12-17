using System.Net.Http.Json;
using Burl.Core.Content;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;

namespace Burl.Host.Tests.Features;

public sealed class EncodingEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lists_the_encodings_with_the_configured_fallback_marked()
    {
        var configDirectory = Directory.CreateTempSubdirectory("burl-encodings-").FullName;
        try
        {
            await using var host = await TestBurlHost.StartAsync(new Dictionary<string, string?>
            {
                [AppPaths.ConfigDirectoryKey] = configDirectory,
                [$"{ContentOptions.SectionName}:{nameof(ContentOptions.FallbackEncoding)}"] = "windows-1250",
            });
            using var client = host.CreateAuthenticatedClient();

            var choices = await client.GetFromJsonAsync<List<EncodingChoice>>("/api/encodings", Ct);

            choices.ShouldNotBeNull();
            choices[0].Name.ShouldBe("utf-8");
            choices.Where(choice => choice.IsFallback).Select(choice => choice.Name).ShouldBe(["windows-1250"]);
        }
        finally
        {
            Directory.Delete(configDirectory, recursive: true);
        }
    }
}
