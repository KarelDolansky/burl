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
    private UpdateInfo? _found;

    public bool IsInstalled => _manager.IsInstalled;

    public string? CurrentVersion => _manager.CurrentVersion?.ToString();

    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        _found = await _manager.CheckForUpdatesAsync().WaitAsync(cancellationToken);
        return _found?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) =>
        _manager.DownloadUpdatesAsync(Found, progress, cancellationToken);

    public void ApplyAfterExit() =>
        _manager.WaitExitThenApplyUpdates(Found.TargetFullRelease, silent: false, restart: true, restartArgs: []);

    private UpdateInfo Found => _found ?? throw new InvalidOperationException("No update was found to download.");
}
