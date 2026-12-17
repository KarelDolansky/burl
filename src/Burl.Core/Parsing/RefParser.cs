using System.Globalization;
using System.Text;
using Burl.Core.Refs;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git for-each-ref --format=<see cref="Format"/></c>: one line per ref with NUL-separated fields.
/// Ref names cannot contain control characters, so lines and fields are unambiguous.
/// </summary>
public static class RefParser
{
    /// <summary>
    /// Ref name, object id and type, peeled object id and type, <c>*</c> for the checked-out branch, symref target,
    /// upstream and its tracking state (<c>ahead 1, behind 2</c>, <c>gone</c>, empty when in sync).
    /// </summary>
    public const string Format =
        "%(refname)%00%(objectname)%00%(objecttype)%00%(*objectname)%00%(*objecttype)%00%(HEAD)%00%(symref)%00%(upstream:short)%00%(upstream:track,nobracket)";

    private const int FieldCount = 9;

    private static readonly (string Prefix, RefKind Kind)[] Namespaces =
    [
        ("refs/heads/", RefKind.Branch),
        ("refs/remotes/", RefKind.RemoteBranch),
        ("refs/tags/", RefKind.Tag),
    ];

    /// <summary>Refs that point at a commit. Symbolic refs (<c>origin/HEAD</c>) and tags of trees or blobs are left out.</summary>
    /// <exception cref="GitOutputException">A line has the wrong number of fields or a ref outside the known namespaces.</exception>
    public static IReadOnlyList<GitRef> Parse(ReadOnlySpan<byte> output)
    {
        var refs = new List<GitRef>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\0');
            if (fields.Length != FieldCount)
            {
                throw new GitOutputException($"git for-each-ref printed a line with {fields.Length} fields instead of {FieldCount}.");
            }

            var (fullName, objectName, objectType, peeledName, peeledType, head, symref) =
                (fields[0], fields[1], fields[2], fields[3], fields[4], fields[5], fields[6]);
            var (upstream, track) = (fields[7], fields[8]);
            if (symref.Length > 0)
            {
                continue;
            }

            var (commit, type) = peeledName.Length > 0 ? (peeledName, peeledType) : (objectName, objectType);
            if (type != "commit")
            {
                continue;
            }

            var (prefix, kind) = Array.Find(Namespaces, n => fullName.StartsWith(n.Prefix, StringComparison.Ordinal));
            if (prefix is null)
            {
                throw new GitOutputException($"git for-each-ref listed '{fullName}', which is outside the requested namespaces.");
            }

            refs.Add(new GitRef(kind, fullName[prefix.Length..], fullName, commit, head == "*")
            {
                Upstream = upstream.Length == 0 ? null : ParseTracking(upstream, track),
            });
        }

        return refs;
    }

    /// <exception cref="GitOutputException">The tracking state is not one git prints.</exception>
    private static UpstreamTracking ParseTracking(string upstream, string track)
    {
        if (track == "gone")
        {
            return new UpstreamTracking(upstream, Gone: true, Ahead: 0, Behind: 0);
        }

        var (ahead, behind) = (0, 0);
        foreach (var part in track.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            var words = part.Split(' ');
            if (words.Length != 2 || !int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                throw new GitOutputException($"git for-each-ref printed the tracking state '{track}'.");
            }

            if (words[0] == "ahead")
            {
                ahead = count;
            }
            else if (words[0] == "behind")
            {
                behind = count;
            }
            else
            {
                throw new GitOutputException($"git for-each-ref printed the tracking state '{track}'.");
            }
        }

        return new UpstreamTracking(upstream, Gone: false, ahead, behind);
    }
}
