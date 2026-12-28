using System.Text;
using Burl.Core.Repositories;
using Burl.Core.Worktrees;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>
/// git keeps a branch or tag in a file with its name, until <c>git gc</c> moves all of them to one file. A disk that does
/// not tell upper and lower case apart has one file for <c>Topic</c> and <c>topic</c>, and one directory for <c>Fix/one</c>
/// and <c>fix/two</c>. git does not notice: it takes the commits of one branch for those of the other, deletes both when
/// one of them is deleted, and has a branch under another name than HEAD.
/// </summary>
internal static class SharedRefFiles
{
    /// <summary>Checks that a new branch or tag gets its own file, with exactly its name.</summary>
    /// <param name="session">The write.</param>
    /// <param name="name">The full name.</param>
    /// <param name="renamed">The full name of the ref that gets the name; null for a new one.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="RefNameCollidesException">It would share a file or a directory with another one.</exception>
    public static async Task EnsureNewIsApartAsync(WriteSession session, string name, string? renamed, CancellationToken cancellationToken)
    {
        var directory = session.Repository.CommonDirectory;
        if (!IgnoresCase(directory) || Directory.Exists(Path.Combine(directory, "reftable")))
        {
            return;
        }

        var kind = name[..(name.IndexOf('/', "refs/".Length) + 1)];
        var refs = (await ListAsync(session, kind, cancellationToken)).Where(existing => existing != renamed).ToHashSet(StringComparer.Ordinal);
        var directories = Directory.EnumerateDirectories(Path.Combine(directory, "refs"), "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(existing => renamed is null || !renamed.StartsWith(existing + "/", StringComparison.Ordinal));
        if (refs.Concat(directories).FirstOrDefault(existing => Collide(existing, name)) is { } other)
        {
            throw new RefNameCollidesException(ShortName(name), ShortName(other), isFolder: !refs.Contains(other));
        }
    }

    /// <summary>Checks that what git reads, changes or deletes under the name of a ref is that ref and no other.</summary>
    /// <exception cref="RefFileSharedException">git has another name for its file.</exception>
    public static async Task EnsureIsOwnAsync(WriteSession session, string name, CancellationToken cancellationToken)
    {
        if (await FindSharedAsync(session, name, cancellationToken) is { } shared)
        {
            throw shared;
        }
    }

    /// <summary>
    /// Checks that the file of the current branch is not the one of another branch. A branch that git only has in other
    /// letter case is left alone: its commits are the right ones.
    /// </summary>
    /// <exception cref="RefFileSharedException">git takes the commits of another branch for those of the current one.</exception>
    public static async Task EnsureHeadIsOwnAsync(WriteSession session, string head, CancellationToken cancellationToken)
    {
        if (await FindSharedAsync(session, head, cancellationToken) is { IsAnother: true } shared)
        {
            throw shared;
        }
    }

    /// <summary>
    /// Checks that no working tree has the branch checked out under a name in other letter case. git does not find that out,
    /// and would delete or rename the branch as one that is not checked out.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="branch">The full name.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="RefFileSharedException">A HEAD names the branch in other letter case.</exception>
    public static async Task EnsureNotCheckedOutOtherwiseAsync(WriteSession session, string branch, CancellationToken cancellationToken)
    {
        if (!IgnoresCase(session.Repository.CommonDirectory))
        {
            return;
        }

        foreach (var worktree in await WorktreeService.ListAsync(session.Repository, cancellationToken))
        {
            if (worktree.Branch is { } current && current != branch && IsSameButForCase(current, branch) && !await IsListedAsync(session, current, cancellationToken))
            {
                throw new RefFileSharedException(ShortName(current), ShortName(branch), isAnother: false);
            }
        }
    }

    private static async Task<RefFileSharedException?> FindSharedAsync(WriteSession session, string name, CancellationToken cancellationToken) =>
        StoredName(session.Repository.CommonDirectory, name) is { } stored && stored != name
            ? new RefFileSharedException(ShortName(name), ShortName(stored), await IsListedAsync(session, name, cancellationToken))
            : null;

    /// <summary>The name that the file of a ref really has.</summary>
    /// <returns><see langword="null"/> when the ref has no file of its own, or the disk tells letter case apart.</returns>
    private static string? StoredName(string directory, string name)
    {
        if (!IgnoresCase(directory) || !File.Exists(Path.Combine(directory, name)))
        {
            return null;
        }

        var stored = new List<string>();
        foreach (var part in name.Split('/'))
        {
            var entries = Directory.EnumerateFileSystemEntries(Path.Combine([directory, .. stored])).Select(entry => Path.GetFileName(entry)).ToList();
            stored.Add(entries.Contains(part, StringComparer.Ordinal) ? part : entries.Find(entry => IsSameButForCase(entry, part)) ?? part);
        }

        return string.Join('/', stored);
    }

    /// <summary>Whether a ref has exactly this name; <c>rev-parse</c> also finds one in other letter case.</summary>
    public static async Task<bool> IsListedAsync(WriteSession session, string name, CancellationToken cancellationToken) =>
        (await ListAsync(session, name, cancellationToken)).Contains(name, StringComparer.Ordinal);

    private static async Task<IReadOnlyList<string>> ListAsync(WriteSession session, string pattern, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["for-each-ref", "--format=%(refname)", pattern], cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether the first parts that differ are one file or directory.</summary>
    private static bool Collide(string one, string other) =>
        one.Split('/').Zip(other.Split('/')).SkipWhile(parts => parts.First == parts.Second).Take(1).Any(parts => IsSameButForCase(parts.First, parts.Second));

    private static bool IsSameButForCase(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the disk finds the directory <c>refs</c> under a name in other letter case too.</summary>
    internal static bool IgnoresCase(string commonDirectory) => Directory.Exists(Path.Combine(commonDirectory, "REFS"));

    private static string ShortName(string name) => name.Split('/', 3) is ["refs", "heads" or "remotes" or "tags", var shortName] ? shortName : name;
}

/// <summary>The disk does not tell upper and lower case apart, and git would mix up the new branch or tag with another one. Nothing was changed.</summary>
/// <param name="name">The new name.</param>
/// <param name="existing">The other branch or tag.</param>
/// <param name="isFolder">There is only a folder of that name.</param>
public sealed class RefNameCollidesException(string name, string existing, bool isFolder = false)
    : Exception(string.Equals(name, existing, StringComparison.OrdinalIgnoreCase)
        ? $"'{name}' and '{existing}' differ only in upper and lower case, which this disk does not tell apart: git would keep both in one file and mix up their commits. Choose another name."
        : !isFolder && ($"{name}/".StartsWith($"{existing}/", StringComparison.OrdinalIgnoreCase) || $"{existing}/".StartsWith($"{name}/", StringComparison.OrdinalIgnoreCase))
        ? $"'{name}' and '{existing}' cannot both exist: this disk does not tell upper and lower case apart, so one would be a folder in place of the other. Choose another name, or rename '{existing}' first."
        : $"This disk does not tell upper and lower case apart, so git would put '{name}' into the folder of '{existing}' and later not find it under its name. Write the folder as in '{existing}', or rename that one first.")
{
    public string Name => name;

    public string Existing => existing;
}

/// <summary>git has the file of another name for a branch or tag, on a disk that does not tell upper and lower case apart. Nothing was changed.</summary>
/// <param name="name">The name git was going to use.</param>
/// <param name="stored">The name of the file.</param>
/// <param name="isAnother">There are two of them.</param>
public sealed class RefFileSharedException(string name, string stored, bool isAnother)
    : Exception(isAnother
        ? $"'{name}' and '{stored}' differ only in upper and lower case, which this disk does not tell apart, so git takes the commits of '{stored}' for those of '{name}'. Nothing was changed. To separate them, run 'git pack-refs --all' in the folder, then rename one of them."
        : $"The branch '{name}' is stored as '{stored}', because this disk does not tell upper and lower case apart. git would take it for a branch without commits after its next cleanup. Nothing was changed. Switch to '{stored}' first.")
{
    public string Name => name;

    public string Stored => stored;

    public bool IsAnother => isAnother;
}
