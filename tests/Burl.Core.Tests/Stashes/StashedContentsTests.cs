using Burl.Core.Git;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Stashes;

/// <summary>What git stashes is in the repository before git starts, so that it sets the files back soon after it has read them.</summary>
public sealed class StashedContentsTests : IDisposable
{
    private const string Mine = "mine\n";
    private readonly TestRepository _repository = TestRepository.Create();

    public StashedContentsTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").WriteFile("dir/c.txt", "c\n").Commit("First");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentsOfChangedAndNewFiles_AreThereBeforeTheStash(bool onlyPaths)
    {
        _repository.WriteFile("a.txt", "a, " + Mine).WriteFile("dir/new file.txt", "new, " + Mine).DeleteFile("b.txt");

        var before = await StashAsync(["a.txt", "dir/new file.txt"], onlyPaths ? ["a.txt", "dir/"] : null);

        before.ShouldBe(["a.txt", "dir/new file.txt"]);
        _repository.Git("status", "--porcelain").ShouldBe(onlyPaths ? " D b.txt" : string.Empty);
        _repository.Git("show", "stash@{0}:a.txt").ShouldBe("a, mine");
        _repository.Git("show", "stash@{0}^3:dir/new file.txt").ShouldBe("new, mine");
    }

    [Fact]
    public async Task AFileOutsideOfTheChosenPaths_IsLeftAlone()
    {
        _repository.WriteFile("a.txt", "a, " + Mine).WriteFile("b.txt", "b, " + Mine);

        (await StashAsync(["a.txt", "b.txt"], ["a.txt"])).ShouldBe(["a.txt"]);

        _repository.Git("status", "--porcelain").ShouldBe(" M b.txt");
    }

    [Fact]
    public async Task AFileOfGitLfs_IsFilteredOnlyByTheStash()
    {
        _repository.WriteFile("a.txt", LfsFile.PointerTo("a")).WriteFile(".gitattributes", "a.txt filter=lfs\n").Commit("Filter");
        _repository.Git("config", "filter.lfs.clean", "cat");
        _repository.Git("config", "filter.lfs.smudge", "cat");
        _repository.Git("config", "filter.lfs.required", "true");
        _repository.WriteFile("a.txt", "a, " + Mine).WriteFile("b.txt", "b, " + Mine);

        (await StashAsync(["a.txt", "b.txt"])).ShouldBe(["b.txt"]);

        _repository.Git("show", "stash@{0}:a.txt").ShouldBe("a, mine");
    }

    [Theory]
    [InlineData("two\nlines.txt")]
    [InlineData("return\r")]
    [InlineData("\"quoted\"")]
    public async Task ANameThatGitWouldReadInAnotherWay_IsStillStashed(string name)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such names.");
        _repository.WriteFile(name, Mine).WriteFile("z.txt", "z, " + Mine);

        (await StashAsync(["z.txt"])).ShouldBe(["z.txt"]);

        File.Exists(_repository.FullPath(name)).ShouldBeFalse();
        _repository.Git("stash", "pop", "--quiet");
        (await File.ReadAllTextAsync(_repository.FullPath(name), Token)).ShouldBe(Mine);
    }

    [Fact]
    public async Task WhatALinkPointsTo_IsNotRead()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need a right of their own on Windows.");
        using var outside = TestRepository.Create();
        await File.WriteAllTextAsync(outside.FullPath("secret.txt"), "secret\n", Token);
        File.CreateSymbolicLink(_repository.FullPath("link"), outside.FullPath("secret.txt"));
        File.CreateSymbolicLink(_repository.FullPath("folder"), outside.Path);
        File.Delete(_repository.FullPath("a.txt"));
        File.CreateSymbolicLink(_repository.FullPath("a.txt"), outside.FullPath("secret.txt"));

        (await StashAsync(["link"])).ShouldBeEmpty();

        _repository.Git("show", "stash@{0}:a.txt").ShouldBe(outside.FullPath("secret.txt"));
        (await File.ReadAllTextAsync(outside.FullPath("secret.txt"), Token)).ShouldBe("secret\n");
    }

    [Fact]
    public async Task WhatIsInALinkedFolder_IsNotRead()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Links need a right of their own on Windows.");
        using var outside = TestRepository.Create();
        outside.WriteFile("c.txt", "secret\n");
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        Directory.CreateSymbolicLink(_repository.FullPath("dir"), outside.Path);

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<GitRefusedException>(() => StashWriteService.PushAsync(Writers.CreateTrusting(), context, "mine", includeUntracked: true, evenIfFiltered: false, Token));

        _repository.TryGit("cat-file", "-e", outside.Git("hash-object", "c.txt")).ExitCode.ShouldNotBe(0);
        (await File.ReadAllTextAsync(outside.FullPath("c.txt"), Token)).ShouldBe("secret\n");
    }

    [Fact]
    public async Task AFailure_LeavesTheContentsToTheStash()
    {
        _repository.WriteFile("a.txt", "a, " + Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writers.CreateTrusting(runner: new FailingRunner(Runners.Create())), context, "mine", includeUntracked: true, evenIfFiltered: false, Token)).ShouldBeTrue();

        _repository.Git("show", "stash@{0}:a.txt").ShouldBe("a, mine");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    /// <returns>The files whose content was in the repository right before the stash.</returns>
    private async Task<IReadOnlyList<string>> StashAsync(IReadOnlyList<string> files, IReadOnlyList<string>? paths = null)
    {
        var ids = files.ToDictionary(file => file, file => _repository.Git("hash-object", "--", file));
        List<string> before = [];
        var isStashed = false;
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                isStashed |= request.Subcommand == "stash";
                if (!isStashed)
                {
                    before = [.. files.Where(file => _repository.TryGit("cat-file", "-e", ids[file]).ExitCode == 0)];
                }
            },
        };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = Writers.CreateTrusting(runner: runner);

        (paths is null
            ? await StashWriteService.PushAsync(writer, context, "mine", includeUntracked: true, evenIfFiltered: false, Token)
            : await StashWriteService.PushPathsAsync(writer, context, "mine", paths, evenIfFiltered: false, Token)).ShouldBeTrue();
        return before;
    }

    private sealed class FailingRunner(IGitRunner inner) : IGitRunner
    {
        public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) => inner.RunAsync(request, cancellationToken);

        public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
            request.Subcommand == "hash-object"
                ? throw new GitCommandFailedException(request.ToString(), 128, "fatal: could not open 'a.txt' for reading")
                : inner.RunStreamingAsync(request, readOutput, cancellationToken);

        public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
            inner.RunInteractiveAsync(request, session, cancellationToken);
    }
}
