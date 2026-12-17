using System.Diagnostics;
using System.Globalization;

namespace Burl.Benchmarks.Generation;

/// <summary>
/// Builds the synthetic large repository with <c>git fast-import</c>: one commit with every file, then a history that
/// changes one file per commit and merges a topic branch at a fixed interval, extra branches that track main, tags every
/// 10 000 commits, a commit-graph and a checked-out working tree.
/// </summary>
public static class LargeRepositoryGenerator
{
    private const long StartTime = 1_700_000_000;

    public static void Generate(string directory, LargeRepositoryOptions options, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);
        options.Validate();
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new ArgumentException($"{directory} exists and is not empty.");
        }

        Directory.CreateDirectory(directory);
        var stopwatch = Stopwatch.StartNew();
        GitCommand.Run(directory, "init", "--quiet", "--initial-branch=main");

        GitCommand.Run(directory, ["fast-import", "--quiet", "--done"], input =>
        {
            WriteHistory(new FastImportWriter(input), options);
            input.Write("done\n"u8);
        });
        log.WriteLine($"Imported {options.Commits} commits in {stopwatch.Elapsed.TotalSeconds:0.0} s");

        for (var branch = 0; branch < options.Branches; branch++)
        {
            var name = BranchName(branch);
            GitCommand.Run(directory, "config", $"branch.{name}.remote", ".");
            GitCommand.Run(directory, "config", $"branch.{name}.merge", "refs/heads/main");
        }

        GitCommand.Run(directory, "commit-graph", "write", "--reachable");
        GitCommand.Run(directory, "checkout", "--quiet", "--force", "main");
        GitCommand.Run(directory, "status", "--porcelain");
        log.WriteLine($"Repository ready in {stopwatch.Elapsed.TotalSeconds:0.0} s: {directory}");
    }

    /// <summary>The fast-import stream; public for tests that check its shape.</summary>
    public static void WriteHistory(Stream output, LargeRepositoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        WriteHistory(new FastImportWriter(output), options);
    }

    /// <summary>Repository-relative path of file <paramref name="index"/>: two directory levels, then the file.</summary>
    public static string FilePath(int index, LargeRepositoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var perDirectory = options.Files / options.Directories;
        var directory = Math.Min(index / perDirectory, options.Directories - 1);
        var top = (int)Math.Ceiling(Math.Sqrt(options.Directories));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"d{directory / top:D3}/s{directory % top:D3}/file{index:D6}.txt");
    }

    private static void WriteHistory(FastImportWriter writer, LargeRepositoryOptions options)
    {
        var random = new Random(options.Seed);
        var revisions = new int[options.Files];
        var mark = 1;
        writer.Commit(
            "refs/heads/main",
            mark,
            StartTime,
            "Initial import",
            from: null,
            merge: null,
            Enumerable.Range(0, options.Files).Select(i => (FilePath(i, options), Content(i, 0))));
        var mainTip = mark;
        var mainCommits = new List<int>(options.Commits) { mainTip };
        var written = 1;
        var nextTag = 10_000;

        (string Path, string Content) Change()
        {
            var file = random.Next(options.Files);
            revisions[file]++;
            return (FilePath(file, options), Content(file, revisions[file]));
        }

        while (written < options.Commits)
        {
            var remaining = options.Commits - written;
            if (written % options.MergeEvery == 0 && remaining >= 4)
            {
                var topicTip = mainTip;
                for (var i = 0; i < 3; i++)
                {
                    mark++;
                    writer.Commit("refs/heads/topic", mark, StartTime + (mark * 60), $"Topic change {mark}", topicTip, null, [Change()]);
                    topicTip = mark;
                }

                mark++;
                writer.Commit("refs/heads/main", mark, StartTime + (mark * 60), $"Merge topic into main at {mark}", mainTip, topicTip, []);
                mainTip = mark;
                written += 4;
            }
            else
            {
                mark++;
                writer.Commit("refs/heads/main", mark, StartTime + (mark * 60), $"Change {mark}", mainTip, null, [Change()]);
                mainTip = mark;
                written++;
            }

            mainCommits.Add(mainTip);
            if (written >= nextTag)
            {
                writer.Reset(string.Create(CultureInfo.InvariantCulture, $"refs/tags/v{nextTag / 10_000}"), mainTip);
                nextTag += 10_000;
            }
        }

        for (var branch = 0; branch < options.Branches; branch++)
        {
            var basedOn = mainCommits[mainCommits.Count - 1 - (branch * 997 % mainCommits.Count)];
            mark++;
            writer.Commit(
                "refs/heads/" + BranchName(branch),
                mark,
                StartTime + (mark * 60),
                $"Work on branch {branch}",
                basedOn,
                null,
                [Change()]);
        }

        writer.Reset("refs/heads/topic", mainTip);
        writer.Flush();
    }

    private static string BranchName(int branch) => string.Create(CultureInfo.InvariantCulture, $"branch/{branch:D3}");

    private static string Content(int file, int revision) =>
        string.Create(CultureInfo.InvariantCulture, $"File {file}\nRevision {revision}\n\nLorem ipsum dolor sit amet, consectetur adipiscing elit.\nSed do eiusmod tempor incididunt ut labore et dolore magna aliqua.\n");
}
