using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.History;

/// <summary>Every filter, alone and combined, selects the same commits as the equivalent <c>git log</c> command line.</summary>
public sealed class HistoryFilterTests(HistoryFilterTests.Original original) : IClassFixture<HistoryFilterTests.Original>, IDisposable
{
    private static readonly HistoryOptions Options = new();

    private readonly TestRepository _repository = original.Repository.Copy();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, LogQuery, string[]> Filters => new()
    {
        { "no filter", new LogQuery(), [] },
        { "one revision", new LogQuery { Revisions = ["topic"] }, ["topic"] },
        { "two revisions", new LogQuery { Revisions = ["topic", "side"] }, ["topic", "side"] },
        { "exclusion", new LogQuery { Revisions = ["^v1", "topic"] }, ["^v1", "topic"] },
        { "range", new LogQuery { Revisions = ["v1..topic"] }, ["v1..topic"] },
        { "range to HEAD", new LogQuery { Revisions = ["topic.."] }, ["topic.."] },
        { "symmetric range", new LogQuery { Revisions = ["side...topic"] }, ["side...topic"] },
        { "all refs", new LogQuery { AllRefs = true }, ["--branches", "--remotes", "--tags", "HEAD"] },
        { "one author", new LogQuery { Authors = ["bob@example.com"] }, ["--author=bob@example.com"] },
        { "two authors", new LogQuery { Authors = ["bob@example.com", "alice@example.com"], AllRefs = true }, ["--author=bob@example.com", "--author=alice@example.com", "--all"] },
        { "author in another case", new LogQuery { Authors = ["carol@example.com"] }, ["--regexp-ignore-case", "--author=carol@example.com"] },
        { "since", new LogQuery { Since = Date("2024-03-01T10:00:00+00:00") }, ["--since=2024-03-01T10:00:00+00:00"] },
        { "until", new LogQuery { Until = Date("2024-02-01T09:00:00+00:00") }, ["--until=2024-02-01T09:00:00+00:00"] },
        { "one path", new LogQuery { Paths = ["src"] }, ["--", "src"] },
        { "two paths", new LogQuery { Paths = ["src/a.txt", "docs"] }, ["--", "src/a.txt", "docs"] },
        {
            "combined",
            new LogQuery { AllRefs = true, Authors = ["alice@example.com"], Paths = ["src", "side.txt"], Since = Date("2024-02-01T00:00:00+00:00") },
            ["--all", "--author=alice@example.com", "--since=2024-02-01T00:00:00+00:00", "--", "src", "side.txt"]
        },
    };

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task FilterMatchesGitLog(string name, LogQuery query, string[] gitArguments)
    {
        ArgumentNullException.ThrowIfNull(gitArguments);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, query with { Take = LogQuery.MaxTake }, Options, new HistoryCache(), Token);

        page.Commits.Select(c => c.Id).ShouldBe(GitLog(gitArguments), name);
        page.Commits.ShouldNotBeEmpty(name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task AnAuthorIsFoundUnderTheAddressOfTheMailmap(string? logMailmap)
    {
        _repository.WriteFile(".mailmap", "Robert Example <robert@example.com> <bob@example.com>\n").Commit("Mailmap");
        if (logMailmap is not null)
        {
            _repository.Git("config", "log.mailmap", logMailmap);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery { Authors = ["robert@example.com"] }, Options, new HistoryCache(), Token);

        page.Commits.Select(c => c.Id).ShouldBe(GitLog(["--no-mailmap", "--author=bob@example.com"]));
        page.Commits.ShouldNotBeEmpty();
        page.Commits.ShouldAllBe(c => c.AuthorName == "Robert Example" && c.AuthorEmail == "robert@example.com");
    }

    [Fact]
    public async Task PathLimitedHistoryRewritesParentsPastLeftOutCommits()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery { Paths = ["src"] }, Options, new HistoryCache(), Token);

        page.Commits.Select(c => string.Join(' ', [c.Id, .. c.Parents]))
            .ShouldBe(_repository.Git("log", "--parents", "--topo-order", "--format=%H %P", "--", "src").Split('\n').Select(line => line.TrimEnd()));
    }

    [Theory]
    [InlineData("parser", false, false, new[] { "Fix parser for renamed files", "Document the parser", "fix typo in parser", "Add parser" })]
    [InlineData("Fix", false, true, new[] { "Fix parser for renamed files" })]
    [InlineData("^fix", true, false, new[] { "Fix parser for renamed files", "fix typo in parser" })]
    [InlineData("^fix", true, true, new[] { "fix typo in parser" })]
    [InlineData("carol@example", false, false, new[] { "Document the parser" })]
    [InlineData("Bob Example", false, true, new[] { "fix typo in parser", "Write the readme" })]
    public async Task TextSearchesMessageAndAuthor(string text, bool regex, bool matchCase, string[] subjects)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery { Text = new TextFilter(text, regex, matchCase) }, Options, new HistoryCache(), Token);

        page.Commits.Select(c => c.Subject).ShouldBe(subjects, ignoreOrder: true);
    }

    [Fact]
    public async Task TextSearchFindsACommitByItsIdAndTheBody()
    {
        var withBody = CommitAs(_repository, "Alice Example", "alice@example.com", "2024-08-01T10:00:00+00:00", "Subject\n\nThe body mentions zebras.", ("z.txt", "1\n"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var byId = await HistoryService.GetLogAsync(context, new LogQuery { Text = new TextFilter(withBody[..10].ToUpperInvariant()) }, Options, new HistoryCache(), Token);
        var byBody = await HistoryService.GetLogAsync(context, new LogQuery { Text = new TextFilter("zebras") }, Options, new HistoryCache(), Token);

        byId.Commits.ShouldHaveSingleItem().Id.ShouldBe(withBody);
        byBody.Commits.ShouldHaveSingleItem().Id.ShouldBe(withBody);
    }

    [Fact]
    public async Task TextSearchPagesOverTheMatches()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var all = GitLog(["--all", "--regexp-ignore-case", "--grep=parser"]);

        var first = await HistoryService.GetLogAsync(context, new LogQuery { AllRefs = true, Text = new TextFilter("parser"), Take = 3 }, Options, new HistoryCache(), Token);
        var second = await HistoryService.GetLogAsync(context, new LogQuery { AllRefs = true, Text = new TextFilter("parser"), Skip = 3, Take = 3 }, Options, new HistoryCache(), Token);

        first.Commits.Select(c => c.Id).ShouldBe(all[..3]);
        first.HasMore.ShouldBeTrue();
        second.Commits.Select(c => c.Id).ShouldBe(all[3..]);
        second.HasMore.ShouldBeFalse();
    }

    [Fact]
    public async Task TextSearchCombinesWithTheOtherFilters()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(
            context,
            new LogQuery { Authors = ["alice@example.com"], Paths = ["src"], Text = new TextFilter("parser") },
            Options,
            new HistoryCache(),
            Token);

        page.Commits.Select(c => c.Id).ShouldBe(GitLog(["--author=alice@example.com", "--regexp-ignore-case", "--grep=parser", "--", "src"]));
    }

    [Theory]
    [InlineData("(unclosed", true)]
    [InlineData("", false)]
    public async Task RejectsABadSearchText(string text, bool regex)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() =>
            HistoryService.GetLogAsync(context, new LogQuery { Text = new TextFilter(text, regex) }, Options, new HistoryCache(), Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<alice@example.com>")]
    public async Task RejectsABadAuthor(string author)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() =>
            HistoryService.GetLogAsync(context, new LogQuery { Authors = [author] }, Options, new HistoryCache(), Token));
    }

    [Fact]
    public async Task AuthorIsMatchedLiterally()
    {
        CommitAs(_repository, "Dot Example", "a.b@example.com", "2024-08-01T10:00:00+00:00", "Dot", ("d.txt", "1\n"));
        CommitAs(_repository, "Other Example", "axb@example.com", "2024-08-02T10:00:00+00:00", "Other", ("e.txt", "1\n"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await HistoryService.GetLogAsync(context, new LogQuery { Authors = ["a.b@example.com"] }, Options, new HistoryCache(), Token);

        page.Commits.ShouldHaveSingleItem().Subject.ShouldBe("Dot");
    }

    [Theory]
    [InlineData("no-such..topic")]
    [InlineData("topic...-x")]
    [InlineData("^")]
    public async Task UnknownRangeSideIsNotFound(string revision)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RevisionNotFoundException>(() =>
            HistoryService.GetLogAsync(context, new LogQuery { Revisions = [revision] }, Options, new HistoryCache(), Token));
    }

    [Fact]
    public async Task SuggestsACommitGraphOnlyWhenTheFirstPageIsSlowAndThereIsNone()
    {
        var slow = new HistoryOptions { SlowFirstPage = TimeSpan.Zero };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var withoutGraph = await HistoryService.GetLogAsync(context, new LogQuery(), slow, new HistoryCache(), Token);
        var laterPage = await HistoryService.GetLogAsync(context, new LogQuery { Skip = 1 }, slow, new HistoryCache(), Token);
        var fast = await HistoryService.GetLogAsync(context, new LogQuery(), Options, new HistoryCache(), Token);
        _repository.Git("commit-graph", "write", "--reachable");
        var withGraph = await HistoryService.GetLogAsync(context, new LogQuery(), slow, new HistoryCache(), Token);

        withoutGraph.SuggestCommitGraph.ShouldBeTrue();
        laterPage.SuggestCommitGraph.ShouldBeFalse();
        fast.SuggestCommitGraph.ShouldBeFalse();
        withGraph.SuggestCommitGraph.ShouldBeFalse();
    }

    [Fact]
    public async Task GraphComesWithEveryPageUnlessCommitFiltersLeaveGaps()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var cache = new HistoryCache();

        var plain = await HistoryService.GetLogAsync(context, new LogQuery { AllRefs = true, Paths = ["src", "docs"] }, Options, cache, Token);
        var byAuthor = await HistoryService.GetLogAsync(context, new LogQuery { Authors = ["bob@example.com"] }, Options, cache, Token);
        var byText = await HistoryService.GetLogAsync(context, new LogQuery { Text = new TextFilter("parser") }, Options, cache, Token);

        plain.Graph.ShouldNotBeNull().Count.ShouldBe(plain.Commits.Count);
        byAuthor.Graph.ShouldBeNull();
        byText.Graph.ShouldBeNull();
    }

    [Fact]
    public async Task LaterPagesContinueTheGraphWithOrWithoutTheCache()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var query = new LogQuery { AllRefs = true };
        var whole = await HistoryService.GetLogAsync(context, query, Options, new HistoryCache(), Token);
        var cache = new HistoryCache();

        var first = await HistoryService.GetLogAsync(context, query with { Take = 3 }, Options, cache, Token);
        var cached = await HistoryService.GetLogAsync(context, query with { Skip = 3, Take = 3 }, Options, cache, Token);
        var replayed = await HistoryService.GetLogAsync(context, query with { Skip = 3, Take = 3 }, Options, new HistoryCache(), Token);

        var expected = whole.Graph.ShouldNotBeNull().Skip(3).Take(3).Select(Describe).ToList();
        first.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(whole.Graph.Take(3).Select(Describe));
        cached.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(expected);
        replayed.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(expected);
    }

    [Fact]
    public async Task ANarrowGraphIsCutWithoutChangingTheFollowingPages()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var cache = new HistoryCache();
        var query = new LogQuery { AllRefs = true, Take = 2 };
        var whole = await HistoryService.GetLogAsync(context, query with { Take = LogQuery.MaxTake }, Options, new HistoryCache(), Token);

        var first = await HistoryService.GetLogAsync(context, query with { Lanes = 1 }, Options, cache, Token);
        var second = await HistoryService.GetLogAsync(context, query with { Skip = 2 }, Options, cache, Token);

        var graph = whole.Graph.ShouldNotBeNull();
        first.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(graph.Take(2).Select(row => Describe(row.Within(1))));
        second.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(graph.Skip(2).Take(2).Select(Describe));
    }

    [Fact]
    public async Task AMovedRefStartsANewGraph()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var cache = new HistoryCache();
        var query = new LogQuery { AllRefs = true, Take = 2 };
        await HistoryService.GetLogAsync(context, query, Options, cache, Token);
        _repository.Git("switch", "--quiet", "side");
        CommitAs(_repository, "Alice Example", "alice@example.com", "2024-09-01T10:00:00+00:00", "More side work", ("side.txt", "2\n"));
        _repository.Git("switch", "--quiet", "main");

        var whole = await HistoryService.GetLogAsync(context, query with { Take = LogQuery.MaxTake }, Options, new HistoryCache(), Token);
        var second = await HistoryService.GetLogAsync(context, query with { Skip = 2 }, Options, cache, Token);

        second.Graph.ShouldNotBeNull().Select(Describe).ShouldBe(whole.Graph.ShouldNotBeNull().Skip(2).Take(2).Select(Describe));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task FollowingPagesComeFromTheCommitsReadAhead(int take)
    {
        using var runner = new Infrastructure.ObservedGitRunner(Infrastructure.Runners.Create());
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);
        var query = new LogQuery { AllRefs = true, Take = take };
        var whole = await HistoryService.GetLogAsync(context, query with { Take = LogQuery.MaxTake }, Options, new HistoryCache(), Token);
        var cache = new HistoryCache();
        var reads = runner.Requests.Count;

        var pages = new List<LogPage>();
        for (var skip = 0; skip < whole.Commits.Count; skip += take)
        {
            pages.Add(await HistoryService.GetLogAsync(context, query with { Skip = skip }, Options, cache, Token));
        }

        pages.SelectMany(page => page.Commits).Select(commit => commit.Id).ShouldBe(whole.Commits.Select(commit => commit.Id));
        pages.SelectMany(page => page.Graph.ShouldNotBeNull()).Select(Describe).ShouldBe(whole.Graph.ShouldNotBeNull().Select(Describe));
        pages.Select(page => page.HasMore).ShouldBe(pages.Select((_, index) => index < pages.Count - 1));
        var logReads = runner.Requests.Skip(reads).Count(request => request.Subcommand == "log");
        var perRead = take * HistoryService.ReadAheadPages;
        logReads.ShouldBe((whole.Commits.Count + perRead - 1) / perRead);
    }

    private static string Describe(GraphRow row) => $"{row.Lane}: {string.Join(", ", row.Lines)}";

    private static DateTimeOffset Date(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static Dictionary<string, string> Dates(string date) => new()
    {
        ["GIT_AUTHOR_DATE"] = date,
        ["GIT_COMMITTER_DATE"] = date,
    };

    private string[] GitLog(IReadOnlyList<string> arguments)
    {
        var output = _repository.Git(["log", "--format=%H", "--topo-order", .. arguments]);
        return output.Length == 0 ? [] : output.Split('\n');
    }

    private static string CommitAs(TestRepository repository, string name, string email, string date, string message, params (string Path, string Content)[] files)
    {
        foreach (var (path, content) in files)
        {
            repository.WriteFile(path, content);
        }

        var environment = Dates(date);
        environment["GIT_AUTHOR_NAME"] = name;
        environment["GIT_AUTHOR_EMAIL"] = email;
        GitCli.Expect(repository.Path, null, "add", "--all");
        GitCli.Expect(repository.Path, environment, "commit", "--quiet", "--message", message);
        return repository.Git("rev-parse", "HEAD");
    }

    /// <summary>The repository the tests start from; each test works on its own copy.</summary>
    public sealed class Original : IDisposable
    {
        public Original()
        {
            CommitAs(Repository, "Alice Example", "alice@example.com", "2024-01-01T10:00:00+00:00", "Add parser", ("src/a.txt", "1\n"));
            CommitAs(Repository, "Bob Example", "bob@example.com", "2024-02-01T10:00:00+01:00", "Write the readme", ("docs/readme.md", "1\n"));
            Repository.Git("tag", "v1");
            Repository.Git("switch", "--quiet", "--create", "topic");
            CommitAs(Repository, "Alice Example", "alice@example.com", "2024-03-01T10:00:00+00:00", "Fix parser for renamed files", ("src/b.txt", "1\n"));
            CommitAs(Repository, "Carol Example", "Carol@Example.com", "2024-04-01T10:00:00-05:00", "Document the parser", ("docs/parser.md", "1\n"));
            Repository.Git("switch", "--quiet", "main");
            CommitAs(Repository, "Bob Example", "bob@example.com", "2024-05-01T10:00:00+00:00", "fix typo in parser", ("src/a.txt", "2\n"));
            GitCli.Expect(Repository.Path, Dates("2024-06-01T10:00:00+00:00"), "merge", "--quiet", "--no-edit", "topic");
            Repository.Git("switch", "--quiet", "--create", "side", "v1");
            CommitAs(Repository, "Alice Example", "alice@example.com", "2024-07-01T10:00:00+00:00", "Side work", ("side.txt", "1\n"));
            Repository.Git("switch", "--quiet", "main");
        }

        public TestRepository Repository { get; } = TestRepository.Create();

        public void Dispose() => Repository.Dispose();
    }
}
