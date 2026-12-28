using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The steps of an operation, asked for while the user sees the state that it has now.</summary>
internal static class OperationSteps
{
    public static async Task<OperationOutcome> ContinueAsync(RepositoryWriter writer, RepositoryContext context, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var temp = new SessionTempDirectory();
        return await OperationService.ContinueAsync(writer, temp, context, await SeenAsync(context, cancellationToken), timeout, cancellationToken);
    }

    public static async Task<OperationOutcome> SkipAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext context,
        bool withoutBackup,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var temp = new SessionTempDirectory();
        return await OperationService.SkipAsync(writer, temp, backups, context, await SeenAsync(context, cancellationToken), withoutBackup, timeout, cancellationToken);
    }

    public static async Task AbortAsync(RepositoryWriter writer, DiscardBackupStore backups, RepositoryContext context, bool withoutBackup, CancellationToken cancellationToken) =>
        await OperationService.AbortAsync(writer, backups, context, await SeenAsync(context, cancellationToken), withoutBackup, cancellationToken);

    /// <summary>Commits what is staged, and ends the operation in progress with it.</summary>
    public static async Task<CommitResult> CommitAsync(
        RepositoryWriter writer,
        RepositoryContext context,
        string? branch,
        string message,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var details = await OperationDetails.ReadAsync(context, cancellationToken);
        var seen = details.Operation is null ? null : await SeenAsync(context, cancellationToken);
        return await CommitService.CommitAsync(writer, context, branch, seen, message, amends: null, timeout, cancellationToken);
    }

    /// <returns>A merge when nothing is in progress.</returns>
    public static async Task<SeenOperation> SeenAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var details = await OperationDetails.ReadAsync(context, cancellationToken);
        return new SeenOperation(details.Operation ?? OperationInProgress.Merge, details.StoppedAt ?? details.Incoming);
    }
}
