using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;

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
    private const int MaxBytesAtOnce = 1024 * 1024;

    /// <summary>Checks the changed files that git is going to store and then to set back.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Changed, deleted and untracked files.</param>
    /// <param name="commit">The commit whose attributes count; null for those of the working tree.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="BinaryAsTextException">git would damage some of them.</exception>
    public static async Task EnsureNoneAsync(WriteSession session, IEnumerable<string> files, string? commit, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, files, commit, cancellationToken) is { Count: > 0 } damaged)
        {
            throw BinaryAsTextException.NotDone(damaged);
        }
    }

    /// <summary>Finds the files that do not come back from the repository with the bytes they have in the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Files of the working tree; missing ones and links are left out.</param>
    /// <param name="commit">The commit whose attributes count; null for those of the working tree.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IEnumerable<string> files, string? commit, CancellationToken cancellationToken)
    {
        var binaries = new ConcurrentDictionary<string, LineFeeds>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(files, Limit(cancellationToken), async (file, token) =>
        {
            if (await LineFeedsOfBinaryAsync(session, file, token) is not LineFeeds.None and var found)
            {
                binaries[file] = found;
            }
        });
        return await SelectAsync(session, [.. binaries.Keys], (file, attributes) => session.LineEndings.Change(binaries[file], attributes), commit, cancellationToken);
    }

    /// <summary>
    /// Compares contents that git has put into the working tree with the files, for line feeds that it has converted. The
    /// attributes do not tell: an old git writes the new files of a stash by the attributes from before the stash. Other bytes
    /// do not tell either, because git may have merged the file.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="from">The commit that the contents were changed from. git also finds a file under a new name.</param>
    /// <param name="contents">What git was to write.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<WrittenComparison> CompareAsync(
        WriteSession session, string from, IReadOnlyList<WrittenContent> contents, CancellationToken cancellationToken)
    {
        var files = contents.Where(content => !content.IsLink).ToList();
        var absent = files.Where(content => !IsThere(content.Path)).Select(content => content.Path).ToList();
        if (absent.Count > 0)
        {
            var renamed = await TreeChanges.RenamesToIndexAsync(session, from, cancellationToken);
            files = [.. files.Select(content => content with { Path = IsThere(content.Path) ? content.Path : renamed.GetValueOrDefault(content.Path, content.Path) })];
            absent = [.. files.Where(content => !IsThere(content.Path)).Select(content => content.Path)];
        }

        var changed = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(files, Limit(cancellationToken), async (content, token) =>
        {
            if (await LineFeedsOfBinaryAsync(session, content.Path, token) is not LineFeeds.None and var written
                && await FileObjectId.OfAsync(LocationOf(session, content.Path), content.ObjectId.Length, token) != content.ObjectId
                && (await ScanAsync(session, content.ObjectId, token)).LineFeeds is var stored
                && ((written == LineFeeds.WithCarriageReturn && stored.HasFlag(LineFeeds.Alone)) || (written == LineFeeds.Alone && stored.HasFlag(LineFeeds.WithCarriageReturn))))
            {
                changed.Add(content.Path);
            }
        });
        var attributes = await GitAttributes.ReadAsync(session, changed, commit: null, cancellationToken);
        var converted = attributes.Where(file => !session.LineEndings.IsChangedBefore(file.Value)).ToList();
        return new WrittenComparison(
            Sorted(converted.Select(file => file.Key)),
            Sorted(converted.Where(file => !session.LineEndings.StoresNoCarriageReturns(file.Value)).Select(file => file.Key)),
            Sorted(absent));

        bool IsThere(string path) => FileType.Of(LocationOf(session, path)) is not (FileKind.Missing or FileKind.Directory);
    }

    /// <summary>
    /// Checks changes that a merge or rebase has put aside, before it brings them back: the settings and the attributes can be
    /// others than when it put them aside.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">The contents that git has put aside.</param>
    /// <param name="returning">How they come back.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="BinaryAsTextException">git would bring some of them back with other bytes.</exception>
    public static Task EnsureNoneComesBackAsync(
        WriteSession session, IReadOnlyList<WrittenContent> changes, ReturningChanges returning, CancellationToken cancellationToken)
    {
        var contents = changes.Where(content => !content.IsLink).ToDictionary(content => content.Path, content => content.ObjectId, StringComparer.Ordinal);
        return EnsureNoneComesBackAsync(
            session,
            contents.Keys,
            returning,
            session.LineEndings.AddsCarriageReturns,
            async (file, token) => await ScanAsync(session, contents[file], token) is { IsBinary: true } content ? content.LineFeeds : LineFeeds.None,
            cancellationToken);
    }

    /// <summary>The same for changes that git is going to put aside.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Changed and deleted files.</param>
    /// <param name="returning">How they come back.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="BinaryAsTextException">git would bring some of them back with other bytes.</exception>
    public static Task EnsureNoneComesBackAsync(
        WriteSession session, IReadOnlyList<string> files, ReturningChanges returning, CancellationToken cancellationToken) =>
        EnsureNoneComesBackAsync(
            session,
            files,
            returning,
            attributes => !session.LineEndings.IsChangedBefore(attributes) && session.LineEndings.AddsCarriageReturns(attributes),
            (file, token) => LineFeedsOfBinaryAsync(session, file, token),
            cancellationToken);

    /// <summary>Reads only the files that git would convert, because the contents can be large.</summary>
    private static async Task EnsureNoneComesBackAsync(
        WriteSession session,
        IReadOnlyCollection<string> files,
        ReturningChanges returning,
        Func<IReadOnlyDictionary<string, string>, bool> isConverted,
        Func<string, CancellationToken, Task<LineFeeds>> lineFeedsOfBinary,
        CancellationToken cancellationToken)
    {
        var attributes = await GitAttributes.ReadAsync(session, files.Select(returning.NameOf), returning.Commit, cancellationToken);
        var damaged = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(files.Where(file => attributes.TryGetValue(returning.NameOf(file), out var found) && isConverted(found)), Limit(cancellationToken), async (file, token) =>
        {
            if ((await lineFeedsOfBinary(file, token)).HasFlag(LineFeeds.Alone))
            {
                damaged.Add(file);
            }
        });
        if (!damaged.IsEmpty)
        {
            throw BinaryAsTextException.NotBroughtBack(Sorted(damaged), session.Repository);
        }
    }

    private static IReadOnlyList<string> Sorted(IEnumerable<string> paths) => [.. paths.Order(StringComparer.Ordinal)];

    private static ParallelOptions Limit(CancellationToken cancellationToken) => new() { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken };

    private static string LocationOf(WriteSession session, string file) => Path.Combine(session.Repository.WorkingTree!, file);

    /// <summary>Selects files by their attributes.</summary>
    private static async Task<IReadOnlyList<string>> SelectAsync(
        WriteSession session, string[] files, Func<string, IReadOnlyDictionary<string, string>, bool> isSelected, string? commit, CancellationToken cancellationToken)
    {
        var attributes = await GitAttributes.ReadAsync(session, files, commit, cancellationToken);
        return Sorted(attributes.Where(file => isSelected(file.Key, file.Value)).Select(file => file.Key));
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

    /// <summary>Reads what the repository has. A content that is not there counts as empty.</summary>
    private static async Task<ContentScan> ScanAsync(WriteSession session, string blob, CancellationToken cancellationToken)
    {
        var content = new ContentScan();
        var repository = session.Repository;
        if (await repository.Objects.GetInfoAsync(blob, cancellationToken) is not { } info)
        {
            return content;
        }

        if (info.Size > MaxBytesAtOnce)
        {
            await repository.Runner.RunStreamingAsync(repository.Request("cat-file", "blob", blob), (output, token) => ScanAsync(content, output, token), cancellationToken);
        }
        else if (await repository.Objects.ReadAsync(blob, cancellationToken) is { } found)
        {
            content.Add(found.Content.Span);
        }

        return content;
    }

    private static async Task ScanAsync(ContentScan content, Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            content.Add(buffer.AsSpan(0, read));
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

        public bool IsDecided => _hasNul && LineFeeds == (LineFeeds.Alone | LineFeeds.WithCarriageReturn);

        public bool IsBinary => _hasNul || _printable / 128 < _nonPrintable - (_last == EndOfText ? 1 : 0);

        public void Add(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                switch (value)
                {
                    case (byte)'\n':
                        LineFeeds |= _last == '\r' ? LineFeeds.WithCarriageReturn : LineFeeds.Alone;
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

/// <summary>What became of contents that git has put into the working tree.</summary>
/// <param name="Converted">The files with other line endings than the contents.</param>
/// <param name="ConvertedBefore">Those of them that git does not convert any more. When it has not written them now, it takes them for unchanged all the same.</param>
/// <param name="Absent">The files that are not there, under a new name either.</param>
internal sealed record WrittenComparison(IReadOnlyList<string> Converted, IReadOnlyList<string> ConvertedBefore, IReadOnlyList<string> Absent);

/// <summary>What git did to binary files that <c>.gitattributes</c> calls text.</summary>
public enum BinaryDamage
{
    /// <summary>Nothing: Burl did not start the write.</summary>
    Prevented,

    /// <summary>It damaged them when it applied a stash, which is still in the list.</summary>
    StashApplied,

    /// <summary>It damaged them when it brought back changes that it had put aside itself; a stash has them as they were.</summary>
    BroughtBack,
}

/// <summary>git damages binary files that <c>.gitattributes</c> calls text, when it stores them or writes them again.</summary>
public sealed class BinaryAsTextException : Exception
{
    private BinaryAsTextException(string message, IReadOnlyList<string> paths, BinaryDamage damage, Exception? inner = null)
        : base(message, inner)
    {
        Paths = paths;
        Damage = damage;
    }

    public IReadOnlyList<string> Paths { get; }

    public BinaryDamage Damage { get; }

    internal static BinaryAsTextException NotDone(IReadOnlyList<string> paths) => new(
        $"Nothing was done: git would damage {FilesInTheWayException.Name(paths)} when it puts your changes aside. {Cause(paths)} Add {Line(paths)} at the end of .gitattributes, then try again.",
        paths,
        BinaryDamage.Prevented);

    internal static BinaryAsTextException NotBroughtBack(IReadOnlyList<string> paths, RepositoryContext repository) => new(
        $"Nothing was done: git would damage {FilesInTheWayException.Name(paths)} when it brings back the changes that it puts aside. {Cause(paths)} Add {Line(paths)} at the end of {OwnAttributesOf(repository)}, then try again.",
        paths,
        BinaryDamage.Prevented);

    internal static BinaryAsTextException Applied(IReadOnlyList<string> paths) => new(
        $"The stash is applied, but git damaged {FilesInTheWayException.Name(paths)}, so the stash is kept. {Cause(paths)} Commit a .gitattributes that ends with {Line(paths)}, discard the other changes and apply the stash again.",
        paths,
        BinaryDamage.StashApplied);

    /// <param name="paths">The damaged files.</param>
    /// <param name="commit">The commit that has them as they were.</param>
    /// <param name="place">Where the commit is.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="inner">Why git stopped; null when it did not.</param>
    internal static BinaryAsTextException BroughtBack(IReadOnlyList<string> paths, string commit, StashPlace place, RepositoryContext repository, Exception? inner) => new(
        $"git brought back the changes that it had put aside, but damaged {FilesInTheWayException.Name(paths)}. {Cause(paths)} "
        + (place == StashPlace.List
            ? "The newest stash, 'autostash', has the changes as they were."
            : $"The commit {commit} has the changes as they were, but it is not in the list of stashes. Run 'git stash store {commit}'.")
        + $" Add {Line(paths)} at the end of {OwnAttributesOf(repository)}, discard the changes in the folder and apply the stash.",
        paths,
        BinaryDamage.BroughtBack,
        inner);

    internal static string Cause(IReadOnlyList<string> paths) => paths.Count == 1
        ? "It is a binary file, but .gitattributes calls it text, so git converts line endings in it."
        : "They are binary files, but .gitattributes calls them text, so git converts line endings in them.";

    /// <summary>
    /// The file that counts more than every <c>.gitattributes</c>, whatever git checks out. In a linked worktree and in a
    /// submodule <c>.git</c> is not the directory that has it.
    /// </summary>
    private static string OwnAttributesOf(RepositoryContext repository) =>
        repository.CommonDirectory == Path.Combine(repository.WorkingTree!, ".git")
            ? ".git/info/attributes"
            : Path.Combine(repository.CommonDirectory, "info", "attributes");

    /// <summary>What <c>.gitattributes</c> needs.</summary>
    internal static string Line(IReadOnlyList<string> paths) => $"a line such as '{PatternOf(paths[0])} -text'";

    private static string PatternOf(string path)
    {
        var pattern = Path.GetExtension(path) is { Length: > 1 } extension ? "*" + extension : Path.GetFileName(path);
        return pattern.Contains(' ', StringComparison.Ordinal) ? $"\"{pattern}\"" : pattern;
    }
}
