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
    /// Ref name, object id and type, peeled object id and type, <c>*</c> for the checked-out branch, symref target, the
    /// short name of the upstream, then subject, author name and committer date of the object and of the peeled object
    /// (an annotated tag's own fields describe the tag). Ahead/behind is not part of it: git walks the history of every
    /// branch for it (<see cref="Refs.UpstreamTrackingService"/> computes it for the branches asked for).
    /// </summary>
    public const string Format =
        "%(refname)%00%(objectname)%00%(objecttype)%00%(*objectname)%00%(*objecttype)%00%(HEAD)%00%(symref)%00%(upstream:short)" +
        "%00%(contents:subject)%00%(authorname)%00%(committerdate:unix)%00%(*contents:subject)%00%(*authorname)%00%(*committerdate:unix)";

    private const int FieldCount = 14;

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
            var upstream = fields[7];
            if (symref.Length > 0)
            {
                continue;
            }

            var peeled = peeledName.Length > 0;
            var (commit, type) = peeled ? (peeledName, peeledType) : (objectName, objectType);
            if (type != "commit")
            {
                continue;
            }

            var (prefix, kind) = Array.Find(Namespaces, n => fullName.StartsWith(n.Prefix, StringComparison.Ordinal));
            if (prefix is null)
            {
                throw new GitOutputException($"git for-each-ref listed '{fullName}', which is outside the requested namespaces.");
            }

            var tip = peeled ? fields.AsSpan(11, 3) : fields.AsSpan(8, 3);
            refs.Add(new GitRef(kind, fullName[prefix.Length..], fullName, commit, head == "*")
            {
                Upstream = upstream.Length == 0 ? null : upstream,
                Tip = new RefTip(tip[0], tip[1], ParseUnixTime(tip[2], fullName)),
            });
        }

        return refs;
    }

    private static DateTimeOffset ParseUnixTime(string value, string fullName) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : throw new GitOutputException($"git for-each-ref printed '{value}' as the committer date of '{fullName}'.");
}
