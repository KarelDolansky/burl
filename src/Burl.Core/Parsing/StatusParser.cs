using System.Globalization;
using System.Text;
using Burl.Core.Models;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git status --porcelain=v2 -z [--branch]</c>. Records are NUL-terminated and paths are not quoted;
/// a rename record is followed by a second record holding the original path.
/// </summary>
public static class StatusParser
{
    private const string BranchHeader = "# branch.";

    /// <exception cref="GitOutputException">The output contains a record the parser does not know.</exception>
    public static WorkingTreeStatus Parse(ReadOnlySpan<byte> output)
    {
        var records = SplitRecords(output);
        var entries = new List<StatusEntry>();
        string? commit = null;
        string? head = null;
        string? upstream = null;
        int? ahead = null;
        int? behind = null;

        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (record.StartsWith(BranchHeader, StringComparison.Ordinal))
            {
                var (key, value) = SplitOnce(record[BranchHeader.Length..], record);
                switch (key)
                {
                    case "oid":
                        commit = value == "(initial)" ? null : value;
                        break;
                    case "head":
                        head = value == "(detached)" ? null : value;
                        break;
                    case "upstream":
                        upstream = value;
                        break;
                    case "ab":
                        (ahead, behind) = ParseAheadBehind(value, record);
                        break;
                    default:
                        // Headers added by newer git versions carry nothing the status view needs.
                        break;
                }

                continue;
            }

            if (record.StartsWith("# ", StringComparison.Ordinal))
            {
                continue;
            }

            switch (record.Length > 1 && record[1] == ' ' ? record[0] : '\0')
            {
                case '1':
                    entries.Add(ParseOrdinary(record));
                    break;
                case '2':
                    if (++i >= records.Count)
                    {
                        throw Unexpected("a rename record without its original path", record);
                    }

                    entries.Add(ParseRenamed(record, records[i]));
                    break;
                case 'u':
                    entries.Add(ParseUnmerged(record));
                    break;
                case '?':
                    entries.Add(new StatusEntry(StatusEntryKind.Untracked, record[2..]));
                    break;
                case '!':
                    entries.Add(new StatusEntry(StatusEntryKind.Ignored, record[2..]));
                    break;
                default:
                    throw Unexpected("an unknown record", record);
            }
        }

        return new WorkingTreeStatus(new BranchStatus(commit, head, upstream, ahead, behind), entries);
    }

    // 1 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <path>
    private static StatusEntry ParseOrdinary(string record)
    {
        var fields = Fields(record, 9);
        return new StatusEntry(
            StatusEntryKind.Changed,
            fields[8],
            Index: Change(fields[1][0], record),
            Worktree: Change(fields[1][1], record),
            Submodule: Submodule(fields[2], record),
            HeadMode: fields[3],
            IndexMode: fields[4],
            WorktreeMode: fields[5],
            HeadObject: fields[6],
            IndexObject: fields[7]);
    }

    // 2 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <X><score> <path> NUL <origPath>
    private static StatusEntry ParseRenamed(string record, string originalPath)
    {
        var fields = Fields(record, 10);
        var score = fields[8];
        if (score.Length < 2 || score[0] is not ('R' or 'C')
            || !int.TryParse(score.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var similarity))
        {
            throw Unexpected("an invalid rename score", record);
        }

        return new StatusEntry(
            StatusEntryKind.RenamedOrCopied,
            fields[9],
            Index: Change(fields[1][0], record),
            Worktree: Change(fields[1][1], record),
            OriginalPath: originalPath,
            Submodule: Submodule(fields[2], record),
            HeadMode: fields[3],
            IndexMode: fields[4],
            WorktreeMode: fields[5],
            HeadObject: fields[6],
            IndexObject: fields[7],
            Similarity: similarity);
    }

    // u <XY> <sub> <m1> <m2> <m3> <mW> <h1> <h2> <h3> <path>
    private static StatusEntry ParseUnmerged(string record)
    {
        var fields = Fields(record, 11);
        var conflict = fields[1] switch
        {
            "DD" => ConflictKind.BothDeleted,
            "AU" => ConflictKind.AddedByUs,
            "UD" => ConflictKind.DeletedByThem,
            "UA" => ConflictKind.AddedByThem,
            "DU" => ConflictKind.DeletedByUs,
            "AA" => ConflictKind.BothAdded,
            "UU" => ConflictKind.BothModified,
            _ => throw Unexpected("an unknown conflict state", record),
        };

        return new StatusEntry(
            StatusEntryKind.Unmerged,
            fields[10],
            Index: FileChange.Unmerged,
            Worktree: FileChange.Unmerged,
            Conflict: conflict,
            Submodule: Submodule(fields[2], record),
            HeadMode: fields[3],
            IndexMode: fields[4],
            TheirsMode: fields[5],
            WorktreeMode: fields[6],
            HeadObject: fields[7],
            IndexObject: fields[8],
            TheirsObject: fields[9]);
    }

    private static FileChange Change(char letter, string record) => letter switch
    {
        '.' => FileChange.Unmodified,
        'M' => FileChange.Modified,
        'T' => FileChange.TypeChanged,
        'A' => FileChange.Added,
        'D' => FileChange.Deleted,
        'R' => FileChange.Renamed,
        'C' => FileChange.Copied,
        'U' => FileChange.Unmerged,
        _ => throw Unexpected($"an unknown change letter '{letter}'", record),
    };

    private static SubmoduleState? Submodule(string field, string record)
    {
        if (field == "N...")
        {
            return null;
        }

        if (field.Length != 4 || field[0] != 'S')
        {
            throw Unexpected("an invalid submodule field", record);
        }

        return new SubmoduleState(field[1] == 'C', field[2] == 'M', field[3] == 'U');
    }

    private static (int Ahead, int Behind) ParseAheadBehind(string value, string record)
    {
        var parts = value.Split(' ');
        if (parts.Length == 2
            && parts[0].StartsWith('+') && int.TryParse(parts[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var ahead)
            && parts[1].StartsWith('-') && int.TryParse(parts[1].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var behind))
        {
            return (ahead, behind);
        }

        throw Unexpected("an invalid ahead/behind header", record);
    }

    private static string[] Fields(string record, int count)
    {
        var fields = record.Split(' ', count);
        if (fields.Length != count || fields[1].Length != 2 || fields[count - 1].Length == 0)
        {
            throw Unexpected($"a record without its {count} fields", record);
        }

        return fields;
    }

    private static (string Key, string Value) SplitOnce(string text, string record)
    {
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0)
        {
            throw Unexpected("a header without a value", record);
        }

        return (text[..space], text[(space + 1)..]);
    }

    private static List<string> SplitRecords(ReadOnlySpan<byte> output)
    {
        var records = new List<string>();
        while (!output.IsEmpty)
        {
            var end = output.IndexOf((byte)0);
            if (end < 0)
            {
                throw new GitOutputException("git status output does not end with a NUL terminator; was -z passed?");
            }

            records.Add(Encoding.UTF8.GetString(output[..end]));
            output = output[(end + 1)..];
        }

        return records;
    }

    private static GitOutputException Unexpected(string what, string record) =>
        new($"git status printed {what}: '{record}'.");
}
