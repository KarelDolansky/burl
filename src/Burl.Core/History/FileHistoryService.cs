using System.Globalization;
using Burl.Core.Files;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>The history of one file (<c>git log --follow</c>) and of a range of its lines (<c>git log -L</c>).</summary>
public static class FileHistoryService
{
    /// <summary>
    /// A page of the commits that changed the file, newest first, following renames. As with <c>git log --follow</c>,
    /// merge commits are not listed.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Skip is negative or take is outside 1 to <see cref="LogQuery.MaxTake"/>.</exception>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<FileHistoryPage> GetFileHistoryAsync(
        RepositoryContext repository,
        string revision,
        string path,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        ValidatePage(skip, take);
        var file = await TreeService.ResolveFileAsync(repository, revision, path, cancellationToken);
        var result = await repository.Runner.RunAsync(
            repository.Request(
                "log",
                "-z",
                "--format=" + LogParser.Format,
                "--name-status",
                "--follow",
                "-M",
                Skip(skip),
                MaxCount(take),
                file.Commit,
                "--",
                file.Entry.Path),
            cancellationToken);
        var revisions = FileLogParser.Parse(result.StandardOutput.Span);
        return new FileHistoryPage(file.Commit, file.Entry.Path, [.. revisions.Take(take)], revisions.Count > take);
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
        ArgumentOutOfRangeException.ThrowIfLessThan(startLine, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(endLine, startLine);
        var file = await TreeService.ResolveFileAsync(repository, revision, path, cancellationToken);
        var lines = await CountLinesAsync(repository, file.Entry.ObjectId, cancellationToken);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startLine, lines);
        endLine = Math.Min(endLine, lines);

        var range = string.Create(CultureInfo.InvariantCulture, $"-L{startLine},{endLine}:{file.Entry.Path}");
        var result = await repository.Runner.RunAsync(
            repository.Request("log", "-z", "--format=" + LogParser.Format, "-s", range, Skip(skip), MaxCount(take), file.Commit, "--"),
            cancellationToken);
        var commits = LogParser.Parse(result.StandardOutput.Span);
        return new LineHistoryPage(file.Commit, file.Entry.Path, startLine, endLine, [.. commits.Take(take)], commits.Count > take);
    }

    private static void ValidatePage(int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(take, LogQuery.MaxTake);
    }

    private static string Skip(int skip) => "--skip=" + skip.ToString(CultureInfo.InvariantCulture);

    private static string MaxCount(int take) => "--max-count=" + (take + 1).ToString(CultureInfo.InvariantCulture);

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
