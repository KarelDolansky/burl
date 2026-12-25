using System.Text;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>A path in conflict, from its entries in the index.</summary>
/// <param name="InHead">HEAD has the file (stage 2).</param>
/// <param name="InIncoming">The incoming version has the file (stage 3).</param>
/// <param name="IsSubmodule">One of its versions is a submodule.</param>
internal readonly record struct ConflictedPath(bool InHead, bool InIncoming, bool IsSubmodule)
{
    private const string SubmoduleMode = "160000 ";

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
                paths[path] = new ConflictedPath(
                    known.InHead || entry[tab - 1] == '2',
                    known.InIncoming || entry[tab - 1] == '3',
                    known.IsSubmodule || entry.StartsWith(SubmoduleMode, StringComparison.Ordinal));
            }
        }

        return paths;
    }
}
