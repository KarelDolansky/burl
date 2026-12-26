using Burl.Core.Branches;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>
/// The operations that put files of commits into the working tree, for a repository on <c>main</c> with the commits First,
/// Base and Main, which all have <c>a.txt</c>, and with <c>topic</c> on top of Base. <c>work.txt</c> has a change of the user.
/// </summary>
internal static class WriteOperations
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    /// <summary>The user's change is in the way of a rebase; a discard and a stash need contents after HEAD has moved.</summary>
    public static void Prepare(string operation, TestRepository repository)
    {
        if (operation is "rebase")
        {
            repository.Git("restore", "work.txt");
        }

        if (operation is "discard" or "stash")
        {
            repository.Git("read-tree", "HEAD~2");
            repository.Git("update-ref", "HEAD", "HEAD~2");
        }
    }

    public static async Task RunAsync(string operation, TestRepository repository, RepositoryContext context, TestBackups backups, RepositoryWriter? writer = null)
    {
        var token = TestContext.Current.CancellationToken;
        writer ??= Writers.CreateTrusting();
        var head = repository.Git("rev-parse", "HEAD");
        var topic = repository.Git("rev-parse", "topic");
        switch (operation)
        {
            case "switch":
                await BranchService.SwitchAsync(writer, context, "topic", leftCommit: null, token);
                break;
            case "detach":
                await BranchService.DetachAsync(writer, context, topic, leftCommit: null, token);
                break;
            case "create":
                await BranchService.CreateAsync(writer, context, "new", "refs/heads/topic", switchTo: true, leftCommit: null, token);
                break;
            case "reset":
                await ResetService.ResetAsync(writer, context, "main", head, topic, ResetMode.Drop, evenIfPublished: true, token);
                break;
            case "mixed reset":
                await ResetService.ResetAsync(writer, context, "main", head, repository.Git("rev-parse", "HEAD~2"), ResetMode.KeepUnstaged, evenIfPublished: true, token);
                break;
            case "merge":
                await OperationService.MergeAsync(writer, context, "main", "refs/heads/topic", Timeout, token);
                break;
            case "rebase":
                await OperationService.RebaseAsync(writer, context, "main", "refs/heads/topic", Timeout, token);
                break;
            case "cherry-pick":
                await OperationService.CherryPickAsync(writer, context, "main", topic, Timeout, token);
                break;
            case "revert":
                await OperationService.RevertAsync(writer, context, "main", repository.Git("rev-parse", "HEAD^"), Timeout, token);
                break;
            case "discard":
                await DiscardService.DiscardAsync(writer, backups.Store, context, ["a.txt"], withoutBackup: false, token);
                break;
            case "stash":
                await StashWriteService.PushAsync(writer, context, message: null, includeUntracked: false, evenIfFiltered: false, token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }
}
