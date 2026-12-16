using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class FileListServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListTrackedAsync_ListsEveryTrackedPathOnceInIndexOrder()
    {
        _repository.WriteFile("b.txt", "b\n").WriteFile("dir/a b.txt", "a\n").WriteFile("dir/ž.txt", "z\n").WriteFile("a.txt", "base\n");
        _repository.Commit("Initial");
        _repository.WriteFile("untracked.txt", "u\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var paths = await FileListService.ListTrackedAsync(context, Token).ToListAsync(Token);

        paths.ShouldBe(_repository.Git("ls-files", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries));
        paths.ShouldBe(["a.txt", "b.txt", "dir/a b.txt", "dir/ž.txt"]);
    }

    [Fact]
    public async Task ListTrackedAsync_ListsAConflictedPathOnce()
    {
        _repository.WriteFile("a.txt", "base\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        _repository.TryGit("merge", "--quiet", "topic").ExitCode.ShouldNotBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var paths = await FileListService.ListTrackedAsync(context, Token).ToListAsync(Token);

        _repository.Git("ls-files", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(3);
        paths.ShouldBe(["a.txt"]);
    }

    [Fact]
    public async Task ListTrackedAsync_LargeIndexArrivesWhole()
    {
        for (var i = 0; i < 3000; i++)
        {
            _repository.WriteFile($"dir{i % 30}/a-file-with-a-long-name-{i:D5}.txt", "x\n");
        }

        _repository.Commit("Many files");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var paths = await FileListService.ListTrackedAsync(context, Token).ToListAsync(Token);

        paths.Count.ShouldBe(3000);
        paths.Distinct().Count().ShouldBe(3000);
    }

    [Fact]
    public async Task ListTrackedAsync_StoppingEarlyEndsGit()
    {
        // More output than the pipe, the read buffer and the channel hold together, so git is still writing.
        var directory = new string('d', 100);
        for (var i = 0; i < 6000; i++)
        {
            _repository.WriteFile($"{directory}/f{i:D5}.txt", "x\n");
        }

        _repository.Commit("Many files");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var first = await FileListService.ListTrackedAsync(context, Token).Take(2).ToListAsync(Token);

        first.ShouldBe([$"{directory}/f00000.txt", $"{directory}/f00001.txt"]);
        Infrastructure.GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListUntrackedAsync_ListsTheDirectoryRecursivelyWithoutIgnoredFiles()
    {
        _repository.WriteFile(".gitignore", "*.log\n").WriteFile("tracked.txt", "t\n");
        _repository.Commit("Initial");
        _repository.WriteFile("new/a.txt", "a\n").WriteFile("new/deep/b.txt", "b\n").WriteFile("new/debug.log", "l\n").WriteFile("other/c.txt", "c\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var paths = await FileListService.ListUntrackedAsync(context, "new/", Token);

        paths.ShouldBe(["new/a.txt", "new/deep/b.txt"]);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData(".git")]
    [InlineData("/tmp")]
    public async Task ListUntrackedAsync_RejectsDirectoriesOutsideTheWorkingTree(string directory)
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => FileListService.ListUntrackedAsync(context, directory, Token));
    }
}
