using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>The trees of a commit or stash over many directories are in the repository before git makes it.</summary>
public sealed class TreesAheadTests : IDisposable
{
    private static readonly TimeSpan HookTimeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();

    public TreesAheadTests()
    {
        Assert.SkipUnless(DiskFlush.CanFlushAsAWhole(_repository.Path), "The file system cannot be flushed as a whole.");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommitOverManyDirectories_FindsItsTrees(bool isFirst)
    {
        if (!isFirst)
        {
            _repository.WriteFile("a.txt", "a\n").Commit("First");
        }

        var seen = await CommitAsync(DiskFlush.ManyFiles);

        seen.Commands.ShouldContain("write-tree");
        TreesOf("HEAD").ShouldBeSubsetOf(seen.Objects);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task ACommitOverFewDirectories_IsLeftToGit() =>
        (await CommitAsync(DiskFlush.ManyFiles / 3)).Commands.ShouldNotContain("write-tree");

    [Fact]
    public async Task AFailure_LeavesTheTreesToTheCommit()
    {
        (await CommitAsync(DiskFlush.ManyFiles, failing: "write-tree")).Commands.ShouldContain("write-tree");

        _repository.Git("log", "--format=%s").ShouldBe("Many");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task AStashOverManyDirectories_FindsItsTrees()
    {
        await CommitAsync(DiskFlush.ManyFiles);
        Write(DiskFlush.ManyFiles, "mine");
        _repository.WriteFile("new.txt", "new\n");

        var seen = await StashAsync();

        seen.Commands.ShouldContain("stash create");
        TreesOf("stash@{0}").ShouldBeSubsetOf(seen.Objects);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list").Split('\n').Length.ShouldBe(1);
        _repository.Git("stash", "pop", "--quiet");
        _repository.Git("status", "--porcelain").Split('\n').Length.ShouldBe(DiskFlush.ManyFiles + 1);
    }

    [Fact]
    public async Task AStashWithARequiredFilter_ReadsTheFilesOnlyOnce()
    {
        _repository.WriteFile(".gitattributes", "d0/** filter=see\n");
        _repository.Git("config", "filter.see.clean", "echo x >> .git/seen; cat");
        _repository.Git("config", "filter.see.smudge", "cat");
        _repository.Git("config", "filter.see.required", "true");
        await CommitAsync(DiskFlush.ManyFiles);
        Write(DiskFlush.ManyFiles, "mine");
        File.Delete(_repository.FullPath(".git/seen"));

        (await StashAsync()).Commands.ShouldNotContain("stash create");

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    private IEnumerable<string> TreesOf(string revision) =>
        _repository.Git("ls-tree", "-r", "-t", "-d", revision).Split('\n').Select(line => line.Split([' ', '\t'])[2]).Append(_repository.Git("rev-parse", revision + "^{tree}"));

    private void Write(int directories, string content)
    {
        foreach (var directory in Enumerable.Range(0, directories))
        {
            _repository.WriteFile($"d{directory}/f.txt", $"{content} {directory}\n");
        }
    }

    private async Task<(IReadOnlyList<string> Commands, IReadOnlyList<string> Objects)> CommitAsync(int directories, string? failing = null)
    {
        Write(directories, "first");
        _repository.Git("add", "--all");
        return await ObserveAsync("write-tree", failing, (writer, context) => CommitService.CommitAsync(writer, context, "main", seen: null, "Many", amends: null, HookTimeout, Token));
    }

    private Task<(IReadOnlyList<string> Commands, IReadOnlyList<string> Objects)> StashAsync() =>
        ObserveAsync("stash create", failing: null, (writer, context) => StashWriteService.PushAsync(writer, context, "mine", includeUntracked: true, evenIfFiltered: false, Token));

    /// <returns>The commands of the write, and the objects that were there after <paramref name="ahead"/>.</returns>
    private async Task<(IReadOnlyList<string> Commands, IReadOnlyList<string> Objects)> ObserveAsync(string ahead, string? failing, Func<RepositoryWriter, Core.Repositories.RepositoryContext, Task> write)
    {
        List<string> commands = [];
        string[] objects = [];
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                var command = string.Join(' ', request.Arguments);
                commands.Add(command);
                if (command == ahead)
                {
                    objects = _repository.Git("cat-file", "--batch-all-objects", "--batch-check=%(objectname)").Split('\n');
                }

                if (command == failing)
                {
                    throw new GitCommandFailedException(command, 128, "fatal: out of memory");
                }
            },
        };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await write(Writers.CreateTrusting(runner: runner), context);
        return (commands, objects);
    }
}
