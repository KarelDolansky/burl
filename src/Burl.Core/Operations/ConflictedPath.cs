using System.Text;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>A path in conflict, from its entries in the index.</summary>
/// <param name="Head">The version of HEAD (stage 2); null when it has none.</param>
/// <param name="Incoming">The incoming version (stage 3); null when it has none.</param>
/// <param name="IsSubmodule">One of its versions is a submodule.</param>
internal readonly record struct ConflictedPath(ConflictedVersion? Head, ConflictedVersion? Incoming, bool IsSubmodule)
{
    private const string SubmoduleMode = "160000";

    /// <summary>The conflicted paths of the index.</summary>
    public static async Task<IReadOnlyDictionary<string, ConflictedPath>> ReadAllAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["ls-files", "--unmerged", "-z"], cancellationToken);
        return ParseAll(result.StandardOutput.Span);
    }

    /// <summary>Reads the entries of <c>ls-files --unmerged -z</c>: <c>&lt;mode&gt; &lt;object&gt; &lt;stage&gt;\t&lt;path&gt;</c>.</summary>
    public static IReadOnlyDictionary<string, ConflictedPath> ParseAll(ReadOnlySpan<byte> output)
    {
        var paths = new Dictionary<string, ConflictedPath>(StringComparer.Ordinal);
        foreach (var entry in Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t', StringComparison.Ordinal);
            if (tab > 0)
            {
                var path = entry[(tab + 1)..];
                var known = paths.GetValueOrDefault(path);
                var fields = entry[..tab].Split(' ');
                var version = new ConflictedVersion(fields[0], fields[1]);
                paths[path] = new ConflictedPath(
                    fields[2] == "2" ? version : known.Head,
                    fields[2] == "3" ? version : known.Incoming,
                    known.IsSubmodule || version.Mode == SubmoduleMode);
            }
        }

        return paths;
    }
}

/// <summary>One of the versions of a conflicted path.</summary>
/// <param name="Mode">Octal file mode.</param>
/// <param name="ObjectId">Full id of the blob.</param>
internal readonly record struct ConflictedVersion(string Mode, string ObjectId);
