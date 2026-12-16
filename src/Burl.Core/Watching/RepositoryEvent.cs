namespace Burl.Core.Watching;

/// <summary>A notification for the views of one repository: changes, or a failure of watching.</summary>
public sealed record RepositoryEvent(RepositoryChanges Changes, WatchFailure? Failure = null);
