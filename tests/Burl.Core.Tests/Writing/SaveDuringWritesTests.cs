using System.Text;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Writing;

/// <summary>
/// Saves of an edited file while something else writes files of the same working tree. git looks for local changes only
/// before it starts, so a file saved after that would be overwritten without a word.
/// </summary>
public sealed class SaveDuringWritesTests : IAsyncLifetime
{
    private const string Edited = "main\nedited\n";

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();
    private readonly SessionTempDirectory _temp = new();
    private RepositoryContext _context = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The branch <c>topic</c> changes <c>a.txt</c>, a file with a filter, and <c>z.txt</c>, which git writes in this order.</summary>
    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile(".gitattributes", "*.dat filter=slow\n");
        _repository.WriteFile("a.txt", "main\n");
        _repository.WriteFile("z.txt", "main\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.WriteFile("slow.dat", "content\n");
        _repository.WriteFile("z.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        SlowFilter.Define(_repository, "sleep 1");
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    public async ValueTask DisposeAsync()
    {
        await _context.DisposeAsync();
        _temp.Dispose();
        _repository.Dispose();
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("z.txt")]
    public async Task ASwitchThatRunsIsWaitedFor(string path)
    {
        var write = BranchService.SwitchAsync(_writer, _context, "topic", leftCommit: null, Token);
        await SlowFilter.StartedAsync(_repository, Token);
        var save = SaveAsync(path);

        await Should.ThrowAsync<FileChangedOnDiskException>(() => save);
        write.IsCompleted.ShouldBeTrue();
        await write;
        Read(path).ShouldBe("topic\n");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task APullThatChangesFilesIsWaitedFor()
    {
        _repository.Git("config", "branch.main.remote", ".");
        _repository.Git("config", "branch.main.merge", "refs/heads/topic");

        var pull = RemoteService.PullAsync(_writer, _context, "main", PullMode.Merge, progress: null, Timeout, Token);
        await SlowFilter.StartedAsync(_repository, Token);
        var save = SaveAsync("z.txt");

        await Should.ThrowAsync<FileChangedOnDiskException>(() => save);
        await pull;
        Read("z.txt").ShouldBe("topic\n");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task ACommitWhoseHookPutsChangesAsideIsWaitedFor()
    {
        _repository.WriteHook("pre-commit", "#!/bin/sh\ncp z.txt .git/kept; echo hook > z.txt; echo started > .git/filter-started; sleep 1; cp .git/kept z.txt\n");
        _repository.Git("config", "user.name", "Test");
        _repository.Git("config", "user.email", "test@example.com");
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");

        var commit = CommitService.CommitAsync(_writer, _context, "main", seen: null, "Staged", amends: null, Timeout, Token);
        await SlowFilter.StartedAsync(_repository, Token);
        await SaveAsync("z.txt");
        await commit;

        Read("z.txt").ShouldBe(Edited);
        _repository.Git("status", "--porcelain").ShouldBe(" M z.txt");
    }

    [Fact]
    public async Task APushIsNotWaitedFor()
    {
        var remote = Directory.CreateTempSubdirectory("burl-remote-");
        try
        {
            GitCli.Expect(remote.FullName, null, "init", "--quiet", "--bare");
            _repository.Git("remote", "add", "origin", remote.FullName);
            _repository.WriteHook("pre-push", "#!/bin/sh\necho started > .git/filter-started; while [ ! -f .git/saved ]; do sleep 0.1; done; exit 0\n");

            var push = RemoteService.PushAsync(_writer, _context, "main", "origin", commit: null, forceWithLease: false, progress: null, Timeout, Token);
            await SlowFilter.StartedAsync(_repository, Token);
            try
            {
                await SaveAsync("z.txt").WaitAsync(TimeSpan.FromSeconds(30), Token);
                push.IsCompleted.ShouldBeFalse();
            }
            finally
            {
                await File.WriteAllTextAsync(Path.Combine(_repository.GitDirectory, "saved"), "", CancellationToken.None);
                await push;
            }

            Read("z.txt").ShouldBe(Edited);
        }
        finally
        {
            TestDirectory.Delete(remote.FullName);
        }
    }

    [Fact]
    public async Task AnotherGitProcessThatHoldsTheIndexIsWaitedFor()
    {
        await File.WriteAllTextAsync(IndexLock, "", Token);

        var save = SaveAsync("z.txt", Writers.CreateTrusting(IndexLockWait(TimeSpan.FromMinutes(1))));
        await Task.Delay(300, Token);
        save.IsCompleted.ShouldBeFalse();
        Read("z.txt").ShouldBe("main\n");
        File.Delete(IndexLock);
        await save;

        Read("z.txt").ShouldBe(Edited);
    }

    [Fact]
    public async Task ASaveIsRefusedWhileAnotherGitProcessKeepsTheIndex()
    {
        await File.WriteAllTextAsync(IndexLock, "", Token);
        var writer = Writers.CreateTrusting(IndexLockWait(TimeSpan.FromMilliseconds(50)));

        var locked = await Should.ThrowAsync<RepositoryLockedException>(() => SaveAsync("z.txt", writer));

        locked.Message.ShouldContain(IndexLock);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();

        File.Delete(IndexLock);
        await SaveAsync("z.txt", writer);
        Read("z.txt").ShouldBe(Edited);
    }

    [Theory]
    [InlineData("other\n")]
    [InlineData(null)]
    public async Task AFileThatAnotherProgramChangesDuringTheSaveIsNotReplaced(string? changed)
    {
        const string mixed = "one\r\ntwo\n";
        _repository.WriteFile("mixed.txt", mixed);
        var file = _repository.FullPath("mixed.txt");
        var runner = Substitute.For<IGitRunner>();
        runner.RunAsync(Arg.Any<GitRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            File.Delete(file);
            if (changed is not null)
            {
                File.WriteAllText(file, changed);
            }

            return _context.Runner.RunAsync(call.Arg<GitRequest>(), call.Arg<CancellationToken>());
        });
        var request = new FileSaveRequest("one\n2\n", "utf-8", false, ContentHash.Of(Encoding.UTF8.GetBytes(mixed)));

        var refused = await Should.ThrowAsync<FileChangedOnDiskException>(() =>
            WorkingTreeFileWriter.SaveAsync(_writer, _temp, _context with { Runner = runner }, "mixed.txt", request, Token));

        refused.CurrentHash.ShouldBe(changed is null ? null : ContentHash.Of(Encoding.UTF8.GetBytes(changed)));
        _repository.Git("status", "--porcelain").ShouldBe(changed is null ? "" : "?? mixed.txt");
    }

    private string IndexLock => Path.Combine(_repository.GitDirectory, "index.lock");

    private static GitOptions IndexLockWait(TimeSpan limit) => new() { IndexLockWait = limit };

    private Task<FileSaveResult> SaveAsync(string path, RepositoryWriter? writer = null) =>
        WorkingTreeFileWriter.SaveAsync(
            writer ?? _writer,
            _temp,
            _context,
            path,
            new FileSaveRequest(Edited, "utf-8", false, ContentHash.Of("main\n"u8.ToArray())),
            Token);

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));
}
