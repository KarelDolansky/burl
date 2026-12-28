using Burl.Core.Repositories;

namespace Burl.Core.Operations;

/// <summary>
/// The operation in progress as the user saw it when they asked for a step of it or a commit. A terminal can end it meanwhile and start
/// another one, whose resolved conflicts an abort meant for the first one would take back.
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="StoppedAt">
/// Full id of the commit it is at: the merged one, or the one that a rebase, cherry-pick or revert stopped at. Null when there
/// is none.
/// </param>
public sealed record SeenOperation(OperationInProgress Kind, string? StoppedAt)
{
    /// <exception cref="OperationMovedOnException">Another operation is in progress, or this one is at another commit.</exception>
    internal Task EnsureIsStillAsync(RepositoryContext repository, OperationInProgress now, CancellationToken cancellationToken) =>
        EnsureAsync(repository, this, now, cancellationToken);

    /// <param name="repository">The repository.</param>
    /// <param name="seen">What the user saw; null when no operation was in progress.</param>
    /// <param name="now">What is in progress.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="OperationMovedOnException">An operation has started or ended since, or it is at another commit.</exception>
    internal static async Task EnsureAsync(RepositoryContext repository, SeenOperation? seen, OperationInProgress? now, CancellationToken cancellationToken)
    {
        if (now != seen?.Kind
            || (now is { } running && await OperationDetails.StoppedAtAsync(repository, running, cancellationToken) != seen!.StoppedAt))
        {
            throw new OperationMovedOnException(seen?.Kind, now);
        }
    }
}

/// <summary>The operation is not at the commit the user saw any more, or it is another one, so the step would concern something else.</summary>
public sealed class OperationMovedOnException(OperationInProgress? seen, OperationInProgress? now) : Exception((seen, now) switch
{
    ({ } before, null) => $"Nothing was done: the {OperationNames.Of(before)} is over.",
    (null, { } started) => $"Nothing was done: a {OperationNames.Of(started)} is in progress now, which had not started yet. Look at its changes first.",
    ({ } before, { } running) when before != running => $"Nothing was done: the {OperationNames.Of(before)} is over, and a {OperationNames.Of(running)} is in progress now.",
    _ => $"Nothing was done: the {OperationNames.Of(seen!.Value)} has moved on since. Look at the commit it stopped at now first.",
});
