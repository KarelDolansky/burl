using System.Text;
using Burl.Core.Files;
using Burl.Core.Repositories;

namespace Burl.Core.Operations;

/// <summary>
/// The commits git names while an operation waits. They are files of the git directory; with the reftable format all but
/// <see cref="Merge"/> are refs in its tables.
/// </summary>
internal static class OperationHead
{
    public const string Merge = "MERGE_HEAD";
    public const string CherryPick = "CHERRY_PICK_HEAD";
    public const string Revert = "REVERT_HEAD";
    public const string Rebase = "REBASE_HEAD";

    /// <summary>The stash with the changes that a merge put aside (<c>merge.autoStash</c>).</summary>
    public const string MergeAutoStash = "MERGE_AUTOSTASH";

    private const long MaxBytes = 1024 * 1024;

    /// <summary>The directory that is there only with the reftable format; a linked worktree has its own.</summary>
    public static string TablesIn(IRepositoryFiles files, string gitDirectory) => files.Combine(gitDirectory, "reftable");

    /// <returns>The id of the commit, or null when there is none.</returns>
    public static async Task<string?> ReadAsync(RepositoryContext repository, string name, CancellationToken cancellationToken)
    {
        var files = repository.Files;
        var file = await files.ReadAsync(files.Combine(repository.GitDirectory, name), MaxBytes, cancellationToken);
        if (file.Content is { } content)
        {
            // A merge of several branches has one line for each.
            var id = Encoding.UTF8.GetString(content).Split('\n')[0].Trim();
            return id.Length == 0 ? null : id;
        }

        var tables = TablesIn(files, repository.GitDirectory);
        return (await files.ExistingAsync([tables], cancellationToken)).Contains(tables)
            ? await ReadFromTablesAsync(repository, name, cancellationToken)
            : null;
    }

    public static async Task<string?> ReadFromTablesAsync(RepositoryContext repository, string name, CancellationToken cancellationToken) =>
        (await repository.Objects.GetInfoAsync(name, cancellationToken))?.ObjectId;
}
