using Microsoft.Extensions.Options;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Burl.Host.Features.Updates;

/// <summary>
/// Velopack with the GitHub releases of the public repository; no token is needed. The locator is created here rather
/// than taken from <c>VelopackApp.Run</c>, so that the composition root also builds outside the real entry point.
/// </summary>
internal sealed class VelopackUpdater(IOptions<UpdateOptions> options) : IAppUpdater
{
    private readonly UpdateManager _manager = new(
        new GithubSource(options.Value.RepositoryUrl.AbsoluteUri, accessToken: null, prerelease: false),
        locator: VelopackLocator.CreateDefaultForPlatform());

    public bool IsInstalled => _manager.IsInstalled;

    public string? CurrentVersion => _manager.CurrentVersion?.ToString();

    public async Task<IAppRelease?> CheckAsync(CancellationToken cancellationToken) =>
        await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken) is { } found ? new Release(_manager, found) : null;

    private sealed class Release(UpdateManager manager, UpdateInfo found) : IAppRelease
    {
        public string Version { get; } = found.TargetFullRelease.Version.ToString();

        public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) =>
            manager.DownloadUpdatesAsync(found, progress, cancellationToken);

        public void ApplyAfterExit() =>
            manager.WaitExitThenApplyUpdates(found.TargetFullRelease, silent: false, restart: true, restartArgs: []);
    }
}
