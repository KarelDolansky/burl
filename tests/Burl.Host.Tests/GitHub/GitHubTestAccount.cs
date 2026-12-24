using Burl.Host.Cli;
using Burl.Host.Features.Settings;
using Burl.Host.GitHub;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Burl.Host.Tests.GitHub;

/// <summary>A <see cref="GitHubAccount"/> against <see cref="FakeGitHub"/>, with its own settings directory.</summary>
internal sealed class GitHubTestAccount : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("burl-github-tests-").FullName;
    private readonly SettingsStore _settings;

    public GitHubTestAccount(FakeGitHub gitHub, TimeProvider time, ITokenStore store, IGitHubCliToken cli)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppPaths.StateDirectoryKey] = _directory,
                [AppPaths.ConfigDirectoryKey] = _directory,
            })
            .Build();
        _settings = new SettingsStore(AppPaths.FromConfiguration(configuration), new RecordedDamagedFiles(), new LaunchOptions(Browser: true, Port: null, SmokeTest: false), NullLogger<SettingsStore>.Instance);
        Account = new GitHubAccount(
            new GitHubAuthClient(new FakeHttpClientFactory(gitHub), time),
            store,
            cli,
            _settings,
            Microsoft.Extensions.Options.Options.Create(new GitHubOptions { ClientId = "Iv23liExample01" }),
            time,
            Substitute.For<IHostApplicationLifetime>(),
            NullLogger<GitHubAccount>.Instance);
    }

    public GitHubAccount Account { get; }

    public void Dispose()
    {
        Account.Dispose();
        _settings.Dispose();
        Directory.Delete(_directory, recursive: true);
    }
}
