using Burl.Core.Compare;
using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

/// <summary><c>burl diff</c>, <c>log</c>, <c>show</c> and <c>blame</c> validated with git against a real repository, like the launching process does.</summary>
public sealed class LaunchRequestResolverTests(LaunchRequestResolverTests.Original original) : IClassFixture<LaunchRequestResolverTests.Original>, IDisposable
{
    private readonly TestRepository _repository = original.Repository.Copy();
    private readonly string _first = original.First;
    private readonly string _second = original.Second;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LaunchRequestResolver Resolver => original.Resolver;

    private string WorkingTree => Path.GetFullPath(_repository.Path);

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task A_launch_without_diff_opens_its_path()
    {
        var request = await Resolver.ResolveAsync(new LaunchOptions(false, null, false, Path: WorkingTree), WorkingTree, Ct);

        request.ShouldBe(new LaunchRequest(WorkingTree, IsExplicit: true));
    }

    [Fact]
    public async Task Diff_resolves_the_revision_to_a_commit_and_keeps_what_was_typed()
    {
        var target = await ResolveAsync(WorkingTree, new DiffCommand(false, ["HEAD~1"], []));

        target.Revision.ShouldBe(_first);
        target.RevisionLabel.ShouldBe("HEAD~1");
        target.Staged.ShouldBeFalse();
        target.Paths.ShouldBeEmpty();
    }

    [Fact]
    public async Task Diff_paths_are_relative_to_the_current_directory()
    {
        var src = Path.Combine(WorkingTree, "src");

        var target = await ResolveAsync(src, new DiffCommand(true, [], ["app.ts", "../README.md", "gone.ts", "."]));

        target.Staged.ShouldBeTrue();
        target.Paths.ShouldBe(["src/app.ts", "README.md", "src/gone.ts", "src"]);
    }

    [Fact]
    public async Task A_command_runs_in_a_directory_on_this_computer()
    {
        (await Should.ThrowAsync<LaunchValidationException>(() => ResolveAsync(Path.Combine(WorkingTree, "README.md"), new DiffCommand(false, [], []))))
            .Message.ShouldContain("is a file");
        (await Should.ThrowAsync<LaunchValidationException>(() => ResolveAsync("ssh://git.example.com/work/repo.git", new DiffCommand(false, [], []))))
            .Message.ShouldContain("is on a server");
    }

    [Fact]
    public async Task Diff_tells_revisions_and_paths_apart_without_a_double_dash()
    {
        var target = await ResolveAsync(WorkingTree, new DiffCommand(false, [_second[..10], "src"], []));

        target.Revision.ShouldBe(_second);
        target.Paths.ShouldBe(["src"]);
    }

    [Theory]
    [InlineData("nope", "'nope' is neither a revision nor a path")]
    [InlineData("main..nope", "'nope' is not a commit")]
    public async Task Diff_rejects_what_git_would_not_understand(string argument, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, [argument], [])));

        exception.Message.ShouldContain(message);
    }

    [Theory]
    [InlineData("HEAD~1..main", "HEAD~1", "main", CompareMode.TwoDot)]
    [InlineData("HEAD~1...", "HEAD~1", "HEAD", CompareMode.ThreeDot)]
    [InlineData("..HEAD~1", "HEAD", "HEAD~1", CompareMode.TwoDot)]
    public async Task Diff_of_a_range_opens_the_compare_view_with_the_revisions_as_typed(string range, string a, string b, CompareMode mode)
    {
        var request = await Resolver.ResolveAsync(Options(new DiffCommand(false, [range], [])), Path.Combine(WorkingTree, "src"), Ct);

        request.ShouldBe(new LaunchRequest(request.Path, IsExplicit: true, Compare: new CompareTarget(a, b, mode)));
        Path.GetFullPath(request.Path).ShouldBe(WorkingTree);
    }

    [Theory]
    [InlineData(false, new[] { "HEAD~1", "HEAD" }, new string[0], "given as one range")]
    [InlineData(false, new[] { "HEAD~2..HEAD..main" }, new string[0], "given as one range")]
    [InlineData(true, new[] { "HEAD~1..HEAD" }, new string[0], "leave it out to compare two revisions")]
    [InlineData(false, new[] { "HEAD~1..HEAD" }, new[] { "src" }, "leave out the paths")]
    public async Task Diff_of_two_revisions_takes_one_range_without_staged_or_paths(bool staged, string[] arguments, string[] paths, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(Options(new DiffCommand(staged, arguments, paths)), WorkingTree, Ct));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Diff_from_the_merge_base_needs_a_common_ancestor()
    {
        _repository.Git("switch", "--quiet", "--orphan", "unrelated");
        _repository.WriteFile("other.txt", "other\n");
        _repository.Commit("Unrelated");
        _repository.Git("switch", "--quiet", "main");

        var twoDot = await Resolver.ResolveAsync(Options(new DiffCommand(false, ["main..unrelated"], [])), WorkingTree, Ct);
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(Options(new DiffCommand(false, ["main...unrelated"], [])), WorkingTree, Ct));

        twoDot.Compare.ShouldBe(new CompareTarget("main", "unrelated", CompareMode.TwoDot));
        exception.Message.ShouldContain("no common ancestor");
    }

    [Fact]
    public async Task Diff_of_a_range_works_in_a_bare_repository()
    {
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            _repository.Git("clone", "--quiet", "--bare", WorkingTree, bare.FullName);

            var request = await Resolver.ResolveAsync(Options(new DiffCommand(false, ["HEAD~1..HEAD"], [])), bare.FullName, Ct);

            request.Compare.ShouldBe(new CompareTarget("HEAD~1", "HEAD", CompareMode.TwoDot));
        }
        finally
        {
            TestDirectory.Delete(bare.FullName);
        }
    }

    [Fact]
    public async Task Diff_rejects_an_argument_that_is_both_a_revision_and_a_path()
    {
        _repository.Git("branch", "README.md");

        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, ["README.md"], [])));

        exception.Message.ShouldContain("use '--'");
    }

    [Theory]
    [InlineData("missing.txt", "did not match any file known to git")]
    [InlineData("../outside.txt", "is outside the repository")]
    [InlineData(".git/config", "inside a .git directory")]
    public async Task Diff_rejects_paths_git_does_not_know(string path, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(false, [], [path])));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Diff_rejects_staged_with_a_revision()
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveAsync(WorkingTree, new DiffCommand(true, ["HEAD~1"], [])));

        exception.Message.ShouldContain("--staged <rev>");
    }

    [Fact]
    public async Task Diff_outside_a_repository_explains_it()
    {
        var outside = Directory.CreateTempSubdirectory("burl-not-a-repo-");
        try
        {
            await Should.ThrowAsync<LaunchValidationException>(
                () => Resolver.ResolveAsync(Options(new DiffCommand(false, [], [])), outside.FullName, Ct));
        }
        finally
        {
            outside.Delete();
        }
    }

    [Fact]
    public async Task Log_without_revisions_starts_at_HEAD_like_git()
    {
        var target = await ResolveHistoryAsync(WorkingTree, new LogCommand([], []));

        target.Revisions.ShouldBe(["HEAD"]);
        target.Paths.ShouldBeEmpty();
        target.Commit.ShouldBeNull();
    }

    [Fact]
    public async Task Log_keeps_revisions_ranges_and_exclusions_as_typed_after_checking_them()
    {
        var target = await ResolveHistoryAsync(WorkingTree, new LogCommand(["HEAD~1..HEAD", "^HEAD~1", "main...HEAD", "..main", _second[..10]], []));

        target.Revisions.ShouldBe(["HEAD~1..HEAD", "^HEAD~1", "main...HEAD", "..main", _second[..10]]);
    }

    [Fact]
    public async Task Log_paths_are_relative_to_the_current_directory_and_need_not_exist_after_the_double_dash()
    {
        var src = Path.Combine(WorkingTree, "src");

        var target = await ResolveHistoryAsync(src, new LogCommand(["HEAD", "app.ts"], ["../README.md", "removed-long-ago.ts", "."]));

        target.Revisions.ShouldBe(["HEAD"]);
        target.Paths.ShouldBe(["src/app.ts", "README.md", "src/removed-long-ago.ts", "src"]);
    }

    [Theory]
    [InlineData("nope", "'nope' is neither a revision nor a path")]
    [InlineData("nope..HEAD", "'nope..HEAD' does not name a commit in")]
    [InlineData("^nope", "'^nope' does not name a commit in")]
    public async Task Log_rejects_revisions_git_does_not_know(string argument, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveHistoryAsync(WorkingTree, new LogCommand([argument], [])));

        exception.Message.ShouldContain(message);
    }

    [Theory]
    [InlineData("../outside.txt", "is outside the repository")]
    [InlineData(".git/config", "inside a .git directory")]
    public async Task Log_rejects_paths_outside_the_repository(string path, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveHistoryAsync(WorkingTree, new LogCommand([], [path])));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Log_in_a_bare_repository_takes_every_argument_before_the_double_dash_as_a_revision()
    {
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            _repository.Git("clone", "--quiet", "--bare", WorkingTree, bare.FullName);

            var request = await Resolver.ResolveAsync(new LaunchOptions(false, null, false, Log: new LogCommand(["HEAD"], ["src"])), bare.FullName, Ct);

            Path.GetFullPath(request.Path).TrimEnd(Path.DirectorySeparatorChar).ShouldBe(bare.FullName.TrimEnd(Path.DirectorySeparatorChar));
            var target = request.History.ShouldNotBeNull();
            target.Revisions.ShouldBe(["HEAD"]);
            target.Paths.ShouldBe(["src"]);
        }
        finally
        {
            TestDirectory.Delete(bare.FullName);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("HEAD~1")]
    public async Task Show_lists_from_the_commit_with_its_detail_open(string? revision)
    {
        var expected = revision is null ? _second : _first;

        var target = await ResolveHistoryAsync(WorkingTree, new ShowCommand(revision));

        target.Revisions.ShouldBe([expected]);
        target.Paths.ShouldBeEmpty();
        target.Commit.ShouldBe(expected);
    }

    [Theory]
    [InlineData("HEAD~1..HEAD", "use burl log HEAD~1..HEAD")]
    [InlineData("HEAD:README.md", "'HEAD:README.md' is not a commit in")]
    [InlineData("nope", "'nope' is not a commit in")]
    public async Task Show_rejects_what_is_not_one_commit(string revision, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => ResolveHistoryAsync(WorkingTree, new ShowCommand(revision)));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Log_and_show_without_commits_explain_it()
    {
        using var empty = TestRepository.Create();
        var path = Path.GetFullPath(empty.Path);

        var log = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(new LaunchOptions(false, null, false, Log: new LogCommand([], [])), path, Ct));
        var show = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(new LaunchOptions(false, null, false, Show: new ShowCommand(null)), path, Ct));

        log.Message.ShouldContain("has no commits yet");
        show.Message.ShouldContain("has no commits yet");
    }

    [Fact]
    public async Task Log_lines_take_the_file_relative_to_the_current_directory_and_clamp_the_end()
    {
        var files = await ResolveFilesAsync(Path.Combine(WorkingTree, "src"), Log([], new LineRangeArgument(1, int.MaxValue, "app.ts")));

        files.ShouldBe(new FilesTarget(null, "src/app.ts", FilesPanel.LineHistory, 1, 1));
    }

    [Fact]
    public async Task Log_lines_resolve_the_revision_to_a_commit()
    {
        var files = await ResolveFilesAsync(WorkingTree, Log(["HEAD~1"], new LineRangeArgument(1, 1, "src/gone.ts")));

        files.ShouldBe(new FilesTarget(_first, "src/gone.ts", FilesPanel.LineHistory, 1, 1));
    }

    [Theory]
    [InlineData(new[] { "HEAD", "src" }, "README.md", 1, "cannot be used with paths")]
    [InlineData(new[] { "HEAD~1..HEAD" }, "README.md", 1, "at most one revision")]
    [InlineData(new[] { "HEAD~1", "HEAD" }, "README.md", 1, "at most one revision")]
    [InlineData(new string[0], "README.md", 2, "'README.md' has fewer than 2 lines in HEAD")]
    [InlineData(new string[0], "nope.ts", 1, "'nope.ts' is not a file in HEAD")]
    [InlineData(new string[0], "src", 1, "'src' is not a file in HEAD")]
    public async Task Log_lines_reject_what_git_log_L_would_not_take(string[] arguments, string file, int line, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(Log(arguments, new LineRangeArgument(line, line, file)), WorkingTree, Ct));

        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task Log_lines_reject_a_file_stored_by_Git_LFS()
    {
        _repository.CommitLfsFile("data.csv", "one\n");

        var exception = await Should.ThrowAsync<LaunchValidationException>(
            () => Resolver.ResolveAsync(Log([], new LineRangeArgument(1, 1, "data.csv")), WorkingTree, Ct));

        exception.Message.ShouldBe("'data.csv' is stored by Git LFS, so git has no history of its lines.");
    }

    [Theory]
    [InlineData("src/app.ts", null)]
    [InlineData("src/app.ts:1", 1)]
    public async Task Blame_annotates_a_file_of_HEAD_at_an_optional_line(string target, int? line)
    {
        var files = await ResolveFilesAsync(WorkingTree, Blame(target));

        files.ShouldBe(new FilesTarget(null, "src/app.ts", FilesPanel.Annotate, line, null));
    }

    [Fact]
    public async Task Blame_takes_a_file_whose_name_ends_in_a_line_number_as_the_file()
    {
        var blob = _repository.Git("hash-object", "-w", "README.md");
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},notes:2");
        _repository.Git("-c", "core.protectNTFS=false", "commit", "--quiet", "--message", "Add notes");

        var files = await ResolveFilesAsync(WorkingTree, Blame("notes:2"));

        files.ShouldBe(new FilesTarget(null, "notes:2", FilesPanel.Annotate, null, null));
    }

    [Theory]
    [InlineData("src/app.ts:2", "'src/app.ts' has fewer than 2 lines in HEAD")]
    [InlineData("src/app.ts:0", "line numbers start at 1")]
    [InlineData("src", "'src' is not a file in HEAD")]
    [InlineData("nope.ts:3", "'nope.ts' is not a file in HEAD")]
    [InlineData("../outside.ts", "is outside the repository")]
    public async Task Blame_rejects_what_is_not_a_line_of_a_file_of_HEAD(string target, string message)
    {
        var exception = await Should.ThrowAsync<LaunchValidationException>(() => Resolver.ResolveAsync(Blame(target), WorkingTree, Ct));

        exception.Message.ShouldContain(message);
    }

    private static LaunchOptions Log(string[] arguments, LineRangeArgument lines) =>
        new(false, null, false, Log: new LogCommand(arguments, [], lines));

    private static LaunchOptions Blame(string target) => new(false, null, false, Blame: new BlameCommand(target));

    private async Task<FilesTarget> ResolveFilesAsync(string currentDirectory, LaunchOptions options)
    {
        var request = await Resolver.ResolveAsync(options, currentDirectory, Ct);
        request.Path.ShouldBe(WorkingTree);
        request.IsExplicit.ShouldBeTrue();
        request.Target.ShouldBeNull();
        request.History.ShouldBeNull();
        return request.Files.ShouldNotBeNull();
    }

    private Task<HistoryTarget> ResolveHistoryAsync(string currentDirectory, LogCommand log) =>
        ResolveHistoryAsync(currentDirectory, new LaunchOptions(false, null, false, Log: log));

    private Task<HistoryTarget> ResolveHistoryAsync(string currentDirectory, ShowCommand show) =>
        ResolveHistoryAsync(currentDirectory, new LaunchOptions(false, null, false, Show: show));

    private async Task<HistoryTarget> ResolveHistoryAsync(string currentDirectory, LaunchOptions options)
    {
        var request = await Resolver.ResolveAsync(options, currentDirectory, Ct);
        request.Path.ShouldBe(WorkingTree);
        request.IsExplicit.ShouldBeTrue();
        request.Target.ShouldBeNull();
        return request.History.ShouldNotBeNull();
    }

    private async Task<LaunchTarget> ResolveAsync(string currentDirectory, DiffCommand diff)
    {
        var request = await Resolver.ResolveAsync(Options(diff), currentDirectory, Ct);
        request.Path.ShouldBe(WorkingTree);
        request.IsExplicit.ShouldBeTrue();
        return request.Target.ShouldNotBeNull();
    }

    private static LaunchOptions Options(DiffCommand diff) => new(false, null, false, Diff: diff);

    /// <summary>One host for all tests, and the repository they start from; each test works on its own copy.</summary>
    public sealed class Original : IAsyncLifetime
    {
        private TestBurlHost _host = null!;

        public TestRepository Repository { get; } = TestRepository.Create();

        public string First { get; private set; } = null!;

        public string Second { get; private set; } = null!;

        internal LaunchRequestResolver Resolver => _host.Services.GetRequiredService<LaunchRequestResolver>();

        public async ValueTask InitializeAsync()
        {
            Repository.WriteFile("src/app.ts", "one\n");
            Repository.WriteFile("src/gone.ts", "gone\n");
            Repository.WriteFile("README.md", "readme\n");
            First = Repository.Commit("First");
            Repository.WriteFile("src/app.ts", "two\n");
            Second = Repository.Commit("Second");
            Repository.DeleteFile("src/gone.ts");
            _host = await TestBurlHost.StartAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            Repository.Dispose();
        }
    }
}
