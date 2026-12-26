using System.Diagnostics;
using Burl.Testing;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>
/// A repository whose branch <c>topic</c> has the file <c>slow.dat</c>, checked out through a filter that first
/// reports that it runs. git holds <c>index.lock</c> meanwhile.
/// </summary>
internal sealed class SlowFilter
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

    private readonly TestRepository _repository;

    /// <param name="repository">An empty repository.</param>
    /// <param name="script">What the filter does before it passes the file on (a shell command).</param>
    public SlowFilter(TestRepository repository, string script)
    {
        _repository = repository;
        repository.WriteFile(".gitattributes", "*.dat filter=slow\n");
        repository.Commit("Attributes");
        repository.Git("switch", "--quiet", "--create", "topic");
        repository.WriteFile("slow.dat", "content\n");
        repository.Commit("Slow file");
        repository.Git("switch", "--quiet", "main");
        Define(repository, script);
    }

    public string IndexLock => Path.Combine(_repository.GitDirectory, "index.lock");

    public string File => _repository.FullPath("slow.dat");

    /// <summary>Defines the filter <c>slow</c> in a repository that gets its files from elsewhere.</summary>
    public static void Define(TestRepository repository, string script) =>
        repository.Git("config", "filter.slow.smudge", $"echo started > .git/filter-started; {script}; cat");

    /// <summary>Waits until git runs the filter.</summary>
    public Task StartedAsync(CancellationToken cancellationToken) => StartedAsync(_repository, cancellationToken);

    /// <inheritdoc cref="StartedAsync(CancellationToken)"/>
    public static async Task StartedAsync(TestRepository repository, CancellationToken cancellationToken)
    {
        var marker = Path.Combine(repository.GitDirectory, "filter-started");
        var waiting = Stopwatch.StartNew();
        while (!System.IO.File.Exists(marker))
        {
            waiting.Elapsed.ShouldBeLessThan(StartTimeout, "git did not run the filter.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
        }
    }
}
