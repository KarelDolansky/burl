using System.Text;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>What <c>.gitattributes</c> say of the conversion of files.</summary>
internal static class GitAttributes
{
    private const string FileName = ".gitattributes";
    private static readonly string[] Names = ["text", "crlf", "eol", "filter", "ident", "working-tree-encoding"];

    /// <summary>Reads the attributes of files, by their paths.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Relative to the top level.</param>
    /// <param name="commit">The commit whose attributes count; null for those of the working tree.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ReadAsync(
        WriteSession session, IEnumerable<string> files, string? commit, CancellationToken cancellationToken) =>
        ReadAsync(session, files, [], commit, cancellationToken);

    /// <summary>
    /// Finds the files that git writes otherwise than the <c>.gitattributes</c> of the working tree say: it writes by those
    /// of the index, as long as there are any.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Relative to the top level.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static Task<IReadOnlyList<string>> FindOtherwiseInIndexAsync(WriteSession session, IEnumerable<string> files, CancellationToken cancellationToken) =>
        CompareWithIndexAsync(session, files, (inFolder, inIndex) => inFolder.All(attribute => inIndex[attribute.Key] == attribute.Value), cancellationToken);

    /// <summary>Finds the files to which the <c>.gitattributes</c> of the index give another filter or encoding than those of the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Relative to the top level.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static Task<IReadOnlyList<string>> FindOtherwiseConvertedInIndexAsync(WriteSession session, IEnumerable<string> files, CancellationToken cancellationToken) =>
        CompareWithIndexAsync(
            session, files, (inFolder, inIndex) => session.LineEndings.ConversionOf(inFolder) == session.LineEndings.ConversionOf(inIndex), cancellationToken);

    private static async Task<IReadOnlyList<string>> CompareWithIndexAsync(
        WriteSession session,
        IEnumerable<string> files,
        Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>, bool> areSame,
        CancellationToken cancellationToken)
    {
        var compared = files.ToList();
        var inFolder = ReadAsync(session, compared, commit: null, cancellationToken);
        var inIndex = ReadAsync(session, compared, ["--cached"], commit: null, cancellationToken);
        await Task.WhenAll(inFolder, inIndex);
        return [.. inFolder.Result
            .Where(file => inIndex.Result.TryGetValue(file.Key, out var other) && !areSame(file.Value, other))
            .Select(file => file.Key)
            .Order(StringComparer.Ordinal)];
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ReadAsync(
        WriteSession session, IEnumerable<string> files, IReadOnlyList<string> options, string? commit, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files.Distinct(StringComparer.Ordinal).Select(file => file + '\0'))));
        if (input.Length == 0)
        {
            return new Dictionary<string, IReadOnlyDictionary<string, string>>();
        }

        var result = await session.ReadAsync(["check-attr", .. options, "-z", "--stdin", .. Names], input, SettingsOf(commit), cancellationToken);

        // <path> NUL <attribute> NUL <value> NUL
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0').Chunk(3).Where(answer => answer.Length == 3)
            .GroupBy(answer => answer[0], StringComparer.Ordinal)
            .ToDictionary(
                file => file.Key,
                IReadOnlyDictionary<string, string> (file) => file.ToDictionary(answer => answer[1], answer => answer[2], StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    /// <summary>Tells which attributes count while changes are put aside: a <c>.gitattributes</c> that is not put aside too stays.</summary>
    /// <param name="files">The files that are put aside.</param>
    /// <param name="commit">What they go back to.</param>
    /// <returns>The commit whose attributes count; null for those of the working tree.</returns>
    public static string? SourceWithout(IEnumerable<string> files, string? commit) =>
        files.Any(IsFile) ? commit : null;

    /// <summary>Whether a path is a <c>.gitattributes</c>.</summary>
    public static bool IsFile(string path) => path == FileName || path.EndsWith('/' + FileName, StringComparison.Ordinal);

    /// <summary>The paths where a <c>.gitattributes</c> counts for a file.</summary>
    public static IEnumerable<string> CountingFor(string file) =>
        RepositoryPath.DirectoriesOf(file).Select(directory => $"{directory}/{FileName}").Prepend(FileName);

    /// <summary>Whether a <c>.gitattributes</c> counts for a file: it is in the folder of the file, or above.</summary>
    public static bool Counts(string attributes, string file) => file.StartsWith(attributes[..^FileName.Length], StringComparison.Ordinal);

    /// <summary>
    /// Makes git use the attributes of a commit, which git older than 2.43 ignores and takes those of the working tree. Both
    /// are the same unless the write changes <c>.gitattributes</c>.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> SettingsOf(string? commit) => commit is null ? [] : [new("attr.tree", commit)];
}
