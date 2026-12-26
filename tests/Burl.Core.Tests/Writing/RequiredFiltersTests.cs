using System.Security.Cryptography;
using System.Text;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Writing;

/// <summary>
/// With <c>filter.&lt;name&gt;.required</c> git stops a write at the first file whose filter fails, and has changed other files
/// by then. So a write must not start when a filter fails.
/// </summary>
public sealed class RequiredFiltersTests : IDisposable
{
    private const string Mine = "mine\n";
    private const string Fails = "echo 'no connection' >&2; exit 1";
    private const string FailsAfterCheck = $"if mkdir .git/checked 2>/dev/null; then cat; else {Fails}; fi";
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static bool KnowsAttributesOfCommits => InstalledGit.Version >= new GitVersion(2, 43, 0);

    private string Log => Path.Combine(_repository.GitDirectory, "filter.log");

    /// <summary>Commits files for <see cref="WriteOperations"/>, with <c>a.txt</c> going through a filter that works for now.</summary>
    private void CommitFiles(string filter = "strict")
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile(".gitattributes", $"a.txt filter={filter}\n");
        Commit("first", "First");
        Commit("base", "Base");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("topic.txt", "topic\n");
        Commit("topic", "Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
        _repository.WriteFile("work.txt", Mine);
        _repository.Git("config", $"filter.{filter}.clean", "cat");
        _repository.Git("config", $"filter.{filter}.required", "true");
        SetFilter("cat", filter);

        void Commit(string content, string message) =>
            _repository.WriteFile("0.txt", content + "\n").WriteFile("a.txt", content + "\n").WriteFile("work.txt", "work\n").Commit(message);
    }

    private void SetFilter(string script, string filter = "strict") => _repository.Git("config", $"filter.{filter}.smudge", script);

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch"), _repository.Git("for-each-ref"), _repository.Git("stash", "list"));

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private Task DoAsync(string operation, RepositoryContext context) => WriteOperations.RunAsync(operation, _repository, context, _backups);

    [Theory]
    [InlineData("switch")]
    [InlineData("detach")]
    [InlineData("create")]
    [InlineData("reset")]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("discard")]
    [InlineData("stash")]
    public async Task Write_IsNotStartedWhenAFilterFails(string operation)
    {
        CommitFiles();
        WriteOperations.Prepare(operation, _repository);
        SetFilter(Fails);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        var failure = await Should.ThrowAsync<FilterFailedException>(() => DoAsync(operation, context));

        failure.Message.ShouldStartWith("Nothing was done: ");
        failure.Output.ShouldContain("no connection");
        failure.Output.ShouldContain("a.txt: smudge filter strict failed");
        State().ShouldBe(before);
        Read("a.txt").ShouldBe("base\n");
        Read("0.txt").ShouldBe("base\n");
        Read("main.txt").ShouldBe("main\n");
        Read("work.txt").ShouldBe(operation == "rebase" ? "work\n" : Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("switch", "topic\n")]
    [InlineData("detach", "topic\n")]
    [InlineData("create", "topic\n")]
    [InlineData("reset", "topic\n")]
    [InlineData("merge", "topic\n")]
    [InlineData("rebase", "topic\n")]
    [InlineData("cherry-pick", "topic\n")]
    [InlineData("revert", "first\n")]
    [InlineData("discard", "first\n")]
    [InlineData("stash", "first\n")]
    public async Task Write_GoesOnWhenTheFiltersWork(string operation, string expected)
    {
        CommitFiles();
        WriteOperations.Prepare(operation, _repository);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync(operation, context);

        Read("a.txt").ShouldBe(expected);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task SwitchAsync_IgnoresAFilterThatMayFail()
    {
        CommitFiles();
        SetFilter(Fails);
        _repository.Git("config", "filter.strict.required", "false");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync("switch", context);

        Read("a.txt").ShouldBe("topic\n");
    }

    [Fact]
    public async Task SwitchAsync_RunsNoFilterWhenFilesAreInTheWay()
    {
        CommitFiles();
        _repository.WriteFile("topic.txt", Mine);
        SetFilter("echo %f >> .git/filter.log; cat");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync("switch", context));

        File.Exists(Log).ShouldBeFalse();
    }

    [Fact]
    public async Task MergeAsync_IntoAnEmptyBranchIsNotStartedWhenAFilterFails()
    {
        Assert.SkipUnless(KnowsAttributesOfCommits, "git older than 2.43 takes the attributes from the working tree.");
        CommitFiles();
        _repository.Git("restore", "work.txt");
        _repository.Git("switch", "--quiet", "--orphan", "empty");
        SetFilter(Fails);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilterFailedException>(() =>
            OperationService.MergeAsync(Writers.CreateTrusting(), context, "empty", "refs/heads/topic", TimeSpan.FromMinutes(1), Token));

        File.Exists(_repository.FullPath("0.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task SwitchAsync_NeedsNoFilterForFilesThatStay()
    {
        CommitFiles();
        _repository.Git("switch", "--quiet", "--create", "docs");
        _repository.WriteFile("docs.txt", "docs\n");
        _repository.Git("add", "docs.txt");
        _repository.Git("commit", "--quiet", "--message", "Docs");
        SetFilter(Fails);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writers.CreateTrusting(), context, "main", leftCommit: null, Token);

        _repository.Git("branch", "--show-current").ShouldBe("main");
    }

    [Fact]
    public async Task SwitchAsync_NeedsNoFilterForFilesOutsideOfASparseCheckout()
    {
        Assert.SkipUnless(new GitCapabilities(InstalledGit.Version).SparseCheckoutRules, "git older than 2.41 does not tell which files a sparse checkout has.");
        _repository.WriteFile(".gitattributes", "*.bin filter=strict\n").WriteFile("in/a.txt", "a\n").WriteFile("out/a.bin", "a\n").Commit("Start");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("in/a.txt", "topic\n").WriteFile("out/a.bin", "topic\n").WriteFile("out/new.bin", "new\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("sparse-checkout", "set", "in");
        _repository.Git("config", "filter.strict.required", "true");
        SetFilter(Fails);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync("switch", context);

        Read("in/a.txt").ShouldBe("topic\n");
        Directory.Exists(_repository.FullPath("out")).ShouldBeFalse();
    }

    /// <summary>git older than 2.43 cannot tell beforehand, and stops part way.</summary>
    [Fact]
    public async Task SwitchAsync_FollowsTheAttributesOfTheOtherBranch()
    {
        CommitFiles();
        _repository.Git("switch", "--quiet", "--create", "plain");
        _repository.WriteFile(".gitattributes", "").WriteFile("a.txt", "plain\n").Commit("Plain");
        SetFilter(Fails);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (KnowsAttributesOfCommits)
        {
            await Should.ThrowAsync<FilterFailedException>(() => DoAsync("switch", context));
            Read("a.txt").ShouldBe("plain\n");
        }
        else
        {
            (await Should.ThrowAsync<FilesNotWrittenException>(() => DoAsync("switch", context))).IsDone.ShouldBeFalse();
        }

        _repository.Git("branch", "--show-current").ShouldBe("plain");
    }

    [Fact]
    public async Task AbortAsync_IsNotStartedWhenAFilterFails()
    {
        CommitFiles();
        _repository.WriteFile("a.txt", "ours\n").WriteFile("work.txt", "work\n").Commit("Ours");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await DoAsync("merge", context);
        var conflict = Read("a.txt");
        SetFilter(Fails);
        var before = State();

        await Should.ThrowAsync<FilterFailedException>(AbortAsync);

        State().ShouldBe(before);
        Read("a.txt").ShouldBe(conflict);

        SetFilter("cat");
        await AbortAsync();
        Read("a.txt").ShouldBe("ours\n");

        Task AbortAsync() => OperationService.AbortAsync(Writers.CreateTrusting(), _backups.Store, context, withoutBackup: false, Token);
    }

    /// <summary>The filter works for the check and fails later, as when the connection is lost.</summary>
    [Theory]
    [InlineData("switch")]
    [InlineData("merge")]
    public async Task Write_TellsThatItStoppedPartWay(string operation)
    {
        CommitFiles();
        SetFilter(FailsAfterCheck);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<FilesNotWrittenException>(() => DoAsync(operation, context));

        failure.IsDone.ShouldBeFalse();
        failure.Message.ShouldContain("stopped part way, because a filter");
        failure.Output.ShouldContain("no connection");
    }

    [Fact]
    public async Task RebaseAsync_ThatStoppedPartWayCanBeAborted()
    {
        CommitFiles();
        WriteOperations.Prepare("rebase", _repository);
        var before = State();
        SetFilter(FailsAfterCheck);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Record.ExceptionAsync(() => DoAsync("rebase", context));

        Assert.SkipWhen(failure is FilesNotWrittenException { IsDone: false }, "This git leaves no rebase that could be aborted.");
        failure.ShouldBeOfType<OperationStoppedException>().Output.ShouldContain("no connection");
        SetFilter("cat");
        await OperationService.AbortAsync(Writers.CreateTrusting(), _backups.Store, context, withoutBackup: false, Token);
        State().ShouldBe(before);
        Read("a.txt").ShouldBe("base\n");
    }

    /// <summary>A filter process may answer later; git goes on without the files that it never returns, and ends with success.</summary>
    [Fact]
    public async Task SwitchAsync_TellsWhenAFilterDidNotReturnAFile()
    {
        CommitFiles();
        const string Start = "0016git-filter-server\\n000eversion=2\\n00000015capability=clean\\n0016capability=smudge\\n0015capability=delay\\n0000";
        const string Returned = "0013status=success\\n0000000atopic\\n00000000";
        const string Delayed = "0013status=delayed\\n000000000013status=success\\n0000";
        File.SetLastWriteTimeUtc(_repository.FullPath("a.txt"), DateTime.UtcNow.AddHours(-1));
        _repository.Git("add", "a.txt");
        _repository.Git("config", "filter.strict.process", $"printf '{Start}'; if mkdir .git/checked 2>/dev/null; then printf '{Returned}'; else printf '{Delayed}'; fi; cat >/dev/null");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<FilesNotWrittenException>(() => DoAsync("switch", context));

        failure.IsDone.ShouldBeTrue();
        failure.Message.ShouldContain("did not return");
        _repository.Git("branch", "--show-current").ShouldBe("topic");
        File.Exists(_repository.FullPath("a.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task SwitchAsync_AsksGitLfsOnlyForObjectsThatAreNotHere()
    {
        CommitObjects(stored: ["1.bin", "2.bin"], missing: ["3.bin"]);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilterFailedException>(() => BranchService.SwitchAsync(Writers.CreateTrusting(), context, "objects", leftCommit: null, Token));

        File.ReadAllLines(Log).ShouldBe(["3.bin"]);
    }

    [Fact]
    public async Task SwitchAsync_ChecksThatGitLfsRunsWithTheSmallestObject()
    {
        CommitObjects(stored: ["large.bin", "1.bin", "medium.bin"], missing: []);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilterFailedException>(() => BranchService.SwitchAsync(Writers.CreateTrusting(), context, "objects", leftCommit: null, Token));

        File.ReadAllLines(Log).ShouldBe(["1.bin"]);
    }

    [Fact]
    public async Task SwitchAsync_DownloadsNoObjectsThatDoNotFitOnTheDisk()
    {
        CommitObjects(stored: [], missing: ["1.bin"], sizeOfMissing: 5_000_000);
        var freeSpace = Substitute.For<IFreeSpace>();
        freeSpace.Below(Arg.Any<string>()).Returns(DiskSpace.Reserve + 9_000_000);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<DiskFullException>(() => BranchService.SwitchAsync(Writers.CreateTrusting(freeSpace: freeSpace), context, "objects", leftCommit: null, Token));

        File.Exists(Log).ShouldBeFalse();
    }

    /// <summary>Commits pointers on the branch <c>objects</c>; the filter only logs what it is asked for.</summary>
    private void CommitObjects(string[] stored, string[] missing, int? sizeOfMissing = null)
    {
        _repository.WriteFile("a.txt", "a\n").Commit("Start");
        _repository.Git("switch", "--quiet", "--create", "objects");
        _repository.WriteFile(".gitattributes", "*.bin filter=lfs\n");
        foreach (var name in stored.Concat(missing))
        {
            var content = Encoding.UTF8.GetBytes(name);
            var id = Convert.ToHexStringLower(SHA256.HashData(content));
            _repository.WriteFile(name, $"version https://git-lfs.github.com/spec/v1\noid sha256:{id}\nsize {(missing.Contains(name) ? sizeOfMissing : null) ?? content.Length}\n");
            if (stored.Contains(name))
            {
                var directory = Directory.CreateDirectory(Path.Combine(_repository.GitDirectory, "lfs", "objects", id[..2], id[2..4]));
                File.WriteAllBytes(Path.Combine(directory.FullName, id), content);
            }
        }

        _repository.Commit("Objects");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile(".git/info/attributes", "*.bin filter=lfs\n");
        _repository.Git("config", "filter.lfs.required", "true");
        SetFilter("echo %f >> .git/filter.log; exit 1", "lfs");
    }
}
