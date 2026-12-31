using System.Text;

namespace Burl.Core.Writing;

/// <summary>A path that a write creates or replaces.</summary>
/// <param name="Path">Relative to the top level.</param>
/// <param name="IsSubmodule">git creates only the directory of a submodule.</param>
internal readonly record struct WrittenFile(string Path, bool IsSubmodule);

/// <summary>What a commit has in a file.</summary>
/// <param name="Path">Relative to the top level.</param>
/// <param name="ObjectId">Full id of the blob.</param>
/// <param name="IsLink">The file is a symbolic link, and the blob its target.</param>
internal readonly record struct WrittenContent(string Path, string ObjectId, bool IsLink);

/// <summary>The files in which commits differ, as <c>--raw</c> lists them. A renamed file is one deleted and one added.</summary>
/// <param name="Written">Added or changed files.</param>
/// <param name="Added">The paths of the added ones, also of files that replace a submodule.</param>
/// <param name="Deleted">The paths of deleted files.</param>
/// <param name="Contents">The contents of the added and changed files; submodules have none.</param>
internal sealed record TreeChanges(
    IReadOnlyList<WrittenFile> Written,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Deleted,
    IReadOnlyList<WrittenContent> Contents)
{
    /// <summary>The contents before, of the changed, conflicted and deleted files.</summary>
    public IReadOnlyList<WrittenContent> OldContents { get; init; } = [];

    /// <summary>The commit that has the contents, and whose attributes count for them; null for those of the working tree.</summary>
    public string? Commit { get; init; }

    /// <summary>What a write puts into the files that takes the changes back.</summary>
    /// <param name="commit">The commit that they are made from.</param>
    public TreeChanges ContentsBefore(string commit) => new([], [], [], OldContents) { Commit = commit };

    /// <summary>Whether anything changes, also a submodule.</summary>
    public bool IsAny => Written.Count + Deleted.Count > 0;

    /// <summary>The paths of all changed files. git leaves the files of a submodule alone.</summary>
    public IEnumerable<string> Files => Written.Where(file => !file.IsSubmodule).Select(file => file.Path).Concat(Deleted);

    /// <summary>The added files, and those that replace a submodule.</summary>
    public HashSet<WrittenFile> NewFiles
    {
        get
        {
            var added = Added.ToHashSet(StringComparer.Ordinal);
            return [.. Written.Where(file => added.Contains(file.Path))];
        }
    }

    /// <summary>How many files are compared with as many others to find the renamed ones.</summary>
    public const int RenameLimit = 1000;

    private const string LinkMode = "120000";
    private const string SubmoduleMode = "160000";
    private const string NoFileMode = "000000";
    private static readonly IReadOnlyList<string> Format = ["--raw", "--no-abbrev", "-z", "--no-renames"];

    /// <summary>The files of a commit that the index does not have, or has a submodule in place of.</summary>
    public static async Task<HashSet<WrittenFile>> NotInIndexAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--cached", "-R", .. Format, "--diff-filter=AT", commit, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes.NewFiles;
    }

    /// <summary>What changes from one commit to another.</summary>
    public static async Task<TreeChanges> BetweenAsync(WriteSession session, string from, string to, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", .. Format, from, to, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes with { Commit = to };
    }

    /// <summary>What changes from a commit to the index.</summary>
    public static async Task<TreeChanges> ToIndexAsync(WriteSession session, string from, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--cached", .. Format, from, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes;
    }

    /// <summary>What is staged: what changes from HEAD to the index, before the first commit everything in it.</summary>
    public static async Task<TreeChanges> StagedAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--cached", .. Format, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes;
    }

    /// <summary>What changes when the index goes back to a commit.</summary>
    public static async Task<TreeChanges> FromIndexAsync(WriteSession session, string to, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--cached", "-R", .. Format, to, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes with { Commit = to };
    }

    /// <summary>What a write takes from the index and puts into files.</summary>
    public static TreeChanges Of(IEnumerable<(string Path, string Mode, string ObjectId)> files) =>
        new([], [], [], [.. files.Select(file => new WrittenContent(file.Path, file.ObjectId, file.Mode == LinkMode))]);

    /// <summary>What changes when the tracked files of the working tree go back to a commit, or to the index when it is null.</summary>
    public static async Task<TreeChanges> FromWorkingTreeAsync(WriteSession session, string? to, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> commit = to is null ? [] : [to];
        var result = await session.ReadAsync(["diff", "-R", .. Format, .. commit, "--"], cancellationToken);
        return Parse(result.StandardOutput.Span)[0].Changes with { Commit = to };
    }

    /// <summary>The new names, by the old ones, of files that were renamed from a commit to the index.</summary>
    public static Task<IReadOnlyDictionary<string, string>> RenamesToIndexAsync(WriteSession session, string from, CancellationToken cancellationToken) =>
        RenamesAsync(session, ["--cached", from], cancellationToken);

    /// <summary>The new names, by the old ones, of files that were renamed from one commit to another.</summary>
    public static Task<IReadOnlyDictionary<string, string>> RenamesAsync(WriteSession session, string from, string to, CancellationToken cancellationToken) =>
        RenamesAsync(session, [from, to], cancellationToken);

    private static async Task<IReadOnlyDictionary<string, string>> RenamesAsync(WriteSession session, IReadOnlyList<string> sides, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--name-status", "-z", "-M", $"-l{RenameLimit}", "--diff-filter=R", .. sides, "--"], cancellationToken);
        var fields = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return fields.Chunk(3).ToDictionary(rename => rename[1], rename => rename[2], StringComparer.Ordinal);
    }

    /// <summary>What each commit of a range changes. A merge changes nothing itself, like in a rebase.</summary>
    public static Task<IReadOnlyList<MergeStep>> OfRangeAsync(WriteSession session, string range, CancellationToken cancellationToken) =>
        StepsAsync(session, [range], reverted: false, cancellationToken);

    /// <summary>What each of the commits changes when it is applied, or taken back.</summary>
    public static Task<IReadOnlyList<MergeStep>> OfAsync(WriteSession session, IReadOnlyList<string> commits, bool reverted, CancellationToken cancellationToken) =>
        StepsAsync(session, ["--no-walk", "-m", "--first-parent", .. commits], reverted, cancellationToken);

    private static async Task<IReadOnlyList<MergeStep>> StepsAsync(WriteSession session, IReadOnlyList<string> revisions, bool reverted, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> direction = reverted ? ["-R"] : [];
        var result = await session.ReadAsync(["log", "--format=%H %P", .. direction, .. Format, .. revisions, "--"], cancellationToken);
        return
        [
            .. from part in Parse(result.StandardOutput.Span)
               where part.Commit.Length > 0
               let ids = part.Commit.Split(' ', StringSplitOptions.RemoveEmptyEntries)
               let parent = ids.Length > 1 ? ids[1] : null
               select reverted
                   ? new MergeStep(ids[0], parent, part.Changes with { Commit = parent })
                   : new MergeStep(parent, ids[0], part.Changes with { Commit = ids[0] }),
        ];
    }

    /// <summary>
    /// Reads <c>:&lt;old mode&gt; &lt;new mode&gt; &lt;old id&gt; &lt;new id&gt; &lt;status&gt;</c> and the path, each ended by NUL. In a log the line of
    /// the commit comes before its files; the first part is what stands before any commit.
    /// </summary>
    private static List<(string Commit, TreeChanges Changes)> Parse(ReadOnlySpan<byte> output)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        var (written, added, deleted, contents, old) = (new List<WrittenFile>(), new List<string>(), new List<string>(), new List<WrittenContent>(), new List<WrittenContent>());
        var parts = new List<(string Commit, TreeChanges Changes)> { ("", new TreeChanges(written, added, deleted, contents) { OldContents = old }) };
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i].TrimStart('\n');
            if (field.Length == 0)
            {
                continue;
            }

            if (field[0] != ':')
            {
                (written, added, deleted, contents, old) = ([], [], [], [], []);
                parts.Add((field, new TreeChanges(written, added, deleted, contents) { OldContents = old }));
                continue;
            }

            var change = field[1..].Split(' ');
            var path = fields[++i];
            if (change[4] is "M" or "T" or "D" or "U" && change[0] is not (SubmoduleMode or NoFileMode))
            {
                old.Add(new WrittenContent(path, change[2], change[0] == LinkMode));
            }

            if (change[4] == "D")
            {
                deleted.Add(path);
                continue;
            }

            var isSubmodule = change[1] == SubmoduleMode;
            written.Add(new WrittenFile(path, isSubmodule));

            // A conflicted file has no content in the index; when it goes back to a commit, git prints that one as the old side.
            var (mode, id) = change[4] == "U" ? (change[0], change[2]) : (change[1], change[3]);
            if (mode is not (SubmoduleMode or NoFileMode))
            {
                contents.Add(new WrittenContent(path, id, mode == LinkMode));
            }

            if (change[4] == "A" || (change[0] == SubmoduleMode && !isSubmodule))
            {
                added.Add(path);
            }
        }

        return parts;
    }
}
