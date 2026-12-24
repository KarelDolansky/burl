using System.Buffers;
using System.Globalization;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>The history of one file (<c>git log --follow</c>) and of a range of its lines (<c>git log -L</c>).</summary>
public static class FileHistoryService
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// A page of the commits that changed <paramref name="file"/>, newest first, following renames, while git finds them:
    /// fewer than <paramref name="take"/> mean the end of the history. As with <c>git log --follow</c>, merge commits are
    /// not listed. git counts the commits of other files for <c>--skip</c> when it follows renames, so the commits before
    /// the page are read too.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Skip is negative or take is outside 1 to <see cref="LogQuery.MaxTake"/>.</exception>
    public static IAsyncEnumerable<FileRevision> StreamFileHistoryAsync(
        RepositoryContext repository,
        CommitFile file,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(file);
        ValidatePage(skip, take);
        return GitOutputReader.ReadAsync<FileRevision>(
            repository.Runner,
            repository.Request(
                "log",
                "-z",
                "--format=" + LogParser.Format,
                "--name-status",
                "--follow",
                "-M",
                MaxCount((long)skip + take),
                file.Commit,
                "--",
                file.Entry.Path),
            async (output, writer, token) =>
            {
                var position = 0;
                await foreach (var revision in FileLogParser.ReadAsync(output, token))
                {
                    if (position++ >= skip)
                    {
                        await writer.WriteAsync(revision, token);
                    }
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// A page of the commits that changed lines <paramref name="startLine"/> to <paramref name="endLine"/> of the
    /// file, newest first, as <c>git log -L</c> tracks the range back through edits and renames.
    /// </summary>
    /// <param name="repository">The repository.</param>
    /// <param name="revision">The revision whose lines are meant.</param>
    /// <param name="path">The file's path at that revision.</param>
    /// <param name="startLine">First line, from 1; at most the number of lines of the file.</param>
    /// <param name="endLine">Last line, at least <paramref name="startLine"/>; clamped to the end of the file.</param>
    /// <param name="skip">Commits to skip from the start.</param>
    /// <param name="take">Most commits to return.</param>
    /// <param name="cancellationToken">Stops git.</param>
    /// <exception cref="ArgumentOutOfRangeException">The range or the page is out of bounds.</exception>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<LineHistoryPage> GetLineHistoryAsync(
        RepositoryContext repository,
        string revision,
        string path,
        int startLine,
        int endLine,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        ValidatePage(skip, take);
        var range = await ResolveLineRangeAsync(repository, revision, path, startLine, endLine, cancellationToken);
        var file = range.File;
        var result = await repository.Runner.RunAsync(
            repository.Request("log", "-z", "--format=" + LogParser.Format, "-s", RangeArgument(range), Skip(skip), MaxCount((long)take + 1), file.Commit, "--"),
            cancellationToken);
        var commits = LogParser.Parse(result.StandardOutput.Span);
        return new LineHistoryPage(file.Commit, file.Entry.Path, startLine, range.EndLine, [.. commits.Take(take)], commits.Count > take);
    }

    /// <summary>
    /// How <paramref name="commit"/>, one of the commits of <see cref="GetLineHistoryAsync"/> for the same range, changed
    /// the lines: the hunks of <c>git log -L … -p</c> for it, read until its patch ends.
    /// </summary>
    /// <exception cref="ArgumentException">The commit is not a full id or is not in the history of the lines.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The range is out of bounds.</exception>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<LineRangeDiff> GetLineDiffAsync(
        RepositoryContext repository,
        string revision,
        string path,
        int startLine,
        int endLine,
        string commit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commit);
        if (commit.Length is not (40 or 64) || commit.AsSpan().ContainsAnyExcept(HexDigits))
        {
            throw new ArgumentException($"'{commit}' is not a full commit id.", nameof(commit));
        }

        var range = await ResolveLineRangeAsync(repository, revision, path, startLine, endLine, cancellationToken);
        var file = range.File;
        var parser = new LinePatchParser(commit);
        using var found = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await repository.Runner.RunStreamingAsync(
                repository.Request("log", "--format=commit %H", "-p", RangeArgument(range), file.Commit, "--"),
                async (output, token) =>
                {
                    var reader = new BufferedResponseReader(output);
                    while (await reader.ReadLineOrEndAsync(token) is { } line)
                    {
                        parser.Feed(line);
                        if (parser.IsComplete)
                        {
                            await found.CancelAsync();
                            return;
                        }
                    }
                },
                found.Token);
        }
        catch (OperationCanceledException) when (parser.IsComplete && !cancellationToken.IsCancellationRequested)
        {
        }

        var hunks = parser.Complete();
        return parser.Found
            ? new LineRangeDiff(commit, hunks)
            : throw new ArgumentException($"{commit[..12]} did not change lines {startLine}-{endLine} of {file.Entry.Path}.", nameof(commit));
    }

    /// <summary>The range of lines as <c>git log -L</c> takes it: the start within the file, the end clamped to it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The start is past the end of the file or the end is before the start.</exception>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<FileLineRange> ResolveLineRangeAsync(
        RepositoryContext repository,
        string revision,
        string path,
        int startLine,
        int endLine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentOutOfRangeException.ThrowIfLessThan(startLine, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(endLine, startLine);
        var file = await TreeService.ResolveFileAsync(repository, revision, path, cancellationToken);
        var lines = await CountLinesAsync(repository, file.Entry.ObjectId, cancellationToken);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startLine, lines);
        return new FileLineRange(file, startLine, Math.Min(endLine, lines));
    }

    private static string RangeArgument(FileLineRange range) =>
        string.Create(CultureInfo.InvariantCulture, $"-L{range.StartLine},{range.EndLine}:{range.File.Entry.Path}");

    private static void ValidatePage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, LogQuery.MaxTake);
    }

    private static string Skip(int skip) => "--skip=" + skip.ToString(CultureInfo.InvariantCulture);

    private static string MaxCount(long count) => "--max-count=" + count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The number of lines as git counts them: newlines, plus one for a last line without a newline.</summary>
    private static async Task<int> CountLinesAsync(RepositoryContext repository, string objectId, CancellationToken cancellationToken)
    {
        var lines = 0;
        await repository.Runner.RunStreamingAsync(
            repository.Request("cat-file", "blob", objectId),
            async (output, token) =>
            {
                var buffer = new byte[64 * 1024];
                var last = (byte)'\n';
                int read;
                while ((read = await output.ReadAsync(buffer, token)) > 0)
                {
                    lines += buffer.AsSpan(0, read).Count((byte)'\n');
                    last = buffer[read - 1];
                }

                if (last != '\n')
                {
                    lines++;
                }
            },
            cancellationToken);
        return lines;
    }
}
