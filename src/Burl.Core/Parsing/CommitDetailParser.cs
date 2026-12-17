using System.Globalization;
using System.Text;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>Parses <c>git show -s --format=<see cref="Format"/></c>: eleven NUL-separated fields, the message last.</summary>
public static class CommitDetailParser
{
    /// <summary>Id, parents, author name, e-mail, date, committer name, e-mail, date, signature status, signer, message.</summary>
    public const string Format = "format:%H%x00%P%x00%an%x00%ae%x00%aI%x00%cn%x00%ce%x00%cI%x00%G?%x00%GS%x00%B";

    private const int FieldCount = 11;

    /// <summary>The commit without its files.</summary>
    /// <exception cref="GitOutputException">The output has the wrong number of fields, a bad date or an unknown signature status.</exception>
    public static CommitDetail Parse(ReadOnlySpan<byte> output)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        if (fields.Length != FieldCount)
        {
            throw new GitOutputException($"git show printed {fields.Length} fields instead of {FieldCount}.");
        }

        return new CommitDetail(
            fields[0],
            fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            new Identity(fields[2], fields[3], ParseDate(fields[4])),
            new Identity(fields[5], fields[6], ParseDate(fields[7])),
            fields[10],
            new CommitSignature(ParseStatus(fields[8]), fields[9].Length == 0 ? null : fields[9]),
            []);
    }

    private static DateTimeOffset ParseDate(string value) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new GitOutputException($"git show printed the date '{value}', which is not a strict ISO 8601 date.");

    private static SignatureStatus ParseStatus(string value) => value switch
    {
        "N" => SignatureStatus.None,
        "G" => SignatureStatus.Good,
        "U" => SignatureStatus.GoodUnknownValidity,
        "X" => SignatureStatus.GoodExpiredSignature,
        "Y" => SignatureStatus.GoodExpiredKey,
        "R" => SignatureStatus.GoodRevokedKey,
        "B" => SignatureStatus.Bad,
        "E" => SignatureStatus.CannotCheck,
        _ => throw new GitOutputException($"git show printed the signature status '{value}'."),
    };
}
