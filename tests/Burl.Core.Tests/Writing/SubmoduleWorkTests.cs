using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>What is in the directory of a submodule is only there: git asks nobody before it deletes it with the submodule.</summary>
public sealed class SubmoduleWorkTests : IDisposable
{
    private const string Mine = "mine\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly TestBackups _backups = new();

    public SubmoduleWorkTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").Commit("Base");
    }

    public void Dispose()
    {
        _backups.Dispose();
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.CreateTrusting();

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private string State() => string.Join('\n', _repository.Git("rev-parse", "HEAD"), _repository.Git("status", "--porcelain=v2", "--branch"), _repository.Git("for-each-ref"));

    /// <summary>A repository inside this one with a commit that is nowhere else and changes that are in no commit.</summary>
    private void CreateNested(string path)
    {
        _repository.Git("init", "--quiet", path);
        _repository.WriteFile($"{path}/file.txt", "1\n");
        _repository.Git("-C", path, "add", "file.txt");
        _repository.Git("-C", path, "-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "commit", "--quiet", "--message", "Only here");
    }

    /// <summary>Commits on a branch without a look at the working tree, in which the nested repository stays.</summary>
    private string CommitOn(string branch, string start, Action change)
    {
        var current = _repository.Git("symbolic-ref", "HEAD");
        _repository.Git("branch", "--force", branch, start);
        _repository.Git("symbolic-ref", "HEAD", "refs/heads/" + branch);
        _repository.Git("reset", "--quiet");
        change();
        _repository.Git("commit", "--quiet", "--message", "On " + branch);
        var commit = _repository.Git("rev-parse", "HEAD");
        _repository.Git("symbolic-ref", "HEAD", current);
        _repository.Git("reset", "--quiet");
        return commit;
    }

    private void Record(string path, string blob) => _repository.Git("update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");

    /// <summary><c>main</c> has a nested repository, and <c>file</c> replaces it by a file.</summary>
    private void PrepareReplaced(string nested, string file)
    {
        CreateNested(nested);
        _repository.Git("add", nested);
        _repository.Git("commit", "--quiet", "--message", "Nested");
        CommitOn("file", "main", () =>
        {
            _repository.Git("rm", "--quiet", "--cached", nested);
            Record(file, _repository.Git("rev-parse", "HEAD:a.txt"));
        });
        _repository.WriteFile($"{nested}/file.txt", Mine).WriteFile($"{nested}/new.txt", Mine);
    }

    private void CommitMore() => _repository.WriteFile("b.txt", "b\n").Git("add", "b.txt");

    private async Task DoAsync(string operation, RepositoryContext context)
    {
        var head = _repository.Git("rev-parse", "HEAD");
        var file = _repository.Git("rev-parse", "file");
        switch (operation)
        {
            case "switch":
                await BranchService.SwitchAsync(Writer, context, "file", leftCommit: null, Token);
                break;
            case "detach":
                await BranchService.DetachAsync(Writer, context, file, leftCommit: null, Token);
                break;
            case "create":
                await BranchService.CreateAsync(Writer, context, "topic", "refs/heads/file", switchTo: true, leftCommit: null, Token);
                break;
            case "reset":
                await ResetService.ResetAsync(Writer, context, "main", head, file, ResetMode.Drop, evenIfPublished: false, Token);
                break;
            case "fast-forward" or "merge":
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/file", Timeout, Token);
                break;
            case "rebase":
                await OperationService.RebaseAsync(Writer, context, "main", "refs/heads/file", Timeout, Token);
                break;
            case "cherry-pick":
                await OperationService.CherryPickAsync(Writer, context, "main", file, Timeout, Token);
                break;
            case "revert":
                await OperationService.RevertAsync(Writer, context, "main", head, Timeout, Token);
                break;
            case "history edit":
                var steps = new HistoryEditStep[] { new(head, HistoryEditAction.Keep, null), new(_repository.Git("rev-parse", "HEAD^"), HistoryEditAction.Keep, null) };
                await HistoryEditService.EditAsync(Writer, _temp, context, new HistoryEdit("main", head, steps, EvenIfPublished: false), Timeout, Token);
                break;
            case "stash":
                await StashWriteService.ApplyAsync(Writer, context, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);
                break;
            case "abort":
                await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);
                break;
            case "skip":
                await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    public static MatrixTheoryData<string, bool> Writes { get; } = new(
        ["switch", "detach", "create", "reset", "fast-forward", "merge", "rebase", "cherry-pick", "revert", "history edit", "stash"],
        [true, false]);

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task SubmoduleThatAFileWouldReplace_RefusesTheWriteAndChangesNothing(string operation, bool isBelow)
    {
        var (nested, file) = isBelow ? ("folder/library", "folder") : ("library", "library");
        PrepareReplaced(nested, file);
        switch (operation)
        {
            case "merge" or "rebase":
                CommitMore();
                _repository.Git("commit", "--quiet", "--message", "More");
                break;
            case "revert" or "history edit":
                var tree = _repository.Git("rev-parse", "main^{tree}");
                _repository.Git("update-ref", "refs/heads/main", _repository.Git("commit-tree", tree, "-p", "file", "-m", "Nested again"));
                break;
            case "stash":
                var changed = _repository.Git("rev-parse", "file^{tree}");
                var index = _repository.Git("commit-tree", changed, "-p", "main", "-m", "index on main");
                _repository.Git("stash", "store", "--message", "On main", _repository.Git("commit-tree", changed, "-p", "main", "-p", index, "-m", "On main"));
                break;
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        var commit = _repository.Git("-C", nested, "rev-parse", "HEAD");

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync(operation, context));

        refused.Paths.ShouldBe([file]);
        Read($"{nested}/file.txt").ShouldBe(Mine);
        Read($"{nested}/new.txt").ShouldBe(Mine);
        _repository.Git("-C", nested, "rev-parse", "HEAD").ShouldBe(commit);
        State().ShouldBe(before);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task SwitchAsync_ReplacesASubmoduleThatHasNoFiles()
    {
        PrepareReplaced("library", "library");
        Directory.Move(_repository.FullPath("library"), _repository.FullPath(".git/moved"));
        Directory.CreateDirectory(_repository.FullPath("library"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "file", leftCommit: null, Token);

        Read("library").ShouldBe("a\n");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task AbortAsync_IsRefusedWhenItWouldReplaceASubmodule()
    {
        PrepareReplaced("library", "library");
        CommitOn("topic", "main", () => Record("a.txt", _repository.Git("hash-object", "-w", "library/file.txt")));
        var tree = _repository.Git("rev-parse", "topic^{tree}");
        var topic = _repository.Git("commit-tree", tree, "-p", "file", "-m", "Nested again");
        Directory.Move(_repository.FullPath("library"), _repository.FullPath(".git/moved"));
        _repository.Git("switch", "--quiet", "file");
        _repository.WriteFile("a.txt", "file\n").Commit("Conflict");
        _repository.TryGit("merge", "--quiet", topic).ExitCode.ShouldBe(1);
        Directory.Delete(_repository.FullPath("library"));
        Directory.Move(_repository.FullPath(".git/moved"), _repository.FullPath("library"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync("abort", context));

        refused.Paths.ShouldBe(["library"]);
        Read("library/file.txt").ShouldBe(Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.Merge);
    }

    public static MatrixTheoryData<string, string> Moves { get; } = new(
        ["switch", "detach", "create", "reset", "abort merge", "abort cherry-pick", "skip cherry-pick"],
        ["change", "ignored file", "commit"]);

    [Theory]
    [MemberData(nameof(Moves))]
    public async Task SubmoduleRecurse_IsNotFollowed(string operation, string work)
    {
        using var library = TestRepository.Create();
        var first = library.WriteFile("file.txt", "1\n").Commit("First");
        var second = library.WriteFile("later.txt", "2\n").Commit("Second");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "library");
        _repository.Git("-C", "library", "checkout", "--quiet", first);
        _repository.Commit("Library");
        CommitOn("file", "main", () =>
        {
            _repository.Git("update-index", "--cacheinfo", $"160000,{second},library");
            Record("a.txt", _repository.Git("hash-object", "-w", "library/file.txt"));
        });
        var step = operation.Split(' ');
        if (step is [_, var stopped])
        {
            _repository.WriteFile("a.txt", "main\n").Commit("Conflict");
            _repository.TryGit(stopped, "file").ExitCode.ShouldBe(1);
        }

        _repository.Git("config", "submodule.recurse", "true");
        var path = work == "ignored file" ? "library/later.txt" : "library/file.txt";
        _repository.WriteFile(".git/modules/library/info/exclude", "later.txt\n").WriteFile(path, Mine);
        if (work == "commit")
        {
            _repository.Git("-C", "library", "-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "commit", "--quiet", "--all", "--message", "Mine");
        }

        var commit = _repository.Git("-C", "library", "rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync(step[0], context);

        Read(path).ShouldBe(Mine);
        _repository.Git("-C", "library", "rev-parse", "HEAD").ShouldBe(commit);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        if (step.Length == 1)
        {
            _repository.Git("rev-parse", "HEAD").ShouldBe(_repository.Git("rev-parse", "file"));
            _repository.Git("ls-files", "--stage", "library").ShouldStartWith($"160000 {second}");
        }
    }
}
