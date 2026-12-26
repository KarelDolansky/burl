using System.Collections.Frozen;
using Burl.Core.Files;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// The files in which git keeps what is neither an object nor a ref: HEAD, the reflogs, the config and the state of an
/// operation in progress. No setting makes git wait until they are on the disk (<c>core.fsync</c> knows no such files), so
/// a power failure can leave them empty. git then takes the folder for no repository at all, does not list the last stash
/// any more, or ends a rebase without the commits that remain.
/// </summary>
internal sealed class StateFiles
{
    /// <summary>The directories of a rebase and of a cherry-pick or revert of several commits.</summary>
    private static readonly string[] Operations = ["rebase-merge", "rebase-apply", "sequencer"];

    private static readonly EnumerationOptions AllFiles = new() { AttributesToSkip = 0, IgnoreInaccessible = true };
    private readonly string _gitDirectory;
    private readonly string _commonDirectory;
    private IReadOnlyDictionary<string, Version> _before = FrozenDictionary<string, Version>.Empty;

    private StateFiles(string gitDirectory, string commonDirectory)
    {
        _gitDirectory = gitDirectory;
        _commonDirectory = commonDirectory;
    }

    /// <summary>Call it before a command.</summary>
    public static StateFiles Before(RepositoryContext repository)
    {
        var files = new StateFiles(repository.GitDirectory, repository.CommonDirectory);
        files._before = files.Read();
        return files;
    }

    /// <summary>Writes all of them to the disk.</summary>
    /// <param name="gitDirectory">The git directory of a new repository.</param>
    public static Task FlushAsync(string gitDirectory) => new StateFiles(gitDirectory, gitDirectory).FlushChangedAsync();

    /// <summary>Writes what the command has changed to the disk. Another program may have replaced or deleted a file meanwhile.</summary>
    public Task FlushChangedAsync() =>
        Task.WhenAll(Changed().Select(file => Task.Run(async () =>
        {
            try
            {
                await DiskFlush.FilesAsync([file], CancellationToken.None);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The command has done its work, and it did not wait for these files itself.
            }
        })));

    /// <returns>The files that are new or have changed since.</returns>
    public IReadOnlyList<string> Changed() =>
        [.. Read().Where(file => !_before.TryGetValue(file.Key, out var before) || before != file.Value).Select(file => file.Key)];

    private Dictionary<string, Version> Read()
    {
        var files = new Dictionary<string, Version>(StringComparer.Ordinal);
        string[] directories = [_gitDirectory, .. Operations.Select(name => Path.Combine(_gitDirectory, name)), _commonDirectory];
        foreach (var directory in directories.Distinct(StringComparer.Ordinal))
        {
            AddRange(() => new DirectoryInfo(directory).EnumerateFiles("*", AllFiles).Where(IsState));
        }

        AddRange(() => [new FileInfo(Path.Combine(_gitDirectory, "logs", "HEAD"))]);
        foreach (var name in Refs())
        {
            AddRange(() => [new FileInfo(Path.Combine(_commonDirectory, "logs", name)), new FileInfo(Path.Combine(_commonDirectory, name))]);
        }

        return files;

        void AddRange(Func<IEnumerable<FileInfo>> list)
        {
            try
            {
                foreach (var file in list().Where(file => file.Exists))
                {
                    files[file.FullName] = new Version(file.LastWriteTimeUtc, file.Length);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Most directories are there only during an operation, and another program can end it.
            }
        }
    }

    /// <summary>What a fetch has seen last can be large, and the next fetch writes it again.</summary>
    private static bool IsState(FileInfo file) => file.Extension != ".lock" && file.Name != "FETCH_HEAD";

    /// <summary>The refs whose files a command changes most: git waits for them only since version 2.36, and never for their reflogs.</summary>
    private IEnumerable<string> Refs()
    {
        const string Branch = "ref: refs/heads/";
        yield return "refs/stash";
        if (ReadHead() is { } head && head.StartsWith(Branch, StringComparison.Ordinal) && !head.Contains("..", StringComparison.Ordinal))
        {
            yield return head["ref: ".Length..].TrimEnd();
        }
    }

    private string? ReadHead()
    {
        try
        {
            return SharedFileReader.TryReadText(Path.Combine(_gitDirectory, "HEAD"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private readonly record struct Version(DateTime Written, long Length);
}
