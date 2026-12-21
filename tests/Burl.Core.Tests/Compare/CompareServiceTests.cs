using Burl.Core.Compare;
using Burl.Core.Diff;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Compare;

public sealed class CompareServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThreeDotComparesFromTheMergeBase()
    {
        var (fork, main, feature) = BuildDivergedBranches();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var comparison = await CompareService.CompareAsync(context, "main", "feature", CompareMode.ThreeDot, Token);

        comparison.ShouldBe(comparison with { A = main, B = feature, MergeBase = fork, From = fork });
        comparison.Files.ShouldBe(
        [
            new CommitFileChange(ChangeType.Added, "feature.txt", null, null, 2, 0),
            new CommitFileChange(ChangeType.Renamed, "renamed.txt", "shared.txt", 100, 0, 0),
        ]);
    }

    [Fact]
    public async Task TwoDotComparesTheTwoCommits()
    {
        var (fork, main, feature) = BuildDivergedBranches();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var comparison = await CompareService.CompareAsync(context, "main", "feature", CompareMode.TwoDot, Token);

        comparison.ShouldBe(comparison with { A = main, B = feature, MergeBase = fork, From = main });
        comparison.Files.ShouldBe(
        [
            new CommitFileChange(ChangeType.Added, "feature.txt", null, null, 2, 0),
            new CommitFileChange(ChangeType.Deleted, "main.txt", null, null, 0, 1),
            new CommitFileChange(ChangeType.Renamed, "renamed.txt", "shared.txt", 100, 0, 0),
        ]);
    }

    [Fact]
    public async Task UnrelatedHistoriesHaveNoMergeBase()
    {
        _repository.WriteFile("main.txt", "main\n");
        var main = _repository.Commit("Main");
        _repository.Git("switch", "--quiet", "--orphan", "other");
        _repository.WriteFile("other.txt", "other\n");
        var other = _repository.Commit("Other");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var comparison = await CompareService.CompareAsync(context, "main", "other", CompareMode.TwoDot, Token);

        comparison.ShouldBe(comparison with { A = main, B = other, MergeBase = null, From = main });
        comparison.Files.Select(file => (file.Type, file.Path)).ShouldBe([(ChangeType.Deleted, "main.txt"), (ChangeType.Added, "other.txt")]);
        await Should.ThrowAsync<ArgumentException>(() => CompareService.CompareAsync(context, "main", "other", CompareMode.ThreeDot, Token));
    }

    [Fact]
    public async Task AnUnknownRevisionIsReported()
    {
        _repository.WriteFile("main.txt", "main\n");
        _repository.Commit("Main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RevisionNotFoundException>(() => CompareService.CompareAsync(context, "main", "missing", CompareMode.TwoDot, Token));
    }

    private (string Fork, string Main, string Feature) BuildDivergedBranches()
    {
        _repository.WriteFile("shared.txt", "shared\n");
        var fork = _repository.Commit("Fork");
        _repository.Git("branch", "feature");
        _repository.WriteFile("main.txt", "main\n");
        var main = _repository.Commit("Main");
        _repository.Git("switch", "--quiet", "feature");
        _repository.WriteFile("feature.txt", "one\ntwo\n");
        _repository.Git("mv", "shared.txt", "renamed.txt");
        var feature = _repository.Commit("Feature");
        return (fork, main, feature);
    }
}
