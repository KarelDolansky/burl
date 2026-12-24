using Burl.Core.Git;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Refs;

public sealed class UpstreamTrackingServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-tracking-");

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_directory.FullName);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<bool> AheadBehindFormat => [true, false];

    /// <summary>
    /// A clone whose main is 2 ahead and 2 behind origin/main, whose feature tracks a deleted upstream, whose work
    /// and group/sub track main locally, and whose lonely has no upstream.
    /// </summary>
    private async Task<RepositoryContext> OpenCloneAsync(bool aheadBehindFormat)
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        _repository.Git("branch", "feature");
        var clonePath = Path.Combine(_directory.FullName, "clone");
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", new Uri(_repository.Path).AbsoluteUri, "clone");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "--track", "feature", "origin/feature");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "lonely");
        GitCli.Expect(clonePath, null, "commit", "--quiet", "--allow-empty", "--message", "Local");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "--track", "work", "main");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "--track", "group/sub", "main");
        GitCli.Expect(clonePath, null, "switch", "--quiet", "group/sub");
        GitCli.Expect(clonePath, null, "commit", "--quiet", "--allow-empty", "--message", "Sub 1");
        GitCli.Expect(clonePath, null, "commit", "--quiet", "--allow-empty", "--message", "Sub 2");
        GitCli.Expect(clonePath, null, "switch", "--quiet", "main");
        GitCli.Expect(clonePath, null, "commit", "--quiet", "--allow-empty", "--message", "Main 2");
        _repository.WriteFile("a.txt", "two\n");
        _repository.Commit("Remote 1");
        _repository.WriteFile("a.txt", "three\n");
        _repository.Commit("Remote 2");
        _repository.Git("branch", "--delete", "--force", "feature");
        GitCli.Expect(clonePath, null, "fetch", "--quiet", "--prune");
        var context = await Infrastructure.Repositories.OpenAsync(clonePath);
        return aheadBehindFormat ? context : context with { Capabilities = new GitCapabilities(new GitVersion(2, 40, 0)) };
    }

    [Theory]
    [MemberData(nameof(AheadBehindFormat))]
    public async Task CountsEachBranchAgainstItsUpstream(bool aheadBehindFormat)
    {
        await using var context = await OpenCloneAsync(aheadBehindFormat);

        var tracking = await UpstreamTrackingService.GetAsync(
            context,
            ["refs/heads/main", "refs/heads/feature", "refs/heads/work", "refs/heads/group/sub", "refs/heads/lonely"],
            Token);

        tracking.ShouldBe(
            [
                new UpstreamTracking("refs/heads/feature", "origin/feature", Gone: true, Ahead: 0, Behind: 0),
                new UpstreamTracking("refs/heads/main", "origin/main", Gone: false, Ahead: 2, Behind: 2),
                new UpstreamTracking("refs/heads/work", "main", Gone: false, Ahead: 0, Behind: 1),
                new UpstreamTracking("refs/heads/group/sub", "main", Gone: false, Ahead: 2, Behind: 1),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task ABranchAtTheCommitOfItsUpstreamIsNotCounted()
    {
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "One");
        _repository.Git("branch", "--quiet", "--track", "same", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var runner = new ObservedGitRunner(context.Runner);

        var tracking = await UpstreamTrackingService.GetAsync(context with { Runner = runner }, ["refs/heads/same"], Token);

        tracking.ShouldBe([new UpstreamTracking("refs/heads/same", "main", Gone: false, Ahead: 0, Behind: 0)]);
        runner.Requests.ShouldHaveSingleItem();
    }

    [Theory]
    [MemberData(nameof(AheadBehindFormat))]
    public async Task AnswersOnlyForTheBranchesAskedFor(bool aheadBehindFormat)
    {
        await using var context = await OpenCloneAsync(aheadBehindFormat);

        // refs/heads/group does not exist, but as a for-each-ref pattern it matches refs/heads/group/sub.
        var tracking = await UpstreamTrackingService.GetAsync(context, ["refs/heads/work", "refs/heads/group"], Token);

        tracking.ShouldBe([new UpstreamTracking("refs/heads/work", "main", Gone: false, Ahead: 0, Behind: 1)]);
    }

    [Theory]
    [MemberData(nameof(AheadBehindFormat))]
    public async Task CountsManyUpstreamsWithFewProcessesAtATime(bool aheadBehindFormat)
    {
        const int Count = 12;
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        var commits = Enumerable.Range(0, Count).Select(i => _repository.Commit($"Base {i}")).ToList();
        for (var i = 0; i < Count; i++)
        {
            _repository.Git("branch", $"base{i}", commits[i]);
            _repository.Git("branch", "--quiet", "--track", $"work{i}", $"base{i}");
        }

        _repository.Git("branch", "--force", "work7", commits[^1]);
        var runner = new ObservedGitRunner(Runners.Create());
        using var _ = runner;
        await using var opened = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);
        var context = aheadBehindFormat ? opened : opened with { Capabilities = new GitCapabilities(new GitVersion(2, 40, 0)) };

        var tracking = await UpstreamTrackingService.GetAsync(context, [.. Enumerable.Range(0, Count).Select(i => $"refs/heads/work{i}")], Token);

        tracking.Count.ShouldBe(Count);
        tracking.ShouldAllBe(state => state.Behind == 0 && state.Ahead == (state.Branch == "refs/heads/work7" ? Count - 8 : 0));
        runner.MostAtOnce.ShouldBeInRange(1, 4);
    }

    [Theory]
    [InlineData("main")]
    [InlineData("refs/remotes/origin/main")]
    [InlineData("refs/heads/")]
    [InlineData("--output=x")]
    public async Task RejectsNamesThatAreNotLocalBranches(string name)
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => UpstreamTrackingService.GetAsync(context, [name], Token));
    }

    [Fact]
    public async Task RejectsTooManyBranches()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var names = Enumerable.Range(0, UpstreamTrackingService.MaxBranches + 1).Select(i => $"refs/heads/b{i}").ToList();

        await Should.ThrowAsync<ArgumentException>(() => UpstreamTrackingService.GetAsync(context, names, Token));
    }
}
