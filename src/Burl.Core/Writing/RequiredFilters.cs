using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>
/// The filters that must not fail (<c>filter.&lt;name&gt;.required</c>, as Git LFS sets it). git runs them file by file while
/// it changes the working tree, and stops at the first failure with some files written and others gone. So a write runs
/// them before it starts. Git LFS downloads its objects then, and finds them on the disk later.
/// </summary>
internal sealed class RequiredFilters
{
    private const string GitLfs = "lfs";

    /// <summary>Each filter may download a file, and git holds what it makes in memory.</summary>
    private const int AtOnce = 4;

    private readonly HashSet<string> _names;

    private RequiredFilters(HashSet<string> names) => _names = names;

    public static RequiredFilters None { get; } = new([]);

    public bool Any => _names.Count > 0;

    public static RequiredFilters Of(IReadOnlyList<ConfigEntry> config)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in config)
        {
            if (ConfigKey.Split(entry.Key) is ("filter", { } name, "required"))
            {
                _ = RepositoryConfig.IsTrue(entry.Value) ? names.Add(name) : names.Remove(name);
            }
        }

        return new RequiredFilters(names);
    }

    /// <summary>Runs the filters on the contents that changes write.</summary>
    /// <exception cref="FilterFailedException">One of them failed.</exception>
    public async Task EnsureWorkAsync(WriteSession session, IEnumerable<TreeChanges> changes, CancellationToken cancellationToken)
    {
        if (!Any)
        {
            return;
        }

        var limit = new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken };
        var known = new HashSet<WrittenContent>();
        var sources = changes.GroupBy(change => change.Commit)
            .Select(source => (Commit: source.Key, Contents: source.SelectMany(change => change.Contents).Where(content => IsFiltered(content) && known.Add(content)).ToList()))
            .Where(source => source.Contents.Count > 0)
            .ToList();
        var filtered = new ConcurrentBag<FilteredFile>();
        await Parallel.ForEachAsync(sources, limit, async (source, token) =>
        {
            foreach (var file in await FilteredAsync(session, source.Commit, source.Contents, token))
            {
                filtered.Add(file);
            }
        });

        var runs = (await WithoutStoredObjectsAsync(session, [.. filtered], cancellationToken))
            .GroupBy(file => file.Commit)
            .SelectMany(source => source.Chunk((source.Count() + AtOnce - 1) / AtOnce));
        await Parallel.ForEachAsync(runs, limit, async (files, token) => await RunAsync(session, files, token));
    }

    /// <summary>git filters no links, and <c>cat-file</c> takes one file per line.</summary>
    private static bool IsFiltered(WrittenContent content) => !content.IsLink && !content.Path.Contains('\n', StringComparison.Ordinal);

    /// <summary>
    /// Uses the attributes of the commit, which git older than 2.43 ignores and takes those of the working tree. Both are the
    /// same unless the write changes <c>.gitattributes</c>.
    /// </summary>
    private static IReadOnlyList<KeyValuePair<string, string>> AttributesOf(string? commit) => commit is null ? [] : [new("attr.tree", commit)];

    private async Task<IEnumerable<FilteredFile>> FilteredAsync(
        WriteSession session, string? commit, IReadOnlyList<WrittenContent> contents, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(contents.Select(content => content.Path + '\0'))));
        var result = await session.ReadAsync(["check-attr", "-z", "--stdin", "filter"], input, AttributesOf(commit), cancellationToken);

        // <path> NUL <attribute> NUL <value> NUL, in the order of the input.
        var values = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0').Chunk(3).Where(answer => answer.Length == 3).Select(answer => answer[2]);
        return contents.Zip(values, (content, filter) => new FilteredFile(commit, content, filter)).Where(file => _names.Contains(file.Filter));
    }

    /// <summary>
    /// Leaves out the files whose objects Git LFS has already, which can be large and only get copied. One of them stays, to
    /// show that the program runs.
    /// </summary>
    private static async Task<IReadOnlyList<FilteredFile>> WithoutStoredObjectsAsync(WriteSession session, IReadOnlyList<FilteredFile> files, CancellationToken cancellationToken)
    {
        var needed = new List<FilteredFile>();
        (FilteredFile File, long Size)? smallest = null;
        foreach (var file in files)
        {
            if (file.Filter != GitLfs || await SizeOfStoredAsync(session.Repository, file.Content.ObjectId, cancellationToken) is not { } size)
            {
                needed.Add(file);
            }
            else if (smallest is null || size < smallest.Value.Size)
            {
                smallest = (file, size);
            }
        }

        return smallest is { } stored && !needed.Any(file => file.Filter == GitLfs) ? [.. needed, stored.File] : needed;
    }

    /// <summary>The size of what Git LFS copies for a blob; null when it has to download it.</summary>
    private static async Task<long?> SizeOfStoredAsync(RepositoryContext repository, string objectId, CancellationToken cancellationToken)
    {
        if (await repository.Objects.GetInfoAsync(objectId, cancellationToken) is not { } blob)
        {
            return null;
        }

        if (blob.Size > LfsPointerParser.MaxPointerSize
            || !LfsPointerParser.TryParse((await repository.Objects.ReadAsync(objectId, cancellationToken))!.Content.Span, out var pointer))
        {
            return blob.Size;
        }

        var stored = new FileInfo(LfsPointerParser.LocalObjectPath(repository, pointer));
        return stored.Exists && stored.Length == pointer.Size ? pointer.Size : null;
    }

    private static async Task RunAsync(WriteSession session, IReadOnlyList<FilteredFile> files, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files.Select(file => $"{file.Content.ObjectId} {file.Content.Path}\n"))));
        try
        {
            await session.RunAsync(
                ["cat-file", "--batch", "--filters"],
                WriteInput.None with { StandardInput = input, ConfigOverrides = AttributesOf(files[0].Commit), IgnoresOutput = true },
                cancellationToken);
        }
        catch (GitCommandFailedException failed)
        {
            throw new FilterFailedException(failed.StandardError.Trim(), failed);
        }
    }

    private sealed record FilteredFile(string? Commit, WrittenContent Content, string Filter);
}

/// <summary>A filter that git needs for the files of a write failed, for example a download of Git LFS; nothing was done.</summary>
public sealed class FilterFailedException(string output, Exception inner)
    : Exception("Nothing was done: a filter that this repository needs for its files, such as Git LFS, failed. Solve what it says, then try again.", inner)
{
    /// <summary>What the filter and git wrote.</summary>
    public string Output => output;
}
