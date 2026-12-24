using Burl.Core.Storage;
using Burl.Host.Cli;
using Burl.Host.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Burl.Host.Tests.Hosting;

public class AppPathsTests
{
    [Fact]
    public async Task A_smoke_test_uses_temporary_directories_and_deletes_them()
    {
        string[] directories;
        await using (var app = BurlApplication.Build(new LaunchOptions(Browser: true, Port: null, SmokeTest: true)))
        {
            var paths = app.Services.GetRequiredService<AppPaths>();
            directories = [paths.StateDirectory, paths.ConfigDirectory];

            directories.ShouldAllBe(directory => directory.StartsWith(Path.GetTempPath(), StringComparison.Ordinal) && Directory.Exists(directory));
            directories.ShouldBeUnique();
        }

        directories.ShouldAllBe(directory => !Directory.Exists(directory));
    }

    [Fact]
    public void Configured_directories_come_before_temporary_ones()
    {
        using var temporary = new SessionTempDirectory();
        var given = Path.Combine(Path.GetTempPath(), "given");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = given })
            .Build();

        var paths = AppPaths.FromConfiguration(configuration, temporary);

        paths.StateDirectory.ShouldBe(given);
        paths.ConfigDirectory.ShouldNotBe(given);
    }
}
