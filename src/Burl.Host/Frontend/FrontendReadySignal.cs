namespace Burl.Host.Frontend;

/// <summary>Completes when the frontend reports that it rendered (<c>POST /api/app/ready</c>).</summary>
internal sealed class FrontendReadySignal
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void SignalReady() => _ready.TrySetResult();

    public Task WaitAsync(TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        _ready.Task.WaitAsync(timeout, timeProvider, cancellationToken);
}
