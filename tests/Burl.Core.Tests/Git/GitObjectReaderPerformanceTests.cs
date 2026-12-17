using System.Diagnostics;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Git;

/// <summary>Timing comparison; runs alone so parallel tests do not distort it.</summary>
[Collection(nameof(RunsAlone))]
public sealed class GitObjectReaderPerformanceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static readonly int MinimumSpeedUp = OperatingSystem.IsWindows() ? 10 : 4;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadAsync_IsMuchFasterThanOneProcessPerBlob()
    {
        var names = Enumerable.Range(0, 200).Select(i => $"file-{i:000}.txt").ToList();
        foreach (var name in names)
        {
            _repository.WriteFile(name, name);
        }

        _repository.Commit("Files");
        var blobs = _repository.Git("ls-tree", "--object-only", "HEAD").Split('\n');
        var options = Options.Create(new GitOptions { ObjectCacheBytes = 0 });
        var runner = Runners.Create();
        await using var reader = new GitObjectReader(runner, _repository.Path, new GitObjectCache(options), options);

        // Warm up both paths (JIT, process start-up caches) so the steady state is compared.
        foreach (var blob in blobs.Take(20))
        {
            await reader.ReadAsync(blob, Token);
            await runner.RunAsync(new GitRequest(_repository.Path, "cat-file", "blob", blob), Token);
        }

        var batched = Stopwatch.StartNew();
        foreach (var blob in blobs)
        {
            await reader.ReadAsync(blob, Token);
        }

        batched.Stop();
        var perProcess = Stopwatch.StartNew();
        foreach (var blob in blobs)
        {
            await runner.RunAsync(new GitRequest(_repository.Path, "cat-file", "blob", blob), Token);
        }

        perProcess.Stop();
        names.Count.ShouldBe(blobs.Length);
        (batched.Elapsed * MinimumSpeedUp).ShouldBeLessThan(perProcess.Elapsed, $"batched {batched.Elapsed}, per process {perProcess.Elapsed}");
    }
}
