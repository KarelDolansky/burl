using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// Binary files that <c>.gitattributes</c> calls text, as <c>* text</c> or <c>* eol=lf</c> does with all files. git converts
/// their line endings then, so it stores other bytes than the file has, or brings back others than it stored. It warns of
/// that, but goes on. With <c>text=auto</c> it looks at the content itself.
/// </summary>
internal static partial class BinaryAsText
{
    private const int BufferSize = 81920;
    private const int AtOnce = 4;
    private static readonly string[] Attributes = ["text", "crlf", "eol", "filter", "working-tree-encoding"];

    /// <summary>Checks the changed files that git is going to store and then to set back.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Changed, deleted and untracked files.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="BinaryAsTextException">git would damage some of them.</exception>
    public static async Task EnsureNoneAsync(WriteSession session, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, files, cancellationToken) is { Count: > 0 } damaged)
        {
            throw BinaryAsTextException.NotDone(damaged);
        }
    }

    /// <summary>Finds the files that do not come back from the repository with the bytes they have in the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Files of the working tree; missing ones and links are left out.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        var binaries = new ConcurrentDictionary<string, LineFeeds>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(files, Limit(cancellationToken), async (file, token) =>
        {
            if (await LineFeedsOfBinaryAsync(session, file, token) is not LineFeeds.None and var found)
            {
                binaries[file] = found;
            }
        });
        return await SelectAsync(session, [.. binaries.Keys], (file, attributes) => session.LineEndings.Change(binaries[file], attributes), cancellationToken);
    }

    /// <summary>
    /// Finds the files that git has written with other bytes than the repository has. The attributes do not tell: an old git
    /// writes the new files of a stash by the attributes from before the stash.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="contents">What git was to write.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<string>> FindWrittenAsync(WriteSession session, IEnumerable<WrittenContent> contents, CancellationToken cancellationToken)
    {
        var changed = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(contents.Where(content => !content.IsLink), Limit(cancellationToken), async (content, token) =>
        {
            if (await LineFeedsOfBinaryAsync(session, content.Path, token) is not LineFeeds.None
                && await FileObjectId.OfAsync(LocationOf(session, content.Path), content.ObjectId.Length, token) != content.ObjectId)
            {
                changed.Add(content.Path);
            }
        });
        return await SelectAsync(session, [.. changed], (_, attributes) => !session.LineEndings.IsChangedBefore(attributes), cancellationToken);
    }

    private static ParallelOptions Limit(CancellationToken cancellationToken) => new() { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken };

    private static string LocationOf(WriteSession session, string file) => Path.Combine(session.Repository.WorkingTree!, file);

    /// <summary>Selects files by their attributes.</summary>
    private static async Task<IReadOnlyList<string>> SelectAsync(
        WriteSession session, string[] files, Func<string, IReadOnlyDictionary<string, string>, bool> isSelected, CancellationToken cancellationToken)
    {
        if (files.Length == 0)
        {
            return [];
        }

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files.Select(file => file + '\0'))));
        var result = await session.ReadAsync(["check-attr", "-z", "--stdin", .. Attributes], input, cancellationToken);

        // <path> NUL <attribute> NUL <value> NUL
        return
        [
            .. Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0').Chunk(3).Where(answer => answer.Length == 3)
                .GroupBy(answer => answer[0], StringComparer.Ordinal)
                .Where(file => isSelected(file.Key, file.ToDictionary(answer => answer[1], answer => answer[2], StringComparer.Ordinal)))
                .Select(file => file.Key)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>The files that git warns of when it stores them (stable in the C locale), texts included.</summary>
    /// <param name="standardError">What <c>add</c> or <c>stash create</c> wrote.</param>
    public static IReadOnlyList<string> Reported(string standardError) =>
        [.. Warning().Matches(standardError).Select(warning => warning.Groups["path"].Value).Distinct(StringComparer.Ordinal)];

    /// <returns><see cref="LineFeeds.None"/> also for a text and for a file that is gone or that git cannot read either.</returns>
    private static async Task<LineFeeds> LineFeedsOfBinaryAsync(WriteSession session, string file, CancellationToken cancellationToken)
    {
        var location = LocationOf(session, file);
        if (FileType.Of(location) != FileKind.Regular)
        {
            return LineFeeds.None;
        }

        try
        {
            await using var stream = SharedFileReader.TryOpen(location);
            if (stream is null)
            {
                return LineFeeds.None;
            }

            var content = new ContentScan();
            var buffer = new byte[BufferSize];
            int read;
            while (!content.IsDecided && (read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                content.Add(buffer.AsSpan(0, read));
            }

            return content.IsBinary ? content.LineFeeds : LineFeeds.None;
        }
        catch (UnauthorizedAccessException)
        {
            return LineFeeds.None;
        }
    }

    // git 2.37 changed the wording.
    [GeneratedRegex(@"^warning: (?:in the working copy of '(?<path>.+)', (?:CRLF|LF) will be replaced by (?:CRLF|LF) the next time Git touches it|(?:CRLF|LF) will be replaced by (?:CRLF|LF) in (?<path>.+)\.)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Warning();

    /// <summary>
    /// Tells a binary content from a text as git does it for <c>text=auto</c>, except that a carriage return alone does not
    /// make it binary: that is a text with damaged line endings.
    /// </summary>
    private sealed class ContentScan
    {
        private const byte EndOfText = 0x1A;
        private long _printable;
        private long _nonPrintable;
        private bool _hasNul;
        private byte _last;

        public LineFeeds LineFeeds { get; private set; }

        public bool IsDecided => _hasNul && LineFeeds == LineFeeds.WithCarriageReturn;

        public bool IsBinary => _hasNul || _printable / 128 < _nonPrintable - (_last == EndOfText ? 1 : 0);

        public void Add(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                switch (value)
                {
                    case (byte)'\n':
                        LineFeeds = _last == '\r' || LineFeeds == LineFeeds.WithCarriageReturn ? LineFeeds.WithCarriageReturn : LineFeeds.Alone;
                        break;
                    case (byte)'\r':
                        break;
                    case 0:
                        _hasNul = true;
                        break;
                    case (byte)'\b' or (byte)'\t' or (byte)'\f' or 0x1B:
                        _printable++;
                        break;
                    case < 0x20 or 0x7F:
                        _nonPrintable++;
                        break;
                    default:
                        _printable++;
                        break;
                }

                _last = value;
            }
        }
    }
}

/// <summary>git damages binary files that <c>.gitattributes</c> calls text, when it stores them or writes them again.</summary>
public sealed class BinaryAsTextException : Exception
{
    private BinaryAsTextException(BinaryAsTextStage stage, IReadOnlyList<string> paths, string message)
        : base(message)
    {
        Stage = stage;
        Paths = paths;
    }

    public BinaryAsTextStage Stage { get; }

    public IReadOnlyList<string> Paths { get; }

    internal static BinaryAsTextException NotDone(IReadOnlyList<string> paths) => new(
        BinaryAsTextStage.NotDone,
        paths,
        $"Nothing was done: git would damage {FilesInTheWayException.Name(paths)} when it puts your changes aside. {Cause(paths)} Add {Line(paths)} at the end of .gitattributes, then try again.");

    internal static BinaryAsTextException Staged(IReadOnlyList<string> paths) => new(
        BinaryAsTextStage.Staged,
        paths,
        $"The files are staged, but not with the bytes that {FilesInTheWayException.Name(paths)} {(paths.Count == 1 ? "has" : "have")} in the folder. {Cause(paths)} Do not commit that: add {Line(paths)} at the end of .gitattributes, then unstage {(paths.Count == 1 ? "the file and stage it" : "these files and stage them")} again.");

    internal static BinaryAsTextException Applied(IReadOnlyList<string> paths) => new(
        BinaryAsTextStage.Applied,
        paths,
        $"The stash is applied, but git damaged {FilesInTheWayException.Name(paths)}, so the stash is kept. {Cause(paths)} Commit a .gitattributes that ends with {Line(paths)}, discard the other changes and apply the stash again.");

    private static string Cause(IReadOnlyList<string> paths) => paths.Count == 1
        ? "It is a binary file, but .gitattributes calls it text, so git converts line endings in it."
        : "They are binary files, but .gitattributes calls them text, so git converts line endings in them.";

    private static string Line(IReadOnlyList<string> paths) => $"a line such as '{PatternOf(paths[0])} -text'";

    private static string PatternOf(string path)
    {
        var pattern = Path.GetExtension(path) is { Length: > 1 } extension ? "*" + extension : Path.GetFileName(path);
        return pattern.Contains(' ', StringComparison.Ordinal) ? $"\"{pattern}\"" : pattern;
    }
}

/// <summary>When Burl found that git damages a binary file.</summary>
public enum BinaryAsTextStage
{
    /// <summary>Before git started.</summary>
    NotDone,

    /// <summary>The files are staged; those of the working tree are as before.</summary>
    Staged,

    /// <summary>A stash is applied and still in the list.</summary>
    Applied,
}
