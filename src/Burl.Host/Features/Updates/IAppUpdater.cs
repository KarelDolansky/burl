namespace Burl.Host.Features.Updates;

/// <summary>The update mechanism of an installed Burl.</summary>
internal interface IAppUpdater
{
    /// <summary>Installed through the installer or the AppImage; development builds are not and never update.</summary>
    bool IsInstalled { get; }

    string? CurrentVersion { get; }

    /// <summary>The version of a newer release, or <see langword="null"/> when this one is the newest.</summary>
    Task<string?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Downloads the release the last check found.</summary>
    Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken);

    /// <summary>Starts the updater, which applies the downloaded release once Burl has exited and starts it again.</summary>
    void ApplyAfterExit();
}
