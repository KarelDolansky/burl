namespace Burl.Core.Watching;

/// <summary>A notification for the views of one repository: changes, or a failure of watching.</summary>
/// <param name="Changes">What changed.</param>
/// <param name="ChangedAt">
/// Timestamp (<see cref="TimeProvider.GetTimestamp"/>) no change it reports is later than: a read that started
/// afterwards has seen them all.
/// </param>
/// <param name="Failure">Why changes are not reported any more.</param>
public sealed record RepositoryEvent(RepositoryChanges Changes, long ChangedAt, WatchFailure? Failure = null);
