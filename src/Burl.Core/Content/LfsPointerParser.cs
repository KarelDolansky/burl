using System.Globalization;
using System.Text;

namespace Burl.Core.Content;

/// <summary>Recognises Git LFS pointer files (spec v1). No <c>git lfs</c> command is ever run.</summary>
public static class LfsPointerParser
{
    /// <summary>Pointers are small; anything larger is real content.</summary>
    public const int MaxPointerSize = 1024;

    /// <summary>The version, the object, its size and up to ten extensions.</summary>
    private const int MaxPointerLines = 13;

    private const string VersionLine = "version https://git-lfs.github.com/spec/v1";

    private static ReadOnlySpan<byte> ObjectLine => "oid sha256:"u8;

    public static bool TryParse(ReadOnlySpan<byte> content, out LfsPointer lfs)
    {
        lfs = new LfsPointer(string.Empty, 0);
        if (content.Length > MaxPointerSize || !content.StartsWith(Encoding.ASCII.GetBytes(VersionLine + "\n")))
        {
            return false;
        }

        string? oid = null;
        long? size = null;
        foreach (var line in Encoding.ASCII.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("oid sha256:", StringComparison.Ordinal))
            {
                var hex = line["oid sha256:".Length..];
                if (hex.Length == 64 && hex.All(char.IsAsciiHexDigitLower))
                {
                    oid = hex;
                }
            }
            else if (line.StartsWith("size ", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                size = parsed;
            }
        }

        if (oid is null || size is null)
        {
            return false;
        }

        lfs = new LfsPointer(oid, size.Value);
        return true;
    }

    /// <summary>
    /// Whether one side of a <c>git diff -U0</c> of one file is a pointer: its changed lines are lines of a pointer, near
    /// its start. A change of the object leaves the version line out, so the pointer itself cannot be read from the diff.
    /// </summary>
    public static bool IsInDiff(ReadOnlySpan<byte> diff) =>
        diff.IndexOf(ObjectLine) >= 0 && (IsPointerSide(diff, (byte)'-') || IsPointerSide(diff, (byte)'+'));

    private static bool IsPointerSide(ReadOnlySpan<byte> diff, byte side)
    {
        var inHunk = false;
        var changed = 0;
        var hasObject = false;
        while (!diff.IsEmpty)
        {
            var end = diff.IndexOf((byte)'\n');
            var line = end < 0 ? diff : diff[..end];
            diff = end < 0 ? [] : diff[(end + 1)..];
            if (line.StartsWith("@@ "u8))
            {
                inHunk = true;
            }
            else if (inHunk && !line.IsEmpty && line[0] == side)
            {
                var content = line[1..];
                var isObject = content.StartsWith(ObjectLine);
                hasObject |= isObject;
                if (++changed > MaxPointerLines
                    || !(isObject || content.StartsWith("size "u8) || content.StartsWith("ext-"u8) || content.StartsWith("version "u8)))
                {
                    return false;
                }
            }
        }

        return hasObject;
    }

    /// <summary>Where git-lfs keeps the object: <c>lfs/objects/&lt;oid[0:2]&gt;/&lt;oid[2:4]&gt;/&lt;oid&gt;</c> in the common git directory.</summary>
    public static string LocalObjectPath(Files.IRepositoryFiles files, string commonGitDirectory, LfsPointer lfs)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(lfs);
        return files.Combine(commonGitDirectory, "lfs", "objects", lfs.Oid[..2], lfs.Oid[2..4], lfs.Oid);
    }
}
