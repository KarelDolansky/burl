using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Files;
using Burl.Host.Features.AppState;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Burl.Host.Tests.Features.AppState;

public sealed class AppStateEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly string _stateDirectory = Directory.CreateTempSubdirectory("burl-app-state-").FullName;
    private readonly TestRepository _first = TestRepository.Create();
    private readonly TestRepository _second = TestRepository.Create();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FakeSsh => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Burl.FakeSsh.exe" : "Burl.FakeSsh");

    private Dictionary<string, string?> Configuration => new()
    {
        [AppPaths.StateDirectoryKey] = _stateDirectory,
        ["Burl:Ssh:Program"] = FakeSsh,
        ["Burl:Ssh:ShareConnections"] = "false",
    };

    public ValueTask InitializeAsync()
    {
        _first.WriteFile("a.txt", "a\n").Commit("Initial");
        _second.WriteFile("b.txt", "b\n").Commit("Initial");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _first.Dispose();
        _second.Dispose();
        TestDirectory.Delete(_stateDirectory);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_new_start_restores_the_tabs_in_order_with_their_views_and_the_active_tab()
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            var second = await OpenAsync(client, _second.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(second, "changes?change=b.txt", null), new TabEntry(first, "changes", null)], first, null));
        });

        await RunSessionAsync(async client =>
        {
            var previous = await client.GetFromJsonAsync<PreviousTabsResponse>("/api/app-state/previous-tabs", Json, Ct);
            previous!.Tabs.Select(tab => tab.Path).ShouldBe([_second.Path, _first.Path]);

            var restored = await RestoreAtStartupAsync(client);

            restored.Skipped.ShouldBeEmpty();
            restored.Tabs.Select(tab => tab.View).ShouldBe(["changes?change=b.txt", "changes"]);
            var open = await client.GetFromJsonAsync<List<RepositoryInfo>>("/api/repos", Json, Ct);
            open.ShouldNotBeNull();
            open.Select(repository => repository.WorkingTree).ShouldBe([_second.Path, _first.Path]);
            restored.ActiveRepoId.ShouldBe(open[1].Id);
            restored.Tabs.Select(tab => tab.RepoId).ShouldBe([open[0].Id, open[1].Id]);
        });
    }

    [Fact]
    public async Task The_last_session_is_restored_at_most_once()
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(first, null, null)], first, null));
        });

        await RunSessionAsync(async client =>
        {
            (await RestoreAtStartupAsync(client)).Tabs.Count.ShouldBe(1);

            (await RestoreAtStartupAsync(client)).Tabs.ShouldBeEmpty();
            (await RestoreAsync(client)).Tabs.ShouldBeEmpty();
            (await client.GetFromJsonAsync<PreviousTabsResponse>("/api/app-state/previous-tabs", Json, Ct))!.Tabs.ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task A_launch_that_opened_a_repository_keeps_the_last_session_for_later()
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(first, null, null)], first, null));
        });

        await RunSessionAsync(async client =>
        {
            await OpenAsync(client, _second.Path);

            (await RestoreAtStartupAsync(client)).Tabs.ShouldBeEmpty();
            (await client.GetFromJsonAsync<PreviousTabsResponse>("/api/app-state/previous-tabs", Json, Ct))!.Tabs
                .Select(tab => tab.Path).ShouldBe([_first.Path]);

            var restored = await RestoreAsync(client);
            restored.Tabs.Count.ShouldBe(1);
            (await client.GetFromJsonAsync<List<RepositoryInfo>>("/api/repos", Json, Ct))!.Count.ShouldBe(2);
        });
    }

    [Fact]
    public async Task A_tab_with_a_damaged_head_is_skipped_with_what_it_can_have_named()
    {
        Assert.SkipUnless(_first.HasRefFiles, "There is nothing to choose.");
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(first, null, null)], first, null));
        });
        TestRepository.DamageFile(Path.Combine(_first.GitDirectory, "HEAD"), ObjectDamage.Zeros);

        await RunSessionAsync(async client =>
        {
            var skipped = (await RestoreAtStartupAsync(client)).Skipped.ShouldHaveSingleItem();
            skipped.Path.ShouldBe(_first.Path);
            skipped.DamagedHead.ShouldNotBeNull().Branch.ShouldBe("main");
        });
    }

    [Fact]
    public async Task A_tab_whose_folder_is_gone_is_skipped()
    {
        var gone = TestRepository.Create();
        gone.WriteFile("c.txt", "c\n").Commit("Initial");
        await RunSessionAsync(async client =>
        {
            var removed = await OpenAsync(client, gone.Path);
            var first = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(removed, null, null), new TabEntry(first, null, null)], removed, null));
        });
        gone.Dispose();

        await RunSessionAsync(async client =>
        {
            var restored = await RestoreAtStartupAsync(client);

            var skipped = restored.Skipped.ShouldHaveSingleItem();
            skipped.Path.ShouldBe(gone.Path);
            skipped.CanRetry.ShouldBeFalse();
            restored.Tabs.Count.ShouldBe(1);
            restored.ActiveRepoId.ShouldBe(restored.Tabs[0].RepoId);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tab_on_a_drive_that_is_not_there_yet_is_kept_and_opens_later(bool isConnected)
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            var second = await OpenAsync(client, _second.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(first, "history", null), new TabEntry(second, null, null)], first, null));
        });

        var probe = Substitute.For<IPathProbe>();
        probe.LookAsync(_second.Path, Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(PathKind.Directory);
        var away = probe.LookAsync(_first.Path, Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        _ = isConnected ? away.ThrowsAsync(new DriveNotRespondingException()) : away.Returns(PathKind.DriveMissing);
        await RunSessionAsync(
            async client =>
            {
                var restored = await RestoreAtStartupAsync(client);
                restored.Tabs.Count.ShouldBe(1);
                restored.Waiting.ShouldBe(isConnected ? 1 : 0);

                var skipped = (isConnected ? await RestoreAsync(client) : restored).Skipped.ShouldHaveSingleItem();
                skipped.ShouldBe(new SkippedTab(_first.Path, isConnected ? "The drive does not answer." : "The drive is not connected.", CanRetry: true, DamagedHead: null));
            },
            probe);

        await RunSessionAsync(async client =>
        {
            var restored = await RestoreAtStartupAsync(client);

            restored.Skipped.ShouldBeEmpty();
            restored.Tabs.Select(tab => tab.View).ShouldContain("history");
        });
    }

    [Fact]
    public async Task A_tab_on_a_server_opens_after_the_others_and_takes_its_place()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        await RunSessionAsync(async client =>
        {
            var remote = await OpenAsync(client, "ssh://server.test" + _first.Path);
            var local = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(remote, "history", null), new TabEntry(local, "stashes", null)], remote, null));
        });

        await RunSessionAsync(async client =>
        {
            var near = await RestoreAtStartupAsync(client);
            near.Tabs.ShouldHaveSingleItem().View.ShouldBe("stashes");
            near.Waiting.ShouldBe(1);
            near.ActiveRepoId.ShouldBeNull();

            var restored = await RestoreAsync(client);

            restored.Skipped.ShouldBeEmpty();
            restored.Waiting.ShouldBe(0);
            var remote = restored.Tabs.ShouldHaveSingleItem();
            remote.View.ShouldBe("history");
            restored.ActiveRepoId.ShouldBe(remote.RepoId);
            (await client.GetFromJsonAsync<List<RepositoryInfo>>("/api/repos", Json, Ct))!.Select(repository => repository.Id)
                .ShouldBe([remote.RepoId, near.Tabs[0].RepoId]);
        });
    }

    [Fact]
    public async Task Tabs_of_an_unreachable_server_are_kept_and_open_once_it_is_back()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        using var outage = new ServerOutage();
        string[] urls = [$"ssh://{outage.Host}{_first.Path}", $"ssh://{outage.Host}{_second.Path}"];
        var group = new TabGroupEntry("g1", "Server", 3, Collapsed: false);
        await RunSessionAsync(async client =>
        {
            var local = await OpenAsync(client, _first.Path);
            var remote = await OpenAsync(client, urls[0]);
            var other = await OpenAsync(client, urls[1]);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(remote, "history", "g1"), new TabEntry(local, null, null), new TabEntry(other, null, null)], remote, [group]));
        });

        outage.Start();
        await RunSessionAsync(async client =>
        {
            var near = await RestoreAtStartupAsync(client);
            near.Skipped.ShouldBeEmpty();

            var restored = await RestoreAsync(client);

            restored.Tabs.ShouldBeEmpty();
            restored.Skipped.Select(tab => (tab.Path, tab.CanRetry)).ShouldBe([(urls[0], true), (urls[1], true)]);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(near.Tabs.ShouldHaveSingleItem().RepoId, null, null)], null, null));
        });

        await RunSessionAsync(async client =>
        {
            (await client.GetFromJsonAsync<PreviousTabsResponse>("/api/app-state/previous-tabs", Json, Ct))!.Tabs
                .Select(tab => tab.Path).ShouldBe([urls[0], _first.Path, urls[1]]);
            (await RestoreAtStartupAsync(client)).Waiting.ShouldBe(2);
            (await RestoreAsync(client)).Skipped.Count.ShouldBe(2);
            outage.End();

            var restored = await RestoreAsync(client);

            restored.Skipped.ShouldBeEmpty();
            restored.Tabs.Select(tab => (tab.View, tab.GroupId)).ShouldBe([("history", "g1"), (null, null)]);
            restored.ActiveRepoId.ShouldBe(restored.Tabs[0].RepoId);
            restored.Groups.ShouldBe([new SavedTabGroup("g1", "Server", 3, Collapsed: false)]);
        });
    }

    [Fact]
    public async Task Forgotten_tabs_of_an_unreachable_server_do_not_come_back()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        using var outage = new ServerOutage();
        await RunSessionAsync(async client =>
        {
            var local = await OpenAsync(client, _first.Path);
            var remote = await OpenAsync(client, $"ssh://{outage.Host}{_first.Path}");
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(local, null, null), new TabEntry(remote, null, null)], local, null));
        });

        outage.Start();
        await RunSessionAsync(async client =>
        {
            await RestoreAtStartupAsync(client);
            (await RestoreAsync(client)).Skipped.Count.ShouldBe(1);

            using var forget = await client.DeleteAsync("/api/app-state/previous-tabs", Ct);
            forget.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        });

        await RunSessionAsync(async client =>
        {
            var restored = await RestoreAtStartupAsync(client);
            restored.Tabs.Count.ShouldBe(1);
            restored.Skipped.ShouldBeEmpty();
            restored.Waiting.ShouldBe(0);
        });
    }

    [Fact]
    public async Task Saving_ignores_tabs_of_repositories_that_are_not_open()
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry("unknown", "changes", null), new TabEntry(first, null, null)], "unknown", null));
        });

        await RunSessionAsync(async client =>
        {
            var restored = await RestoreAtStartupAsync(client);

            restored.Tabs.Count.ShouldBe(1);
            restored.ActiveRepoId.ShouldBe(restored.Tabs[0].RepoId);
        });
    }

    [Fact]
    public async Task Groups_of_the_tabs_come_back_with_their_tabs()
    {
        var group = new TabGroupEntry("g1", "Work", 3, Collapsed: true);
        var unused = new TabGroupEntry("g2", "Empty", 1, Collapsed: false);
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            var second = await OpenAsync(client, _second.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(first, null, "g1"), new TabEntry(second, null, "missing")], first, [group, unused]));
        });

        await RunSessionAsync(async client =>
        {
            var restored = await RestoreAtStartupAsync(client);

            restored.Tabs.Select(tab => tab.GroupId).ShouldBe(["g1", null]);
            restored.Groups.ShouldBe([new SavedTabGroup("g1", "Work", 3, Collapsed: true)]);
        });
    }

    [Fact]
    public async Task A_page_that_is_loaded_again_gets_the_open_tabs_of_this_run()
    {
        var group = new TabGroupEntry("g1", "Work", 3, Collapsed: true);
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            var second = await OpenAsync(client, _second.Path);
            await SaveTabsAsync(client, new TabsRequest([new TabEntry(second, "history", "g1"), new TabEntry(first, null, null)], first, [group]));

            var tabs = await GetTabsAsync(client);
            tabs.Tabs.ShouldBe([new TabEntry(second, "history", "g1"), new TabEntry(first, null, null)]);
            tabs.Groups.ShouldBe([group]);

            using var closed = await client.DeleteAsync($"/api/repos/{second}", Ct);
            closed.EnsureSuccessStatusCode();
            (await GetTabsAsync(client)).Tabs.ShouldBe([new TabEntry(first, null, null)]);
        });

        await RunSessionAsync(async client =>
        {
            await OpenAsync(client, _second.Path);

            var tabs = await GetTabsAsync(client);

            tabs.Tabs.ShouldBeEmpty();
            tabs.Groups.ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task A_group_with_an_unknown_colour_is_refused()
    {
        await RunSessionAsync(async client =>
        {
            var first = await OpenAsync(client, _first.Path);
            using var response = await client.PutAsJsonAsync(
                "/api/app-state/tabs",
                new TabsRequest([new TabEntry(first, null, "g1")], first, [new TabGroupEntry("g1", "Work", 9, Collapsed: false)]),
                Json,
                Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        });
    }

    private async Task RunSessionAsync(Func<HttpClient, Task> session, IPathProbe? probe = null)
    {
        await using var host = await TestBurlHost.StartAsync(
            Configuration,
            deleteStateDirectory: false,
            services: services => _ = probe is null ? services : services.AddSingleton(probe));
        using var client = host.CreateAuthenticatedClient();
        await session(client);
    }

    private static async Task<string> OpenAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }

    private static async Task SaveTabsAsync(HttpClient client, TabsRequest request)
    {
        using var response = await client.PutAsJsonAsync("/api/app-state/tabs", request, Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static async Task<TabsResponse> GetTabsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<TabsResponse>("/api/app-state/tabs", Json, Ct))!;

    private static Task<RestoredTabs> RestoreAtStartupAsync(HttpClient client) => RestoreAsync(client, "restore-at-startup");

    private static Task<RestoredTabs> RestoreAsync(HttpClient client) => RestoreAsync(client, "restore");

    private static async Task<RestoredTabs> RestoreAsync(HttpClient client, string endpoint)
    {
        using var response = await client.PostAsync("/api/app-state/previous-tabs/" + endpoint, null, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RestoredTabs>(Json, Ct))!;
    }
}
