using Burl.Core.Repositories;

namespace Burl.Core.Operations;

/// <summary>
/// The operation in progress as the user saw it when they asked for a step of it. A terminal can end it meanwhile and start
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
    internal async Task EnsureIsStillAsync(RepositoryContext repository, OperationInProgress now, CancellationToken cancellationToken)
    {
        if (now != Kind || await OperationDetails.StoppedAtAsync(repository, now, cancellationToken) != StoppedAt)
        {
            throw new OperationMovedOnException(Kind, now);
        }
    }
}

/// <summary>The operation is not at the commit the user saw any more, or it is another one, so the step would concern something else.</summary>
public sealed class OperationMovedOnException(OperationInProgress seen, OperationInProgress now)
    : Exception(seen == now
        ? $"Nothing was done: the {OperationNames.Of(seen)} has moved on since. Look at the commit it stopped at now first."
        : $"Nothing was done: the {OperationNames.Of(seen)} is over, and a {OperationNames.Of(now)} is in progress now.");
