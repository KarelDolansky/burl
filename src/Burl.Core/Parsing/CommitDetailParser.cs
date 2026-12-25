using System.Text;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git show --format=<see cref="Format"/></c> with <see cref="FileChangeCounts.Arguments"/>: eleven
/// NUL-terminated fields, the message last, then, when the commit changed files, a line feed and the files.
/// </summary>
public static class CommitDetailParser
{
    /// <summary>
    /// Id, parents, author name, e-mail, raw date, committer name, e-mail, raw date, signature status, signer, message.
    /// The people are as <c>.mailmap</c> maps them.
    /// </summary>
    public const string Format = "format:%H%x00%P%x00%aN%x00%aE%x00%ad%x00%cN%x00%cE%x00%cd%x00%G?%x00%GS%x00%B%x00";

    private const int FieldCount = 11;

    /// <exception cref="GitOutputException">The output is malformed or has an unknown signature status.</exception>
    public static CommitDetail Parse(ReadOnlySpan<byte> output)
    {
        var fields = new string[FieldCount];
        for (var i = 0; i < FieldCount; i++)
        {
            var end = output.IndexOf((byte)0);
            if (end < 0)
            {
                throw new GitOutputException($"git show printed {i} fields instead of {FieldCount}.");
            }

            fields[i] = Encoding.UTF8.GetString(output[..end]);
            output = output[(end + 1)..];
        }

        if (!output.IsEmpty && output[0] != (byte)'\n')
        {
            throw new GitOutputException("git show printed no line feed between the message and the files.");
        }

        return new CommitDetail(
            fields[0],
            fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            new Identity(IdentityText.Parse(fields[2]), IdentityText.Parse(fields[3]), CommitDate.Parse(fields[4])),
            new Identity(IdentityText.Parse(fields[5]), IdentityText.Parse(fields[6]), CommitDate.Parse(fields[7])),
            fields[10],
            new CommitSignature(ParseStatus(fields[8]), fields[9].Length == 0 ? null : fields[9]),
            FileChangeCounts.Parse(output.IsEmpty ? output : output[1..]));
    }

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
