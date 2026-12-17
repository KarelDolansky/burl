using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.Updates;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features.Updates;

public sealed class UpdateEndpointsTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_development_build_reports_that_it_does_not_update()
    {
        await using var host = await TestBurlHost.StartAsync();
        using var client = host.CreateAuthenticatedClient();

        var status = await client.GetFromJsonAsync<UpdateStatus>("/api/app/update", Json, Ct);
        using var check = await client.PostAsync("/api/app/update/check", null, Ct);
        using var restart = await client.PostAsync("/api/app/update/restart", null, Ct);

        status.ShouldBe(new UpdateStatus(Supported: false, CurrentVersion: null, AvailableVersion: null, UpdatePhase.Idle, DownloadProgress: null, Error: null));
        (await check.Content.ReadFromJsonAsync<UpdateStatus>(Json, Ct))!.Supported.ShouldBeFalse();
        restart.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await restart.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/no-update");
    }

    [Fact]
    public async Task A_found_update_can_be_installed()
    {
        var updater = new FakeAppUpdater { Available = "1.1.0" };
        await using var host = await TestBurlHost.StartAsync(services: services => services.AddSingleton<IAppUpdater>(updater));
        using var client = host.CreateAuthenticatedClient();

        using var check = await client.PostAsync("/api/app/update/check", null, Ct);
        using var restart = await client.PostAsync("/api/app/update/restart", null, Ct);
        await updater.DownloadStarted.Task.WaitAsync(Ct);

        (await check.Content.ReadFromJsonAsync<UpdateStatus>(Json, Ct))!.AvailableVersion.ShouldBe("1.1.0");
        restart.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await client.GetFromJsonAsync<UpdateStatus>("/api/app/update", Json, Ct))!.Phase.ShouldBe(UpdatePhase.Downloading);
    }

    [Fact]
    public async Task Update_options_are_validated_at_startup()
    {
        var start = TestBurlHost.StartAsync(new Dictionary<string, string?>
        {
            [$"{UpdateOptions.SectionName}:RepositoryUrl"] = "http://example.com/releases",
        });

        var error = await Should.ThrowAsync<Microsoft.Extensions.Options.OptionsValidationException>(start);
        error.Message.ShouldContain("RepositoryUrl");
    }
}
