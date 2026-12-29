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

    public Exception? DownloadFailure { get; set; }

    public Exception? ApplyFailure { get; set; }

    public int Checks { get; private set; }

    public int Applied { get; private set; }

    /// <summary>Holds the download until completed; replaced for each download.</summary>
    public TaskCompletionSource Download { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Action<int>? Progress { get; private set; }

    public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        Checks++;
        if (IsUnreachable)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return CheckFailure is null ? Available : throw CheckFailure;
    }

    public async Task DownloadAsync(Action<int> progress, CancellationToken cancellationToken)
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

    public void ApplyAfterExit()
    {
        if (ApplyFailure is not null)
        {
            throw ApplyFailure;
        }

        Applied++;
    }
}
