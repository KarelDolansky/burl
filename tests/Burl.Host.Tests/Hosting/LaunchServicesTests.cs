using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Hosting;

public sealed class LaunchServicesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-launch-tests-");

    public void Dispose()
    {
        _repository.Dispose();
        _directory.Delete(recursive: true);
    }

    [Fact]
    public async Task A_damaged_file_found_before_there_is_a_server_is_shown_by_it()
    {
        _repository.WriteFile("a.txt", "a\n").Commit("First");
        _repository.Git("config", "core.fsmonitor", "./monitor.sh");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppPaths.StateDirectoryKey] = Path.Combine(_directory.FullName, "state"),
                [AppPaths.ConfigDirectoryKey] = _directory.FullName,
            })
            .Build();
        var options = new LaunchOptions(Browser: true, Port: null, SmokeTest: false, Path: _repository.Path, Log: new LogCommand(["HEAD"], []));
        using var launch = new LaunchServices(options, configuration);
        await File.WriteAllTextAsync(launch.Paths.TrustStoreFile, "not JSON", TestContext.Current.CancellationToken);

        await launch.ResolveAsync(TestContext.Current.CancellationToken);

        launch.DamagedFiles.ShouldHaveSingleItem().Path.ShouldBe(launch.Paths.TrustStoreFile);
        await using var app = BurlApplication.Build(options, launch);
        app.Services.GetRequiredService<DamagedFiles>().List().ShouldBe(launch.DamagedFiles);
    }
}
