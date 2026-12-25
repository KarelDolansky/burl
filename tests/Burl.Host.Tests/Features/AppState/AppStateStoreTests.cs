using Burl.Host.Cli;
using Burl.Host.Features.AppState;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Burl.Host.Tests.Features.AppState;

public sealed class AppStateStoreTests : IDisposable
{
    private readonly string _stateDirectory = Directory.CreateTempSubdirectory("burl-state-").FullName;
    private readonly RecordedDamagedFiles _damaged = new();

    private static LaunchOptions Launch => new(Browser: true, Port: null, SmokeTest: false);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_stateDirectory, recursive: true);

    [Fact]
    public async Task Without_a_file_there_is_no_window_placement()
    {
        using var store = CreateStore();

        (await store.GetWindowAsync(Ct)).ShouldBeNull();
        _damaged.Files.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_window_placement_survives_a_restart()
    {
        var placement = new WindowPlacement(120, 60, 1300, 850, Maximized: true);
        using (var store = CreateStore())
        {
            await store.SaveWindowAsync(placement, Ct);
        }

        using var restarted = CreateStore();
        (await restarted.GetWindowAsync(Ct)).ShouldBe(placement);
    }

    [Fact]
    public async Task A_damaged_file_is_replaced_by_the_defaults()
    {
        var paths = Paths();
        await File.WriteAllTextAsync(paths.AppStateFile, "{ not json", Ct);
        using var store = new AppStateStore(paths, _damaged, Launch);

        (await store.GetWindowAsync(Ct)).ShouldBeNull();
        var damaged = _damaged.Files.ShouldHaveSingleItem();
        damaged.Path.ShouldBe(paths.AppStateFile);
        (await File.ReadAllTextAsync(damaged.KeptAs.ShouldNotBeNull(), Ct)).ShouldBe("{ not json");
        var placement = new WindowPlacement(0, 0, 800, 600, Maximized: false);
        await store.SaveWindowAsync(placement, Ct);
        using var restarted = CreateStore();
        (await restarted.GetWindowAsync(Ct)).ShouldBe(placement);
    }

    [Fact]
    public async Task Tabs_and_groups_that_do_not_fit_are_left_out()
    {
        await File.WriteAllTextAsync(
            Paths().AppStateFile,
            """
            {
              "Window": { "Left": 1, "Top": 2, "Width": 1300, "Height": 850, "Maximized": true },
              "Tabs": [null, { "Path": "/one", "View": "changes", "GroupId": "a" }, { "View": "files" }, { "Path": "/two", "View": null }],
              "ActiveTab": "/two",
              "Groups": [{ "Id": "a", "Name": "A", "Color": 7, "Collapsed": false }, { "Id": "b", "Name": "B", "Color": 99, "Collapsed": false }]
            }
            """,
            Ct);
        using var store = CreateStore();

        var previous = await store.GetPreviousTabsAsync(Ct);

        previous.Tabs.ShouldBe([new SavedTab("/one", "changes", "a"), new SavedTab("/two", null)]);
        previous.ActiveTab.ShouldBe("/two");
        previous.Groups.ShouldBe([new SavedTabGroup("a", "A", 7, Collapsed: false)]);
        (await store.GetWindowAsync(Ct)).ShouldBe(new WindowPlacement(1, 2, 1300, 850, Maximized: true));
        _damaged.Files.ShouldHaveSingleItem().LeftOut.ShouldBe(["$.Tabs[0]", "$.Tabs[1]", "$.Groups[1]"]);
    }

    [Fact]
    public async Task Tabs_being_restored_stay_saved_until_the_restore_ends()
    {
        var (near, slow, gone) = (new SavedTab("/near", "changes"), new SavedTab("/slow", "history", "a"), new SavedTab("/gone", null));
        var group = new SavedTabGroup("a", "A", 7, Collapsed: false);
        using (var store = CreateStore())
        {
            await store.SaveTabsAsync([near, slow, gone], "/slow", [group], Ct);
        }

        using (var store = CreateStore())
        {
            var taken = await store.TakePreviousTabsAsync(Ct);
            (await store.GetPreviousTabsAsync(Ct)).Tabs.ShouldBeEmpty();
            (await store.TakePreviousTabsAsync(Ct)).Tabs.ShouldBeEmpty();

            await store.SaveTabsAsync([near with { View = "files" }], null, [], Ct);

            var saved = await ReadPreviousAsync();
            saved.Tabs.ShouldBe([near with { View = "files" }, slow, gone]);
            saved.ActiveTab.ShouldBe("/slow");
            saved.Groups.ShouldBe([group]);

            await store.EndRestoreAsync(taken with { Tabs = [slow] }, Ct);

            (await store.GetPreviousTabsAsync(Ct)).Tabs.ShouldBe([slow]);
            await store.SaveTabsAsync([near], "/near", [], Ct);
            (await ReadPreviousAsync()).Tabs.ShouldBe([near, slow]);
        }

        async Task<PreviousTabs> ReadPreviousAsync()
        {
            using var restarted = CreateStore();
            return await restarted.GetPreviousTabsAsync(Ct);
        }
    }

    private AppStateStore CreateStore() => new(Paths(), _damaged, Launch);

    private AppPaths Paths() => AppPaths.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _stateDirectory }).Build());
}
