using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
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
            ? (await ReadTablesAsync(repository, cancellationToken)).GetValueOrDefault(name)
            : null;
    }

    /// <summary>Reads the refs outside of <c>refs/</c>, with the reftable format only.</summary>
    /// <returns>The ids by the name of the ref, also of a commit that git cannot find or read.</returns>
    /// <exception cref="GitCommandFailedException">git could not read the tables.</exception>
    public static async Task<IReadOnlyDictionary<string, string>> ReadTablesAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        // They come before refs/, so the count keeps git from reading all branches and tags.
        var result = await repository.Runner.RunAsync(
            repository.Request("for-each-ref", "--include-root-refs", "--count=32", "--format=%(objectname) %(refname)"),
            cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', 2))
            .Where(fields => !fields[1].StartsWith("refs/", StringComparison.Ordinal))
            .ToDictionary(fields => fields[1], fields => fields[0], StringComparer.Ordinal);
    }
}
