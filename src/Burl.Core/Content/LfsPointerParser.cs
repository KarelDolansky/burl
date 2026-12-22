using System.Globalization;
using System.Text;

namespace Burl.Core.Content;

/// <summary>Recognises Git LFS pointer files (spec v1). No <c>git lfs</c> command is ever run.</summary>
public static class LfsPointerParser
{
    /// <summary>Pointers are small; anything larger is real content.</summary>
    public const int MaxPointerSize = 1024;

    private const string VersionLine = "version https://git-lfs.github.com/spec/v1";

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

    /// <summary>Where git-lfs keeps the object: <c>lfs/objects/&lt;oid[0:2]&gt;/&lt;oid[2:4]&gt;/&lt;oid&gt;</c> in the common git directory.</summary>
    public static string LocalObjectPath(Files.IRepositoryFiles files, string commonGitDirectory, LfsPointer lfs)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(lfs);
        return files.Combine(commonGitDirectory, "lfs", "objects", lfs.Oid[..2], lfs.Oid[2..4], lfs.Oid);
    }
}
