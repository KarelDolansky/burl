using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Files;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Refs;

/// <summary>
/// Finds a file with many refs that a power failure left empty or cut off: git does not wait until it is on the disk, but
/// deletes the files of the single refs. It takes the refs of an empty one for deleted, says nothing, and deletes their
/// commits when it cleans up.
/// </summary>
internal static partial class DamagedRefFiles
{
    private const string Refs = "refs/";
    private const string Heads = Refs + "heads/";
    private const string PackedRefs = "packed-refs";
    private const string Tables = "reftable";
    private const string TableList = "tables.list";
    private const string Effect = "They bring back the branches that have a reflog, and what the servers have.";

    private static readonly EnumerationOptions AllFiles = new() { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = true };

    private enum FileEnd
    {
        /// <summary>Also when the file is not there or cannot be read, which git notices itself.</summary>
        Whole,
        Empty,
        CutOff,
    }

    /// <summary>A repository on a server is only read there, so nothing gets lost.</summary>
    /// <exception cref="RefsDamagedException">There is one.</exception>
    public static void EnsureNone(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsRemote)
        {
            return;
        }

        foreach (var directory in new[] { repository.GitDirectory, repository.CommonDirectory }.Distinct(StringComparer.Ordinal))
        {
            EnsureTables(Path.Combine(directory, Tables));
        }

        EnsurePackedRefs(repository.CommonDirectory);
    }

    private static void EnsureTables(string directory)
    {
        var end = EndOf(Path.Combine(directory, TableList));
        if (end != FileEnd.Whole && TablesIn(directory) is { Count: > 0 } tables)
        {
            throw new RefsDamagedException(
                $"{Tables}/{TableList}",
                $"which names the files that hold the branches and tags, is {Describe(end)}",
                $"To go on, replace what is in the file '{Path.Combine(directory, TableList)}' with these lines:",
                tables);
        }
    }

    /// <summary>The names of the files that belong together: one that git made of several others has their numbers.</summary>
    private static List<string> TablesIn(string directory)
    {
        var chosen = new List<string>();
        var last = -1L;
        foreach (var (first, end, name) in Directory.EnumerateFiles(directory)
            .Select(file => TableName().Match(Path.GetFileName(file)))
            .Where(match => match.Success)
            .Select(match => (First: Number(match, "first"), End: Number(match, "last"), match.Value))
            .OrderBy(table => table.First)
            .ThenByDescending(table => table.End))
        {
            if (first > last)
            {
                chosen.Add(name);
                last = end;
            }
        }

        return chosen;
    }

    private static long Number(Match match, string group) => long.Parse(match.Groups[group].ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private static void EnsurePackedRefs(string directory)
    {
        var file = Path.Combine(directory, PackedRefs);
        var end = EndOf(file);
        if (end == FileEnd.Whole)
        {
            return;
        }

        var lost = LostIn(directory, end == FileEnd.Empty ? string.Empty : SharedFileReader.TryReadText(file) ?? string.Empty);
        if (end == FileEnd.Empty && lost.Count == 0)
        {
            // Other programs than git leave it like this when they delete the last ref in it.
            return;
        }

        var branches = lost.Where(name => name.StartsWith(Heads, StringComparison.Ordinal)).ToLookup(name => PlainName().IsMatch(name));
        string[] commands =
        [
            .. branches[true]
                .Select(name => (Name: name[Heads.Length..], Commit: LastCommitOf(directory, name)))
                .Where(branch => branch.Commit is not null)
                .Select(branch => $"git branch {branch.Name} {branch.Commit}"),
            .. branches[false].Any() ? [$"# {branches[false].Count()} more with unusual names: see {Path.Combine(directory, "logs", "refs", "heads")}"] : Array.Empty<string>(),
            "git fetch --all --tags",
        ];
        var repair = end == FileEnd.Empty
            ? $"To go on, run the commands below in a terminal, then delete the file '{file}'. {Effect}"
            : $"To go on, make a copy of the file '{file}' and delete each line in it that is not whole, or the file when none is. Then run the commands below in a terminal. {Effect}";
        throw new RefsDamagedException(PackedRefs, $"which holds branches and tags, is {Describe(end)}", repair, commands);
    }

    /// <summary>git deletes the reflog of a ref with the ref, so one that is left tells of a ref that got lost.</summary>
    /// <param name="directory">The git directory shared by all worktrees.</param>
    /// <param name="packed">What is left of the packed refs.</param>
    private static List<string> LostIn(string directory, string packed)
    {
        var logs = Path.Combine(directory, "logs");
        var root = Path.Combine(logs, "refs");
        if (!Directory.Exists(root))
        {
            return [];
        }

        var kept = packed.Split('\n')[..^1].Select(line => line.Split(' ', 2)).Where(fields => fields.Length == 2).Select(fields => fields[1]).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. Directory.EnumerateFiles(root, "*", AllFiles)
                .Select(file => Path.GetRelativePath(logs, file).Replace(Path.DirectorySeparatorChar, '/'))
                .Where(name => !kept.Contains(name) && !File.Exists(Path.Combine(directory, name)))
                .Order(StringComparer.Ordinal),
        ];
    }

    private static string? LastCommitOf(string directory, string name)
    {
        try
        {
            using var stream = SharedFileReader.TryOpen(Path.Combine(directory, "logs", name));
            using var content = new MemoryStream();
            stream?.CopyTo(content);
            return ReflogParser.ParseFile(content.ToArray()).FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FileEnd EndOf(string file)
    {
        try
        {
            using var stream = SharedFileReader.TryOpen(file);
            if (stream is null)
            {
                return FileEnd.Whole;
            }

            if (stream.Length == 0)
            {
                return FileEnd.Empty;
            }

            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() == '\n' ? FileEnd.Whole : FileEnd.CutOff;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return FileEnd.Whole;
        }
    }

    private static string Describe(FileEnd end) => end == FileEnd.Empty ? "empty" : "damaged";

    /// <summary>
    /// A name that no shell reads as anything else. The repository may come from somebody else, and the user is asked to run
    /// a command with the name.
    /// </summary>
    [GeneratedRegex("^refs/heads/[\\p{L}\\p{Nd}_][\\p{L}\\p{Nd}_./+=-]*$(?<!\n)", RegexOptions.CultureInvariant)]
    private static partial Regex PlainName();

    [GeneratedRegex("^0x(?<first>[0-9a-f]{12})-0x(?<last>[0-9a-f]{12})-[0-9a-f]+\\.ref$", RegexOptions.CultureInvariant)]
    private static partial Regex TableName();
}

/// <summary>git lost branches and tags with a damaged file. Nothing is written until it is repaired.</summary>
/// <param name="file">The path of the file in the git directory.</param>
/// <param name="damage">What the file is for and what is wrong with it.</param>
/// <param name="advice">How to go on, before <paramref name="lines"/>.</param>
/// <param name="lines">What to run or to write.</param>
public sealed class RefsDamagedException(string file, string damage, string advice, IReadOnlyList<string> lines)
    : Exception($"The file '{file}' in the git directory, {damage}, as after a power failure. git takes the branches and tags for deleted, and its next clean-up deletes commits that only they have, so Burl changes nothing until the file is repaired. {advice}")
{
    public string File => file;

    public IReadOnlyList<string> Lines => lines;
}
