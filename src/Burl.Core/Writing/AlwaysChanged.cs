using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// Files that git takes for changed right after it has written them, because it would store them in another form than the
/// repository has them: texts with CR LF that <c>.gitattributes</c> calls text, files that Git LFS should have, and those
/// from before another filter or encoding was set. A stash with one of them does not come back: the file is changed again
/// as soon as git has put the changes aside, and git does not overwrite a changed file, so it applies nothing of the stash.
/// </summary>
internal static class AlwaysChanged
{
    private const string GitLfs = "lfs";
    private const int AtOnce = 4;

    /// <summary>Makes git merge such files by their contents, once they are committed in the right form.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> MergeSettings { get; } = [new("merge.renormalize", "true")];

    /// <summary>Checks what git is going to write when it has put changes aside.</summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">What brings the changed files back to a commit.</param>
    /// <param name="byUser">The user makes the stash and can choose the files.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="AlwaysChangedException">The changes would not come back.</exception>
    public static async Task EnsureNoneAsync(WriteSession session, TreeChanges changes, bool byUser, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, changes, cancellationToken) is { Count: > 0 } found)
        {
            throw AlwaysChangedException.NotDone(found, byUser);
        }
    }

    /// <summary>Finds such files.</summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">Their contents, and the commit whose attributes count.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, TreeChanges changes, CancellationToken cancellationToken)
    {
        var contents = changes.Contents.Where(content => !content.IsLink).ToList();
        var attributes = await GitAttributes.ReadAsync(session, contents.Select(content => content.Path), changes.Commit, cancellationToken);
        var found = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(contents, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken }, async (content, token) =>
        {
            if (attributes.TryGetValue(content.Path, out var known) && await IsStoredOtherwiseAsync(session, content, known, changes.Commit, token))
            {
                found.Add(content.Path);
            }
        });
        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Finds files that a stash of some files leaves changed because it takes a <c>.gitattributes</c> with them: git writes
    /// them with those attributes still, and then compares them without.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">Their contents, and the commit whose attributes count afterwards.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<string>> FindWrittenWithOldAttributesAsync(WriteSession session, TreeChanges changes, CancellationToken cancellationToken)
    {
        var contents = changes.Contents.Where(content => !content.IsLink).ToList();
        var before = await GitAttributes.ReadAsync(session, contents.Select(content => content.Path), commit: null, cancellationToken);
        var after = await GitAttributes.ReadAsync(session, contents.Select(content => content.Path), changes.Commit, cancellationToken);
        var found = new List<string>();
        foreach (var content in contents)
        {
            if (before.TryGetValue(content.Path, out var old) && after.TryGetValue(content.Path, out var attributes)
                && old.Any(attribute => attributes[attribute.Key] != attribute.Value)
                && await ReadAsync(session, content, cancellationToken) is { } bytes
                && await IsChangedByGitAsync(session, content, bytes, attributes, writtenWith: null, changes.Commit, cancellationToken))
            {
                found.Add(content.Path);
            }
        }

        return found;
    }

    private static async Task<ReadOnlyMemory<byte>?> ReadAsync(WriteSession session, WrittenContent content, CancellationToken cancellationToken)
    {
        try
        {
            return (await session.Repository.Objects.ReadAsync(content.ObjectId, cancellationToken))?.Content;
        }
        catch (GitObjectTooLargeException)
        {
            return null;
        }
    }

    private static async Task<bool> IsStoredOtherwiseAsync(
        WriteSession session, WrittenContent content, IReadOnlyDictionary<string, string> attributes, string? commit, CancellationToken cancellationToken)
    {
        var isText = session.LineEndings.StoresNoCarriageReturns(attributes);
        var isFiltered = session.LineEndings.HasFilter(attributes);
        var isLfs = isFiltered && attributes["filter"] == GitLfs;
        var isEncoded = attributes["working-tree-encoding"] is not ("unspecified" or "unset" or "set");
        var hasIdent = attributes["ident"] == "set";
        if (!isText && !isFiltered && !isEncoded && !hasIdent)
        {
            return false;
        }

        var objects = session.Repository.Objects;
        if (await objects.GetInfoAsync(content.ObjectId, cancellationToken) is not { Size: > 0 } info)
        {
            return false;
        }

        if (isLfs && info.Size > LfsPointerParser.MaxPointerSize)
        {
            return true;
        }

        if (await ReadAsync(session, content, cancellationToken) is not { } bytes)
        {
            return false;
        }

        if (isLfs)
        {
            return !LfsPointerParser.TryParse(bytes.Span, out _);
        }

        if (isText && HasCarriageReturns(bytes))
        {
            return true;
        }

        return (isFiltered || isEncoded || (hasIdent && bytes.Span.IndexOf("$Id:"u8) >= 0))
            && await IsChangedByGitAsync(session, content, bytes, attributes, commit, commit, cancellationToken);
    }

    /// <summary>Whether git stores a content in another form after it has written it.</summary>
    /// <param name="session">The write.</param>
    /// <param name="content">The file.</param>
    /// <param name="bytes">What the repository has.</param>
    /// <param name="attributes">Those with which git stores it.</param>
    /// <param name="writtenWith">The commit whose attributes count when git writes it; null for those of the working tree.</param>
    /// <param name="storedWith">The same for storing it.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    private static async Task<bool> IsChangedByGitAsync(
        WriteSession session,
        WrittenContent content,
        ReadOnlyMemory<byte> bytes,
        IReadOnlyDictionary<string, string> attributes,
        string? writtenWith,
        string? storedWith,
        CancellationToken cancellationToken)
    {
        // hash-object does not know that git keeps the CR LF of a file that has them in the index already, when it looks for texts itself.
        // With a filter it is not known which of the two took them away.
        var id = await StoreAgainAsync(session, content, writtenWith, storedWith, cancellationToken);
        return id != content.ObjectId
            && !(HasCarriageReturns(bytes)
                && session.LineEndings.IsAuto(attributes)
                && !session.LineEndings.HasFilter(attributes)
                && id == FileObjectId.Of(WithLineFeeds(bytes.Span), content.ObjectId.Length));
    }

    private static bool HasCarriageReturns(ReadOnlyMemory<byte> bytes) => bytes.Span.IndexOf("\r\n"u8) >= 0;

    /// <summary>Lets git convert a content as for the working tree and then back.</summary>
    /// <returns>The id that the content would get; its own when git cannot convert it, which the write then says itself.</returns>
    private static async Task<string> StoreAgainAsync(
        WriteSession session, WrittenContent content, string? writtenWith, string? storedWith, CancellationToken cancellationToken)
    {
        if (content.Path.Contains('\n', StringComparison.Ordinal))
        {
            return content.ObjectId;
        }

        try
        {
            using var request = new MemoryStream(Encoding.UTF8.GetBytes($"{content.ObjectId} {content.Path}\n"));
            var written = await session.ConvertAsync(
                ["cat-file", "--batch", "--filters"], WriteInput.None with { StandardInput = request, ConfigOverrides = GitAttributes.SettingsOf(writtenWith) }, cancellationToken);

            // <id> <type> <size> LF <content> LF
            var output = written.StandardOutput;
            var start = output.Span.IndexOf((byte)'\n') + 1;
            using var file = new MemoryStream(output[start..^1].ToArray());
            var stored = await session.ConvertAsync(
                ["hash-object", "--stdin", "--path", content.Path], WriteInput.None with { StandardInput = file, ConfigOverrides = GitAttributes.SettingsOf(storedWith) }, cancellationToken);
            return Encoding.ASCII.GetString(stored.StandardOutput.Span).Trim();
        }
        catch (GitCommandFailedException)
        {
            return content.ObjectId;
        }
    }

    private static byte[] WithLineFeeds(ReadOnlySpan<byte> content)
    {
        var result = new byte[content.Length];
        var length = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] != '\r' || i + 1 == content.Length || content[i + 1] != '\n')
            {
                result[length++] = content[i];
            }
        }

        return result[..length];
    }
}

/// <summary>git takes files for changed right after it has written them, so it cannot bring a stash with them back.</summary>
public sealed class AlwaysChangedException : Exception
{
    private AlwaysChangedException(string message, IReadOnlyList<string> paths, bool isStashKept)
        : base(message)
    {
        Paths = paths;
        IsStashKept = isStashKept;
    }

    public IReadOnlyList<string> Paths { get; }

    /// <summary>A stash was not applied and is still in the list; otherwise no stash was made.</summary>
    public bool IsStashKept { get; }

    internal static AlwaysChangedException NotDone(IReadOnlyList<string> paths, bool byUser) => new(
        $"Nothing was done: git would put your changes aside and could not bring them back. {Cause(paths)} Commit {Them(paths)} first{(byUser ? ", or stash only other files" : ", then try again")}.",
        paths,
        isStashKept: false);

    internal static AlwaysChangedException NotApplied(IReadOnlyList<string> paths) => new(
        $"The stash was not applied and is still in the list. {Cause(paths)} Commit {Them(paths)}, then apply the stash again.",
        paths,
        isStashKept: true);

    private static string Cause(IReadOnlyList<string> paths) =>
        $"It takes {FilesInTheWayException.Name(paths)} for changed even right after it has written {Them(paths)}: the repository does not have {Them(paths)} in the form that .gitattributes asks for (line endings, an encoding, or a filter such as Git LFS).";

    private static string Them(IReadOnlyList<string> paths) => paths.Count == 1 ? "it" : "them";
}
