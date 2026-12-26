using System.Globalization;
using Burl.Core.Compare;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Host.Cli;
using Burl.Host.Hosting;

namespace Burl.Host.Features.App;

/// <summary>The command line is invalid; the message is printed and the launch exits with 1.</summary>
internal sealed class LaunchValidationException(string message) : Exception(message);

/// <summary>
/// Turns the command line into the launch request, validating <c>burl diff</c>, <c>burl log</c>, <c>burl show</c> and <c>burl blame</c>
/// with git like git itself does: revisions resolve to commits, paths are relative to the current directory
/// and, where git requires it, known to git. The repository is opened under its trust decision, so its own configured
/// commands never run.
/// </summary>
internal sealed class LaunchRequestResolver(RepositoryOpener opener)
{
    /// <param name="options">The parsed command line.</param>
    /// <param name="currentDirectory">Where the command runs: <see cref="LaunchRequest.DirectoryOf"/>.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    /// <exception cref="LaunchValidationException">The command line names something git does not know.</exception>
    public Task<LaunchRequest> ResolveAsync(LaunchOptions options, string currentDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options switch
        {
            { Diff: { } diff } => ResolveDiffAsync(diff, currentDirectory, cancellationToken),
            { Log: { Lines: { } lines } log } => ResolveLineLogAsync(log, lines, currentDirectory, cancellationToken),
            { Log: { } log } => ResolveLogAsync(log, currentDirectory, cancellationToken),
            { Show: { } show } => ResolveShowAsync(show, currentDirectory, cancellationToken),
            { Blame: { } blame } => ResolveBlameAsync(blame, currentDirectory, cancellationToken),
            _ => Task.FromResult(LaunchRequest.For(options)),
        };
    }

    private async Task<LaunchRequest> ResolveDiffAsync(DiffCommand diff, string currentDirectory, CancellationToken cancellationToken)
    {
        await using var repository = await OpenAsync(currentDirectory, cancellationToken);
        var (revisions, typedPaths) = await SeparateAsync(repository, diff.Arguments, diff.Paths, currentDirectory, exclusions: false, cancellationToken);
        if (revisions.Count > 1 || revisions.Any(revision => revision.Contains("..", StringComparison.Ordinal)))
        {
            return await ResolveCompareAsync(repository, diff.Staged, revisions, typedPaths, cancellationToken);
        }

        if (repository.WorkingTree is not { } workingTree)
        {
            throw new LaunchValidationException("burl diff needs a working tree; this repository is bare.");
        }

        var prefix = await PrefixAsync(repository, currentDirectory, cancellationToken);
        if (diff.Staged && revisions.Count == 1)
        {
            throw new LaunchValidationException("burl diff --staged <rev> is not supported; use burl diff --staged or burl diff <rev>.");
        }

        string? label = revisions.Count == 1 ? revisions[0] : null;
        var commit = label is null ? null : await RevisionService.ResolveCommitAsync(repository, label, cancellationToken)
            ?? throw new LaunchValidationException($"'{label}' is not a commit in {workingTree}.");
        var head = commit ?? await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken);

        var paths = new List<string>();
        foreach (var typed in typedPaths)
        {
            var path = RepositoryRelative(workingTree, prefix, typed);
            if (path.Length == 0)
            {
                continue;
            }

            bool known;
            try
            {
                known = await RevisionService.IsKnownPathAsync(repository, path, head, cancellationToken);
            }
            catch (InvalidRepositoryPathException e)
            {
                throw new LaunchValidationException(e.Message);
            }

            if (!known)
            {
                throw new LaunchValidationException($"'{typed}' did not match any file known to git.");
            }

            paths.Add(path);
        }

        return new LaunchRequest(workingTree, IsExplicit: true, new LaunchTarget(diff.Staged, commit, label, paths));
    }

    /// <summary>
    /// <c>burl diff a..b</c> and <c>burl diff a...b</c>: two revisions for the Compare view, an empty side meaning HEAD
    /// as in git. The view shows all files of the two revisions and no index, so paths and <c>--staged</c> are refused.
    /// </summary>
    private static async Task<LaunchRequest> ResolveCompareAsync(
        RepositoryContext repository,
        bool staged,
        List<string> revisions,
        List<string> paths,
        CancellationToken cancellationToken)
    {
        var root = repository.CommandDirectory;
        if (revisions.Count != 1 || SplitRange(revisions[0]) is not var (a, b, mode))
        {
            throw new LaunchValidationException("burl diff compares two revisions given as one range: a..b or a...b.");
        }

        if (staged)
        {
            throw new LaunchValidationException("burl diff --staged compares the index with HEAD; leave it out to compare two revisions.");
        }

        if (paths.Count > 0)
        {
            throw new LaunchValidationException("The Compare view shows all files of the two revisions; leave out the paths.");
        }

        var first = await RevisionService.ResolveCommitAsync(repository, a, cancellationToken)
            ?? throw new LaunchValidationException($"'{a}' is not a commit in {root}.");
        var second = await RevisionService.ResolveCommitAsync(repository, b, cancellationToken)
            ?? throw new LaunchValidationException($"'{b}' is not a commit in {root}.");
        if (mode == CompareMode.ThreeDot && await CompareService.MergeBaseAsync(repository, first, second, cancellationToken) is null)
        {
            throw new LaunchValidationException($"'{a}' and '{b}' have no common ancestor; compare them with {a}..{b}.");
        }

        return new LaunchRequest(root, IsExplicit: true, Compare: new CompareTarget(a, b, mode));
    }

    /// <summary>The sides of <c>a..b</c> or <c>a...b</c>, HEAD for an empty side; <see langword="null"/> for anything else.</summary>
    private static (string A, string B, CompareMode Mode)? SplitRange(string range)
    {
        var threeDot = range.IndexOf("...", StringComparison.Ordinal);
        var (index, length, mode) = threeDot >= 0
            ? (threeDot, 3, CompareMode.ThreeDot)
            : (range.IndexOf("..", StringComparison.Ordinal), 2, CompareMode.TwoDot);
        if (index < 0)
        {
            return null;
        }

        var (a, b) = (range[..index], range[(index + length)..]);
        if (a.Contains("..", StringComparison.Ordinal) || b.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        return (a.Length == 0 ? "HEAD" : a, b.Length == 0 ? "HEAD" : b, mode);
    }

    /// <summary>
    /// <c>burl log</c>: revisions as typed (HEAD when none, as in git), each checked to name commits; paths before
    /// <c>--</c> must exist, paths after it need not, so the history of a deleted file can be shown.
    /// </summary>
    private async Task<LaunchRequest> ResolveLogAsync(LogCommand log, string currentDirectory, CancellationToken cancellationToken)
    {
        await using var repository = await OpenAsync(currentDirectory, cancellationToken);
        var root = repository.CommandDirectory;
        var prefix = await PrefixAsync(repository, currentDirectory, cancellationToken);
        var (revisions, typedPaths) = await SeparateAsync(repository, log.Arguments, log.Paths, currentDirectory, exclusions: true, cancellationToken);
        if (revisions.Count == 0)
        {
            _ = await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken) ?? throw NoCommitsYet(root);
            revisions.Add("HEAD");
        }
        else
        {
            try
            {
                await RevisionArguments.ResolveAsync(repository, revisions, allRefs: false, cancellationToken);
            }
            catch (RevisionNotFoundException e)
            {
                throw new LaunchValidationException($"{e.Message.TrimEnd('.')} in {root}.");
            }
        }

        var paths = new List<string>();
        foreach (var typed in typedPaths)
        {
            var path = RepositoryRelative(root, prefix, typed);
            if (path.Length == 0)
            {
                continue;
            }

            try
            {
                paths.Add(RepositoryPath.Validate(path));
            }
            catch (InvalidRepositoryPathException e)
            {
                throw new LaunchValidationException(e.Message);
            }
        }

        return new LaunchRequest(root, IsExplicit: true, History: new HistoryTarget(revisions, paths, Commit: null));
    }

    /// <summary><c>burl show</c>: one commit (HEAD when none), listed from that commit with its detail open.</summary>
    private async Task<LaunchRequest> ResolveShowAsync(ShowCommand show, string currentDirectory, CancellationToken cancellationToken)
    {
        await using var repository = await OpenAsync(currentDirectory, cancellationToken);
        var root = repository.CommandDirectory;
        if (show.Revision is { } revision && revision.Contains("..", StringComparison.Ordinal))
        {
            throw new LaunchValidationException($"burl show takes one commit, not the range '{revision}'; use burl log {revision}.");
        }

        var commit = await RevisionService.ResolveCommitAsync(repository, show.Revision ?? "HEAD", cancellationToken)
            ?? throw (show.Revision is null ? NoCommitsYet(root) : new LaunchValidationException($"'{show.Revision}' is not a commit in {root}."));
        return new LaunchRequest(root, IsExplicit: true, History: new HistoryTarget([commit], [], commit));
    }

    /// <summary>
    /// <c>burl log -L</c>: the range of lines of a file at one commit (HEAD when none), as git takes it; git refuses
    /// paths with <c>-L</c>, and the Files view follows the lines from one commit, so ranges are refused too.
    /// </summary>
    private async Task<LaunchRequest> ResolveLineLogAsync(LogCommand log, LineRangeArgument lines, string currentDirectory, CancellationToken cancellationToken)
    {
        await using var repository = await OpenAsync(currentDirectory, cancellationToken);
        var root = repository.CommandDirectory;
        var prefix = await PrefixAsync(repository, currentDirectory, cancellationToken);
        var (revisions, typedPaths) = await SeparateAsync(repository, log.Arguments, log.Paths, currentDirectory, exclusions: true, cancellationToken);
        if (typedPaths.Count > 0)
        {
            throw new LaunchValidationException("burl log -L cannot be used with paths; the file is part of -L.");
        }

        if (revisions.Count > 1 || revisions.Any(revision => revision.Contains("..", StringComparison.Ordinal) || revision.StartsWith('^')))
        {
            throw new LaunchValidationException("burl log -L takes at most one revision, not ranges or exclusions.");
        }

        string? label = revisions.Count == 1 ? revisions[0] : null;
        var commit = await RevisionService.ResolveCommitAsync(repository, label ?? "HEAD", cancellationToken)
            ?? throw (label is null ? NoCommitsYet(root) : new LaunchValidationException($"'{label}' is not a commit in {root}."));
        var path = RepositoryRelative(root, prefix, lines.File);
        var range = await ResolveLinesAsync(repository, commit, label ?? "HEAD", lines.File, path, lines.StartLine, lines.EndLine, cancellationToken);
        return new LaunchRequest(
            root,
            IsExplicit: true,
            Files: new FilesTarget(label is null ? null : commit, range.File.Entry.Path, FilesPanel.LineHistory, range.StartLine, range.EndLine));
    }

    /// <summary>
    /// <c>burl blame &lt;file&gt;[:&lt;line&gt;]</c>: a file of HEAD. A trailing <c>:&lt;line&gt;</c> is a line number unless
    /// the whole argument is a file of HEAD.
    /// </summary>
    private async Task<LaunchRequest> ResolveBlameAsync(BlameCommand blame, string currentDirectory, CancellationToken cancellationToken)
    {
        await using var repository = await OpenAsync(currentDirectory, cancellationToken);
        var root = repository.CommandDirectory;
        var prefix = await PrefixAsync(repository, currentDirectory, cancellationToken);
        var head = await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken) ?? throw NoCommitsYet(root);
        var typed = blame.Target;
        int? line = null;
        var colon = typed.LastIndexOf(':');
        if (colon > 0
            && int.TryParse(typed.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && !await IsFileAsync(repository, head, RepositoryRelative(root, prefix, typed), cancellationToken))
        {
            if (number < 1)
            {
                throw new LaunchValidationException($"'{typed}': line numbers start at 1.");
            }

            typed = typed[..colon];
            line = number;
        }

        var path = RepositoryRelative(root, prefix, typed);
        var file = line is { } start
            ? (await ResolveLinesAsync(repository, head, "HEAD", typed, path, start, start, cancellationToken)).File
            : await ResolveFileAsync(repository, head, "HEAD", typed, path, cancellationToken);
        return new LaunchRequest(root, IsExplicit: true, Files: new FilesTarget(null, file.Entry.Path, FilesPanel.Annotate, line, null));
    }

    private static async Task<bool> IsFileAsync(RepositoryContext repository, string commit, string path, CancellationToken cancellationToken)
    {
        try
        {
            await TreeService.ResolveFileAsync(repository, commit, path, cancellationToken);
            return true;
        }
        catch (Exception e) when (e is PathNotFoundException or InvalidRepositoryPathException)
        {
            return false;
        }
    }

    private static async Task<CommitFile> ResolveFileAsync(
        RepositoryContext repository, string commit, string label, string typed, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await TreeService.ResolveFileAsync(repository, commit, path, cancellationToken);
        }
        catch (Exception e) when (e is PathNotFoundException or InvalidRepositoryPathException)
        {
            throw new LaunchValidationException($"'{typed}' is not a file in {label}.");
        }
    }

    private static async Task<FileLineRange> ResolveLinesAsync(
        RepositoryContext repository, string commit, string label, string typed, string path, int startLine, int endLine, CancellationToken cancellationToken)
    {
        var file = await ResolveFileAsync(repository, commit, label, typed, path, cancellationToken);
        try
        {
            return await FileHistoryService.ResolveLineRangeAsync(repository, commit, file.Entry.Path, startLine, endLine, cancellationToken);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new LaunchValidationException($"'{typed}' has fewer than {startLine} lines in {label}.");
        }
        catch (ArgumentException e)
        {
            throw new LaunchValidationException(e.Explanation());
        }
    }

    private static LaunchValidationException NoCommitsYet(string root) =>
        new($"The current branch of {root} has no commits yet.");

    private async Task<RepositoryContext> OpenAsync(string directory, CancellationToken cancellationToken)
    {
        if (SshLocation.LooksRemote(directory))
        {
            throw new LaunchValidationException($"'{directory}' is on a server; open it with burl <path> and pick the view there.");
        }

        if (File.Exists(directory))
        {
            throw new LaunchValidationException($"'{directory}' is a file; the path before a command is the directory it runs in.");
        }

        try
        {
            return await opener.OpenAsync(directory, cancellationToken);
        }
        catch (Exception e) when (e is NotARepositoryException or DubiousOwnershipException or UnsupportedRepositoryException or ConfigDamagedException or GitUnavailableException)
        {
            throw new LaunchValidationException(e.Message);
        }
    }

    /// <summary>The current directory relative to the top of the working tree, as git sees it (also through links).</summary>
    private static async Task<string> PrefixAsync(RepositoryContext repository, string currentDirectory, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(new GitRequest(currentDirectory, "rev-parse", "--show-prefix"), cancellationToken);
        return System.Text.Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd('\n', '\r');
    }

    /// <summary>
    /// Arguments before <c>--</c> are revisions until the first one that is not; that one and the rest are paths.
    /// An argument that is both a commit and a path is ambiguous, as in git. <c>a..b</c> that is no path is a range,
    /// and with <paramref name="exclusions"/> <c>^rev</c> is an exclusion; both are checked by the caller. A bare
    /// repository has no working tree, so there every argument before <c>--</c> is a revision.
    /// </summary>
    private static async Task<(List<string> Revisions, List<string> Paths)> SeparateAsync(
        RepositoryContext repository,
        IReadOnlyList<string> arguments,
        IReadOnlyList<string> pathsAfterSeparator,
        string currentDirectory,
        bool exclusions,
        CancellationToken cancellationToken)
    {
        var revisions = new List<string>();
        var paths = new List<string>();
        foreach (var argument in arguments)
        {
            if (paths.Count > 0)
            {
                paths.Add(argument);
                continue;
            }

            var location = Path.Combine(currentDirectory, argument);
            var isPath = !repository.IsBare && (File.Exists(location) || Directory.Exists(location));
            var isExpression = argument.Contains("..", StringComparison.Ordinal) || (exclusions && argument.StartsWith('^'));
            var isRevision = (!isPath && isExpression)
                || await RevisionService.ResolveCommitAsync(repository, argument, cancellationToken) is not null;
            if (isRevision && isPath)
            {
                throw new LaunchValidationException($"'{argument}' is both a revision and a path; use '--' to separate revisions from paths.");
            }

            if (isRevision)
            {
                revisions.Add(argument);
            }
            else if (isPath)
            {
                paths.Add(argument);
            }
            else
            {
                throw new LaunchValidationException(repository.IsBare
                    ? $"'{argument}' is not a revision; this repository is bare, so paths follow '--'."
                    : $"'{argument}' is neither a revision nor a path in the working tree.");
            }
        }

        paths.AddRange(pathsAfterSeparator);
        return (revisions, paths);
    }

    /// <summary>A path typed relative to the current directory (or absolute), relative to the top of the repository.</summary>
    private static string RepositoryRelative(string workingTree, string prefix, string typed)
    {
        var relative = Path.IsPathFullyQualified(typed)
            ? Path.GetRelativePath(workingTree, typed)
            : prefix + typed;
        var segments = new List<string>();
        foreach (var segment in relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count == 0)
                {
                    throw new LaunchValidationException($"'{typed}' is outside the repository {workingTree}.");
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }
}
