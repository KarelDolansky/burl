using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class RevisionServiceTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private RepositoryContext _opened = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _opened = await Infrastructure.Repositories.OpenAsync(_repository.Path);

    public async ValueTask DisposeAsync()
    {
        await _opened.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task HeadFollowsEveryCommitSwitchAndPack()
    {
        (await ResolveAsync("HEAD")).ShouldBeNull();

        var first = _repository.WriteFile("a.txt", "one\n").Commit("First");
        (await ResolveAsync("HEAD")).ShouldBe(first);

        var second = _repository.WriteFile("a.txt", "two\n").Commit("Second");
        (await ResolveAsync("HEAD")).ShouldBe(second);

        _repository.Git("branch", "older", first);
        _repository.Git("pack-refs", "--all", "--prune");
        _repository.Git("switch", "--quiet", "older");
        (await ResolveAsync("HEAD")).ShouldBe(first);

        _repository.Git("switch", "--quiet", "--detach", second);
        _repository.Git("gc", "--quiet", "--prune=now");
        (await ResolveAsync("HEAD")).ShouldBe(second);
    }

    [Fact]
    public async Task FullNamesAndIdsNameTheirCommit()
    {
        var commit = _repository.WriteFile("a.txt", "one\n").Commit("First");
        _repository.Git("tag", "--annotate", "v1", "--message", "Version 1");
        var blob = _repository.Git("rev-parse", "HEAD:a.txt").Trim();
        var tag = _repository.Git("rev-parse", "refs/tags/v1").Trim();

        (await ResolveAsync("refs/heads/main")).ShouldBe(commit);
        (await ResolveAsync("refs/tags/v1")).ShouldBe(commit);
        (await ResolveAsync(commit)).ShouldBe(commit);
        (await ResolveAsync(tag)).ShouldBe(commit);
        (await ResolveAsync(blob)).ShouldBeNull();
        (await ResolveAsync(new string('0', 39) + "1")).ShouldBeNull();
        (await ResolveAsync("refs/heads/missing")).ShouldBeNull();
        (await ResolveAsync("refs/tags/v1:a.txt")).ShouldBeNull();
    }

    [Fact]
    public async Task OtherExpressionsUseTheConfigOfToday()
    {
        var first = _repository.WriteFile("a.txt", "one\n").Commit("First");
        var second = _repository.WriteFile("a.txt", "two\n").Commit("Second");
        _repository.Git("branch", "older", first);
        _repository.Git("branch", "newer", second);

        (await ResolveAsync("HEAD~1")).ShouldBe(first);
        (await ResolveAsync(first[..10])).ShouldBe(first);
        _repository.Git("branch", "--quiet", "--set-upstream-to=older");
        (await ResolveAsync("main@{upstream}")).ShouldBe(first);
        _repository.Git("branch", "--quiet", "--set-upstream-to=newer");
        (await ResolveAsync("main@{upstream}")).ShouldBe(second);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("--all")]
    [InlineData("HEAD\nHEAD")]
    [InlineData("missing")]
    public async Task WhatIsNoRevisionNamesNothing(string revision) => (await ResolveAsync(revision)).ShouldBeNull();

    [Fact]
    public async Task ADamagedCommitIsNone()
    {
        var commit = _repository.WriteFile("a.txt", "one\n").Commit("First");
        _repository.DamageObject(commit, ObjectDamage.Empty);

        (await ResolveAsync("HEAD")).ShouldBeNull();
        (await ResolveAsync(commit)).ShouldBeNull();
    }

    [Fact]
    public async Task GitThatFailsIsNoAnswer()
    {
        _repository.WriteFile("a.txt", "one\n").Commit("First");
        File.Move(Path.Combine(_repository.GitDirectory, "HEAD"), Path.Combine(_repository.GitDirectory, "gone"));

        await Should.ThrowAsync<GitCommandFailedException>(() => ResolveAsync("HEAD"));
    }

    private Task<string?> ResolveAsync(string revision) => RevisionService.ResolveCommitAsync(_opened, revision, Token);
}
