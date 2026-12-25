using System.Diagnostics;
using System.Text;
using Burl.Benchmarks.Generation;
using Burl.Benchmarks.Results;
using Burl.Core.Blame;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Processes;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Core.Trust;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Benchmarks.Targets;

/// <summary>End-to-end timings through the same services the API uses, on an existing (large) repository.</summary>
public sealed class TargetRunner : IAsyncDisposable
{
    private const int Iterations = 5;

    private readonly IOptions<GitOptions> _gitOptions = Options.Create(new GitOptions());
    private readonly RepositoryOpener _opener;
    private readonly FileContentReader _reader;
    private readonly string _repository;
    private readonly string _trustFile = Path.Combine(Path.GetTempPath(), $"burl-benchmark-trust-{Environment.ProcessId}.json");
    private readonly JsonRepositoryTrustStore _trustStore;

    public TargetRunner(string repository)
    {
        _repository = repository;
        var environment = new ProcessSystemEnvironment();
        var locator = new ExecutableLocator(environment);
        var runner = new LocalGitRunner(_gitOptions, new GitProgram(_gitOptions, environment, locator), NullLogger<LocalGitRunner>.Instance);
        _trustStore = new JsonRepositoryTrustStore(Options.Create(new TrustStoreOptions { FilePath = _trustFile }), new ConsoleDamagedFiles());
        var ssh = Options.Create(new SshOptions());
        var sshProgram = new SshProgram(ssh, locator);
        _opener = new RepositoryOpener(
            runner,
            new GitEnvironment(runner),
            new RepositoryTrust(runner, _trustStore),
            new GitObjectCache(_gitOptions),
            _gitOptions,
            new SshGitRunners(_gitOptions, new SshConnections(sshProgram, ssh, TimeProvider.System, NullLogger<SshConnections>.Instance), NullLoggerFactory.Instance),
            new PathProbe(TimeProvider.System),
            TimeProvider.System);
        _reader = new FileContentReader(Options.Create(new ContentOptions()), _gitOptions);
    }

    public async Task<ResultFile> RunAsync(TextWriter log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);
        var measurements = new List<Measurement>
        {
            await OpenToStatusAsync(cancellationToken),
        };

        await using var context = await _opener.OpenAsync(_repository, cancellationToken);
        var commits = await RecentCommitsWithChangesAsync(context, 25, cancellationToken);
        measurements.Add(await DiffSwitchAsync(context, commits, cancellationToken));
        measurements.Add(await FileReadAsync(context, cancellationToken));
        measurements.Add(await HistoryFirstPageAsync(context, cancellationToken));
        measurements.Add(await HistoryNextPageAsync(context, cancellationToken));
        measurements.Add(await UpstreamTrackingAsync(context, cancellationToken));
        measurements.Add(await TreeExpandAsync(context, cancellationToken));
        measurements.Add(await BlameLongFileAsync(cancellationToken));

        foreach (var m in measurements)
        {
            log.WriteLine($"{m.Name,-24} {m.Milliseconds,10:0.0} ms{(m.TargetMilliseconds is { } t ? $"   target < {t:0} ms{(m.MissesTarget ? "  MISSED" : string.Empty)}" : string.Empty)}");
        }

        return new ResultFile(measurements);
    }

    public ValueTask DisposeAsync()
    {
        _trustStore.Dispose();
        File.Delete(_trustFile);
        return ValueTask.CompletedTask;
    }

    /// <summary>Open the repository and read its status, with a warm file cache (4.10: &lt; 2 s).</summary>
    private async Task<Measurement> OpenToStatusAsync(CancellationToken cancellationToken)
    {
        var times = await TimeAsync(Iterations + 1, async () =>
        {
            await using var context = await _opener.OpenAsync(_repository, cancellationToken);
            await StatusService.GetStatusAsync(context, cancellationToken);
        });
        return new Measurement("open-to-status", Median(times.Skip(1)), 2000);
    }

    /// <summary>Show a file changed by a commit: both versions and the hunks (section 6: switching files &lt; 100 ms).</summary>
    private async Task<Measurement> DiffSwitchAsync(RepositoryContext context, IReadOnlyList<(string Commit, string Path)> changes, CancellationToken cancellationToken)
    {
        var times = new List<double>();
        foreach (var (commit, path) in changes)
        {
            var old = FileSide.Parse(commit + "~1");
            var current = FileSide.Parse(commit);
            var stopwatch = Stopwatch.StartNew();
            await Task.WhenAll(
                _reader.ReadAsync(context, old, path, full: false, encoding: null, cancellationToken),
                _reader.ReadAsync(context, current, path, full: false, encoding: null, cancellationToken),
                DiffService.GetHunksAsync(context, old, current, path, null, WhitespaceMode.None, cancellationToken));
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
        }

        return new Measurement("diff-switch", Median(times), 100);
    }

    /// <summary>Read files at HEAD that were not read before, one after another.</summary>
    private async Task<Measurement> FileReadAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var paths = await FileListService.ListTrackedAsync(context, cancellationToken).Where((_, i) => i % 97 == 0).Take(200).ToListAsync(cancellationToken);
        var times = new List<double>();
        foreach (var path in paths)
        {
            var stopwatch = Stopwatch.StartNew();
            await _reader.ReadAsync(context, FileSide.Parse("HEAD"), path, full: false, encoding: null, cancellationToken);
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
        }

        return new Measurement("file-read", Median(times));
    }

    /// <summary>The first page of the history of all refs with its graph (4.10: &lt; 500 ms).</summary>
    private static async Task<Measurement> HistoryFirstPageAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var times = await TimeAsync(Iterations + 1, () =>
            HistoryService.GetLogAsync(context, new LogQuery { AllRefs = true }, new HistoryOptions(), new HistoryCache(), cancellationToken));
        return new Measurement("history-first-page", Median(times.Skip(1)), 500);
    }

    /// <summary>The following pages, each continuing the graph from the previous one (4.10: &lt; 200 ms).</summary>
    private static async Task<Measurement> HistoryNextPageAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var cache = new HistoryCache();
        var query = new LogQuery { AllRefs = true };
        await HistoryService.GetLogAsync(context, query, new HistoryOptions(), cache, cancellationToken);
        var times = new List<double>();
        for (var page = 1; page <= Iterations; page++)
        {
            var stopwatch = Stopwatch.StartNew();
            await HistoryService.GetLogAsync(context, query with { Skip = page * query.Take }, new HistoryOptions(), cache, cancellationToken);
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
        }

        return new Measurement("history-next-page", Median(times), 200);
    }

    /// <summary>Ahead/behind of the 200 extra branches, which all track main (4.10: &lt; 1 s with git 2.41).</summary>
    private static async Task<Measurement> UpstreamTrackingAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var branches = (await RefService.ListAsync(context, cancellationToken)).Refs
            .Where(r => r.Kind == RefKind.Branch && r.Upstream is not null)
            .Select(r => r.FullName)
            .Take(UpstreamTrackingService.MaxBranches)
            .ToList();
        var times = await TimeAsync(Iterations + 1, () => UpstreamTrackingService.GetAsync(context, branches, cancellationToken));
        return new Measurement("upstream-tracking", Median(times.Skip(1)), 1000);
    }

    /// <summary>List directories at HEAD one level at a time, as expanding them in the tree does (4.10: &lt; 100 ms).</summary>
    private static async Task<Measurement> TreeExpandAsync(RepositoryContext context, CancellationToken cancellationToken)
    {
        var top = await TreeService.ListAsync(context, null, null, cancellationToken);
        var directories = top.Entries.Where(entry => entry.Kind == TreeEntryKind.Directory).Take(10).Select(entry => entry.Path).ToList();
        var times = new List<double>();
        foreach (var directory in directories)
        {
            var stopwatch = Stopwatch.StartNew();
            var listing = await TreeService.ListAsync(context, null, directory, cancellationToken);
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
            if (listing.Entries.FirstOrDefault(entry => entry.Kind == TreeEntryKind.Directory) is { } inner)
            {
                stopwatch.Restart();
                await TreeService.ListAsync(context, null, inner.Path, cancellationToken);
                times.Add(stopwatch.Elapsed.TotalMilliseconds);
            }
        }

        return new Measurement("tree-expand", Median(times), 100);
    }

    /// <summary>Blame of a 5,000-line file changed by 2,000 commits, until the last chunk (phase 5: &lt; 2 s).</summary>
    private async Task<Measurement> BlameLongFileAsync(CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"burl-benchmark-blame-{Environment.ProcessId}");
        try
        {
            BlameFileGenerator.Generate(directory, lines: 5000, commits: 2000, linesPerCommit: 5);
            await using var context = await _opener.OpenAsync(directory, cancellationToken);
            var times = await TimeAsync(Iterations, async () =>
            {
                var commit = await BlameService.ResolveAsync(context, "HEAD", BlameFileGenerator.FilePath, cancellationToken);
                await foreach (var _ in BlameService.StreamAsync(context, commit, BlameFileGenerator.FilePath, cancellationToken))
                {
                }
            });
            return new Measurement("blame-5000-lines", Median(times), 2000);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, recursive: true);
    }

    /// <summary>Recent non-merge commits on the first-parent line, each with the first file it changed.</summary>
    private static async Task<IReadOnlyList<(string Commit, string Path)>> RecentCommitsWithChangesAsync(RepositoryContext context, int count, CancellationToken cancellationToken)
    {
        var log = await context.Runner.RunAsync(
            context.Request("log", "--no-merges", "--first-parent", $"-{count}", "--format=%H", "HEAD"),
            cancellationToken);
        var changes = new List<(string, string)>();
        foreach (var commit in Encoding.ASCII.GetString(log.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var files = await context.Runner.RunAsync(
                context.Request("log", "-1", "--format=", "--name-only", "-z", commit),
                cancellationToken);
            var path = Encoding.UTF8.GetString(files.StandardOutput.Span).Trim('\n').Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (path is not null)
            {
                changes.Add((commit, path));
            }
        }

        return changes;
    }

    private static async Task<List<double>> TimeAsync(int count, Func<Task> action)
    {
        var times = new List<double>(count);
        for (var i = 0; i < count; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            await action();
            times.Add(stopwatch.Elapsed.TotalMilliseconds);
        }

        return times;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }
}
