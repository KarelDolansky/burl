using System.Text;
using System.Text.Json;
using Burl.Core.Blame;
using Burl.Core.Compare;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Files;
using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Submodules;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;
using CommitResult = Burl.Core.Committing.CommitResult;
using CommitWriteService = Burl.Core.Committing.CommitService;

namespace Burl.Core.Tests.Git;

/// <summary>Settings of the user that change what git prints must not change what Burl reads.</summary>
public sealed class UserConfigurationTests(UserConfigurationTests.Original original) : IClassFixture<UserConfigurationTests.Original>, IDisposable
{
    private const string Lines = "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\n";

    private static readonly (string Key, string Value)[] Settings =
    [
        ("apply.ignoreWhitespace", "change"),
        ("apply.whitespace", "error"),
        ("blame.showEmail", "true"),
        ("color.diff", "always"),
        ("color.status", "always"),
        ("color.ui", "always"),
        ("column.ui", "always"),
        ("commit.cleanup", "strip"),
        ("commit.verbose", "true"),
        ("core.abbrev", "5"),
        ("core.quotePath", "true"),
        ("diff.colorMoved", "zebra"),
        ("diff.context", "7"),
        ("diff.dstPrefix", "new/"),
        ("diff.interHunkContext", "5"),
        ("diff.mnemonicPrefix", "true"),
        ("diff.noprefix", "true"),
        ("diff.orderFile", "/nonexistent/order"),
        ("diff.relative", "true"),
        ("diff.renames", "copies"),
        ("diff.srcPrefix", "old/"),
        ("diff.statNameWidth", "5"),
        ("diff.submodule", "log"),
        ("diff.suppressBlankEmpty", "true"),
        ("diff.wsErrorHighlight", "all"),
        ("format.pretty", "fuller"),
        ("grep.patternType", "perl"),
        ("i18n.commitEncoding", "ISO-8859-2"),
        ("i18n.logOutputEncoding", "ISO-8859-2"),
        ("log.abbrevCommit", "true"),
        ("log.date", "relative"),
        ("log.decorate", "full"),
        ("log.diffMerges", "combined"),
        ("log.follow", "true"),
        ("log.showRoot", "false"),
        ("log.showSignature", "true"),
        ("status.aheadBehind", "false"),
        ("status.branch", "false"),
        ("status.relativePaths", "true"),
        ("status.short", "true"),
        ("status.showStash", "true"),
        ("status.showUntrackedFiles", "no"),
    ];

    private readonly TestRepository _repository = original.Repository.Copy();

    public static TheoryData<string, string> SettingNames =>
        [.. Settings.Select(setting => new TheoryDataRow<string, string>(setting.Key, setting.Value))];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _repository.Dispose();

    [Theory]
    [MemberData(nameof(SettingNames))]
    public async Task ASettingChangesNothingThatIsRead(string key, string value)
    {
        _repository.Git("config", key, value);

        (await original.ReadAsync(_repository)).ShouldBe(original.ReadWithoutSettings);
    }

    [Fact]
    public async Task LinesAreStagedUnderAllOfThem()
    {
        SetAll();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "dir/káva.txt", null, WhitespaceMode.None, Token)).Hunks;
        hunks.Count.ShouldBe(2);

        await LineStagingService.StageLinesAsync(Writer(), context, "dir/káva.txt", new LineSelection(hunks, [5], [5]), Token);

        _repository.Git("cat-file", "blob", ":dir/káva.txt").ShouldBe("one\ntwo\nthree\nfour\nFIVE\nsix\nseven\neight\nnine\nten");
    }

    [Theory]
    [InlineData("Žluťoučký kůň")]
    [InlineData("#12 Subject\n\n# Heading\n\n# ------------------------ >8 ------------------------\nBelow")]
    public async Task ACommitMessageIsStoredWholeAsUtf8UnderAllOfThem(string message)
    {
        SetAll();
        _repository.Git("config", "user.name", GitCli.AuthorName);
        _repository.Git("config", "user.email", GitCli.AuthorEmail);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await CommitWriteService.CommitAsync(
            Writer(), context, "main", seen: null, message, amends: null, TimeSpan.FromMinutes(1), Token);

        result.ShouldBe(new CommitResult(_repository.Git("rev-parse", "HEAD"), message.Split('\n')[0]));
        var stored = _repository.Git("cat-file", "commit", "HEAD");
        stored.ShouldEndWith("\n\n" + message);
        stored.ShouldNotContain("encoding ");
    }

    /// <summary>The settings are the repository's here, so it must be trusted; those of the user need no trust.</summary>
    private static RepositoryWriter Writer() => Writers.CreateTrusting();

    /// <summary>Without the missing order file, which makes git's own <c>commit</c> fail.</summary>
    private void SetAll()
    {
        foreach (var (key, value) in Settings.Where(setting => setting.Key != "diff.orderFile"))
        {
            _repository.Git("config", key, value);
        }
    }

    /// <summary>
    /// The repository the tests start from, and what Burl reads from it: a root commit, a rename, a merge, a submodule
    /// entry, a stash, an upstream, and changes close together. Each test works on its own copy.
    /// </summary>
    public sealed class Original : IAsyncLifetime
    {
        private readonly string _root;
        private readonly string _rename;
        private readonly string _merge;

        public Original()
        {
            Repository.WriteFile("dir/čaj.txt", Lines).WriteFile("other.txt", "\n\nother\n")
                .WriteFile(".gitmodules", "[submodule \"module\"]\n\tpath = module\n\turl = ../module\n");
            _root = Repository.Commit("První commit s háčky");
            Repository.Git("mv", "dir/čaj.txt", "dir/káva.txt");
            Repository.WriteFile("dir/káva.txt", Lines + "ten\n");
            _rename = Repository.Commit("Rename");
            Repository.Git("branch", "base");
            Repository.Git("switch", "--quiet", "--create", "side", _root);
            Repository.WriteFile("side.txt", "side\n").Commit("Side");
            Repository.Git("switch", "--quiet", "main");
            Repository.Git("merge", "--quiet", "--no-ff", "--message", "Merge side", "side");
            _merge = Repository.Git("rev-parse", "HEAD");
            Repository.Git("branch", "--quiet", "--set-upstream-to=base", "main");
            Repository.WriteFile("other.txt", "\n\nstashed\n");
            Repository.Git("stash", "push", "--quiet");
            Repository.Git("update-index", "--add", "--cacheinfo", $"160000,{_root},module");
            Repository.WriteFile("dir/káva.txt", "one\nTWO\nthree\nfour\nFIVE\nsix\nseven\neight\nnine\nten\n").WriteFile("new.txt", "new\n");
        }

        public TestRepository Repository { get; } = TestRepository.Create();

        public string ReadWithoutSettings { get; private set; } = null!;

        public async ValueTask InitializeAsync() => ReadWithoutSettings = await ReadAsync(Repository);

        public ValueTask DisposeAsync()
        {
            Repository.Dispose();
            return ValueTask.CompletedTask;
        }

        /// <summary>Everything Burl reads from <paramref name="repository"/>, a copy of this one.</summary>
        public async Task<string> ReadAsync(TestRepository repository)
        {
            ArgumentNullException.ThrowIfNull(repository);
            await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
            var output = new StringBuilder();
            void Add(string name, object? value) => output.Append(name).Append(": ").AppendLine(JsonSerializer.Serialize(value));

            Add("status", await StatusService.GetStatusAsync(context, Token));
            Add("refs", await RefService.ListAsync(context, Token));
            Add("tracking", await UpstreamTrackingService.GetAsync(context, ["refs/heads/main"], Token));
            Add("stashes", await StashService.ListAsync(context, Token));
            Add("submodules", await SubmoduleService.ListAsync(context, Token));
            Add("log", await LogAsync(context, new LogQuery { AllRefs = true }));
            Add("log of a file", await LogAsync(context, new LogQuery { Paths = ["dir/káva.txt"] }));
            Add("log of an author", await LogAsync(context, new LogQuery { Authors = [GitCli.AuthorEmail] }));
            foreach (var commit in new[] { _root, _rename, _merge })
            {
                Add("commit", await CommitService.GetAsync(context, commit, Token));
            }

            var file = await TreeService.ResolveFileAsync(context, "HEAD", "dir/káva.txt", Token);
            Add("file history", await FileHistoryService.StreamFileHistoryAsync(context, file, 0, 10, Token).ToListAsync(Token));
            Add("line history", await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "other.txt", 1, 3, 0, 10, Token));
            Add("line diff", await FileHistoryService.GetLineDiffAsync(context, "HEAD", "other.txt", 1, 3, _root, Token));
            Add("hunks", await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "dir/káva.txt", null, WhitespaceMode.None, Token));
            Add("submodule hunks", await DiffService.GetHunksAsync(context, FileSide.Parse("HEAD"), FileSide.Index, "module", null, WhitespaceMode.None, Token));
            Add("changed files", await DiffService.GetChangedFilesAsync(context, FileSide.Parse(_root), FileSide.Parse("HEAD"), [], Token));
            Add("comparison", await CompareService.CompareAsync(context, _root, "HEAD", CompareMode.TwoDot, Token));
            await foreach (var chunk in BlameService.StreamAsync(context, _merge, "dir/káva.txt", Token))
            {
                Add("blame", chunk);
            }

            return output.ToString();
        }

        private static Task<LogPage> LogAsync(RepositoryContext context, LogQuery query) =>
            HistoryService.GetLogAsync(context, query, new HistoryOptions { SlowFirstPage = TimeSpan.FromMinutes(10) }, new HistoryCache(), Token);
    }
}
