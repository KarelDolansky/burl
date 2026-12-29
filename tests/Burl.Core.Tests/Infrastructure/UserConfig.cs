using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Processes;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The settings that Burl changes in a <see cref="TestHome"/>. Only tests of <see cref="RunsAlone"/> use it.</summary>
internal sealed class UserConfig : IDisposable
{
    private readonly TestHome _home = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-state-");
    private readonly List<GitSettingsService> _services = [];

    public UserConfig()
    {
        State = Path.Combine(_directory.FullName, "git-settings");
        Service = Create();
    }

    public string Home => _home.Path;

    /// <summary>Where Burl keeps the earlier files.</summary>
    public string State { get; }

    public string File => _home.ConfigFile;

    public GitSettingsService Service { get; }

    /// <summary>The number of changes whose earlier file is kept.</summary>
    public int Kept => Directory.Exists(State) ? Directory.EnumerateDirectories(State).Count() : 0;

    public string Text
    {
        get => _home.Config;
        set => _home.Config = value;
    }

    public GitSettingsService Create(IGitRunner? runner = null, RepositoryWriter? writer = null)
    {
        runner ??= Runners.Create();
        var service = new GitSettingsService(runner, new GitEnvironment(runner), new ProcessSystemEnvironment(), writer ?? Writers.CreateTrusting(runner: runner), CreateStore(TimeProvider.System));
        _services.Add(service);
        return service;
    }

    public SettingsBackupStore CreateStore(TimeProvider time) =>
        new(Options.Create(new SettingsBackupOptions { Directory = State }), time, NullLogger<SettingsBackupStore>.Instance);

    /// <summary>What plain git finds.</summary>
    /// <returns><see langword="null"/> when it is not set.</returns>
    public string? Get(string key) =>
        GitCli.Run(Home, null, "config", "--global", "--includes", "--get", key) is { ExitCode: 0 } result ? result.StandardOutput.TrimEnd('\n') : null;

    public void Dispose()
    {
        foreach (var service in _services)
        {
            service.Dispose();
        }

        TestDirectory.Delete(_directory.FullName);
        _home.Dispose();
    }
}
