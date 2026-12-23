using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Host.Cli;
using Burl.Host.Features.Settings;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Burl.Host.Tests.Features;

public sealed class DifftoolEndpointsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("burl-difftool-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task The_two_files_of_the_launch_are_compared()
    {
        await using var host = await StartAsync();
        using var client = host.CreateAuthenticatedClient();

        using var response = await client.GetAsync("/api/difftool", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = body.RootElement;
        root.GetProperty("title").GetString().ShouldBe("src/app.txt");
        root.GetProperty("old").GetProperty("text").GetString().ShouldBe("one\ntwo\n");
        root.GetProperty("current").GetProperty("kind").GetString().ShouldBe(nameof(ContentKind.Text));
        var hunk = root.GetProperty("hunks").EnumerateArray().ShouldHaveSingleItem();
        hunk.GetProperty("oldStart").GetInt32().ShouldBe(2);
        hunk.GetProperty("newCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task The_start_page_is_the_comparison()
    {
        await using var host = await StartAsync();
        using var client = host.CreateClient();

        using var response = await client.GetAsync($"/auth?token={host.Token}", Ct);

        response.Headers.Location!.OriginalString.ShouldBe("/difftool");
    }

    [Fact]
    public async Task Closing_ends_the_application()
    {
        await using var host = await StartAsync();
        using var client = host.CreateAuthenticatedClient();

        using var response = await client.PostAsync("/api/difftool/close", null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task Changed_preferences_are_not_saved_over_those_of_a_running_Burl()
    {
        await using var host = await StartAsync();
        using var client = host.CreateAuthenticatedClient();
        var preferences = new Preferences { Whitespace = WhitespaceMode.IgnoreAll };

        using var saved = await client.PutAsJsonAsync("/api/settings/preferences", preferences, JsonOptions, Ct);

        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.Services.GetRequiredService<SettingsStore>().GetAsync(Ct)).Preferences.Whitespace.ShouldBe(WhitespaceMode.IgnoreAll);
        File.Exists(host.Services.GetRequiredService<AppPaths>().SettingsFile).ShouldBeFalse();
    }

    [Fact]
    public async Task Without_burl_difftool_there_is_nothing_to_compare_or_close()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();

        using var files = await client.GetAsync("/api/difftool", Ct);
        using var close = await client.PostAsync("/api/difftool/close", null, Ct);

        files.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        close.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private Task<TestBurlHost> StartAsync() =>
        TestBurlHost.StartAsync(difftool: new DifftoolCommand(Write("old.txt", "one\ntwo\n"), Write("new.txt", "one\n2\n"), "src/app.txt", "Old", "New"));

    private string Write(string name, string content)
    {
        var file = Path.Combine(_directory, name);
        File.WriteAllText(file, content);
        return file;
    }
}
