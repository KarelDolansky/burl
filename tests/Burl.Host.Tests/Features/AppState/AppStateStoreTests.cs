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

    private AppStateStore CreateStore() => new(Paths(), _damaged, Launch);

    private AppPaths Paths() => AppPaths.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _stateDirectory }).Build());
}
