using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class HistoryServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static readonly HistoryOptions Options = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnbornHeadGivesAnEmptyPage()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery(), Options, new GraphStateCache(), Token);

        page.ShouldBe(new LogPage([], HasMore: false));
    }

    [Fact]
    public async Task ReadsCommitFields()
    {
        _repository.WriteFile("a.txt", "one\n");
        var root = _repository.Commit("Initial commit");
        _repository.WriteFile("a.txt", "two\n");
        var second = _repository.Commit("Žluťoučký kůň\n\nBody that is not part of the subject.");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery(), Options, new GraphStateCache(), Token);

        page.HasMore.ShouldBeFalse();
        page.Commits.Count.ShouldBe(2);
        var newest = page.Commits[0];
        newest.Id.ShouldBe(second);
        newest.Parents.ShouldBe([root]);
        newest.Subject.ShouldBe("Žluťoučký kůň");
        newest.AuthorName.ShouldBe(_repository.Git("log", "-1", "--format=%an"));
        newest.AuthorEmail.ShouldBe(_repository.Git("log", "-1", "--format=%ae"));
        newest.AuthorDate.ShouldBe(new DateTimeOffset(2024, 1, 15, 9, 1, 0, TimeSpan.Zero));
        page.Commits[1].Parents.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsTheAuthorsOffset()
    {
        _repository.WriteFile("a.txt", "one\n");
        GitCli.Expect(_repository.Path, null, "add", "--all");
        GitCli.Expect(
            _repository.Path,
            new Dictionary<string, string> { ["GIT_AUTHOR_DATE"] = "2024-03-01T14:30:00+05:30" },
            "commit", "--quiet", "--message", "Offset");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var commit = (await HistoryService.GetLogAsync(context, new LogQuery(), Options, new GraphStateCache(), Token)).Commits.ShouldHaveSingleItem();

        commit.AuthorDate.ShouldBe(new DateTimeOffset(2024, 3, 1, 14, 30, 0, TimeSpan.FromMinutes(330)));
        commit.AuthorDate.Offset.ShouldBe(TimeSpan.FromMinutes(330));
    }

    [Fact]
    public async Task MergeCommitListsBothParents()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("b.txt", "topic\n");
        var topic = _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("c.txt", "main\n");
        var main = _repository.Commit("Main");
        _repository.Git("merge", "--quiet", "--no-edit", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var merge = (await HistoryService.GetLogAsync(context, new LogQuery { Take = 1 }, Options, new GraphStateCache(), Token)).Commits.ShouldHaveSingleItem();

        merge.Parents.ShouldBe([main, topic]);
    }

    [Fact]
    public async Task PagesWithSkipAndTake()
    {
        var commits = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            _repository.WriteFile("a.txt", $"{i}\n");
            commits.Insert(0, _repository.Commit($"Commit {i}"));
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var first = await HistoryService.GetLogAsync(context, new LogQuery { Take = 2 }, Options, new GraphStateCache(), Token);
        var last = await HistoryService.GetLogAsync(context, new LogQuery { Skip = 4, Take = 2 }, Options, new GraphStateCache(), Token);

        first.Commits.Select(c => c.Id).ShouldBe(commits[..2]);
        first.HasMore.ShouldBeTrue();
        last.Commits.Select(c => c.Id).ShouldBe(commits[4..]);
        last.HasMore.ShouldBeFalse();
    }

    [Fact]
    public async Task StartsFromTheRevisionAndLimitsToThePath()
    {
        _repository.WriteFile("a.txt", "one\n");
        var first = _repository.Commit("One");
        _repository.WriteFile("dir/b.txt", "b\n");
        var second = _repository.Commit("Two");
        _repository.WriteFile("a.txt", "three\n");
        _repository.Commit("Three");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var fromRevision = await HistoryService.GetLogAsync(context, new LogQuery { Revisions = ["HEAD~1"] }, Options, new GraphStateCache(), Token);
        var forPath = await HistoryService.GetLogAsync(context, new LogQuery { Paths = ["dir"] }, Options, new GraphStateCache(), Token);

        fromRevision.Commits.Select(c => c.Id).ShouldBe([second, first]);
        forPath.Commits.Select(c => c.Id).ShouldBe([second]);
    }

    [Theory]
    [InlineData("no-such-branch")]
    [InlineData("--all")]
    public async Task UnknownRevisionIsNotFound(string revision)
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RevisionNotFoundException>(() => HistoryService.GetLogAsync(context, new LogQuery { Revisions = [revision] }, Options, new GraphStateCache(), Token));
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, LogQuery.MaxTake + 1)]
    public async Task RejectsBadPaging(int skip, int take)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => HistoryService.GetLogAsync(context, new LogQuery { Skip = skip, Take = take }, Options, new GraphStateCache(), Token));
    }

    [Fact]
    public async Task RejectsPathsOutsideTheRepository()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => HistoryService.GetLogAsync(context, new LogQuery { Paths = ["../outside"] }, Options, new GraphStateCache(), Token));
    }
}
