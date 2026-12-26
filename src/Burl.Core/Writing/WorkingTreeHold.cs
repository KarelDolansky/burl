namespace Burl.Core.Writing;

/// <summary>
/// One operation's turn to change the files of a working tree. git looks for local changes only before it starts to
/// write, so a file saved after that would be overwritten without a word.
/// </summary>
/// <param name="turn">Held by the operation whose turn it is; one per working tree.</param>
internal sealed class WorkingTreeHold(SemaphoreSlim turn) : IDisposable
{
    private bool _isTaken;

    /// <summary>Waits for the turn; does nothing when the operation has it already.</summary>
    public async Task TakeAsync(CancellationToken cancellationToken)
    {
        if (!_isTaken)
        {
            await turn.WaitAsync(cancellationToken);
            _isTaken = true;
        }
    }

    public void Dispose()
    {
        if (_isTaken)
        {
            _isTaken = false;
            turn.Release();
        }
    }
}
