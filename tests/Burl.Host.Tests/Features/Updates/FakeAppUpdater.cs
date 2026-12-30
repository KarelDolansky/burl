using Burl.Host.Features.Updates;

namespace Burl.Host.Tests.Features.Updates;

internal sealed class FakeAppUpdater(bool isInstalled = true) : IAppUpdater
{
    public bool IsInstalled { get; } = isInstalled;

    public string? CurrentVersion => "1.0.0";

    /// <summary>The newer release the next check reports.</summary>
    public string? Available { get; set; }

    public Exception? CheckFailure { get; set; }

    /// <summary>The next checks get no answer.</summary>
    public bool IsUnreachable { get; set; }

    /// <summary>Runs when the next checks know their answer and have not given it yet.</summary>
    public Action? AfterCheck { get; set; }

    public Exception? DownloadFailure { get; set; }

    public Exception? ApplyFailure { get; set; }

    /// <summary>The checks started; what is set after a check was counted holds for the next one.</summary>
    public int Checks { get; private set; }

    /// <summary>The versions of the releases the updater was started for.</summary>
    public List<string> Applied { get; } = [];

    /// <summary>Holds the download until completed; replaced for each download.</summary>
    public TaskCompletionSource Download { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Action<int>? Progress { get; private set; }

    public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<IAppRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        var (isUnreachable, failure, available) = (IsUnreachable, CheckFailure, Available);
        Checks++;
        if (isUnreachable)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        AfterCheck?.Invoke();
        if (failure is not null)
        {
            throw failure;
        }

        return available is null ? null : new Release(this, available);
    }

    private async Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken)
    {
        Progress = progress;
        DownloadStarted.TrySetResult();
        await Download.Task.WaitAsync(cancellationToken);
        Download = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (DownloadFailure is not null)
        {
            throw DownloadFailure;
        }
    }

    private sealed class Release(FakeAppUpdater updater, string version) : IAppRelease
    {
        public string Version => version;

        public Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken) =>
            updater.DownloadAsync(progress, cancellationToken);

        public void ApplyAfterExit()
        {
            if (updater.ApplyFailure is not null)
            {
                throw updater.ApplyFailure;
            }

            updater.Applied.Add(version);
        }
    }
}
