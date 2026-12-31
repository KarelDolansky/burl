using Burl.Core.Repositories;
using Burl.Core.Trust;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Repositories;

public sealed class RepositoryRegistryTests : IAsyncDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly IRepositoryTrustStore _store = Substitute.For<IRepositoryTrustStore>();
    private readonly RepositoryRegistry _registry;

    public RepositoryRegistryTests()
    {
        _registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        _repository.WriteFile("dir/a.txt", "a\n");
        _repository.Commit("Initial");
    }

    public async ValueTask DisposeAsync()
    {
        await _registry.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task OpenAsync_SameRepositoryFromAnotherPathKeepsTheId()
    {
        var first = await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);
        var second = await _registry.OpenAsync(_repository.FullPath("dir"), TestContext.Current.CancellationToken);

        second.Id.ShouldBe(first.Id);
        second.Context.ShouldBeSameAs(first.Context);
        first.Id.ShouldMatch("^[0-9a-f]{16}$");
    }

    [Fact]
    public async Task MoveBefore_PutsARepositoryInFrontOfTheFirstOneThatIsOpen()
    {
        using var second = TestRepository.Create();
        using var third = TestRepository.Create();
        var ids = new List<string>();
        foreach (var path in new[] { _repository.Path, second.Path, third.Path })
        {
            ids.Add((await _registry.OpenAsync(path, TestContext.Current.CancellationToken)).Id);
        }

        _registry.MoveBefore(ids[2], ["closed", ids[2], ids[1], ids[0]]);
        _registry.List().Select(repository => repository.Id).ShouldBe([ids[0], ids[2], ids[1]]);

        _registry.MoveBefore(ids[0], ["closed"]);
        _registry.MoveBefore("closed", [ids[0]]);
        _registry.List().Select(repository => repository.Id).ShouldBe([ids[0], ids[2], ids[1]]);
        foreach (var id in ids)
        {
            await _registry.CloseAsync(id);
        }
    }

    [Fact]
    public async Task Reorder_LeavesTheOthersWhereTheyAre()
    {
        using var second = TestRepository.Create();
        using var third = TestRepository.Create();
        var ids = new List<string>();
        foreach (var path in new[] { _repository.Path, second.Path, third.Path })
        {
            ids.Add((await _registry.OpenAsync(path, TestContext.Current.CancellationToken)).Id);
        }

        _registry.Reorder([ids[2], "closed", ids[0], ids[2]]);
        _registry.List().Select(repository => repository.Id).ShouldBe([ids[2], ids[1], ids[0]]);

        _registry.Reorder([ids[1], ids[0], ids[2]]);
        _registry.List().Select(repository => repository.Id).ShouldBe([ids[1], ids[0], ids[2]]);

        _registry.Reorder([]);
        _registry.List().Select(repository => repository.Id).ShouldBe([ids[1], ids[0], ids[2]]);
        foreach (var id in ids)
        {
            await _registry.CloseAsync(id);
        }
    }

    [Fact]
    public async Task Get_UnknownIdThrows()
    {
        await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);

        Should.Throw<RepositoryNotFoundException>(() => _registry.Get("0000000000000000"));
    }

    [Fact]
    public async Task ReopenAsync_KeepsTheIdAndAppliesTheNewTrustDecision()
    {
        _repository.Git("config", "core.fsmonitor", "hook-command");
        var opened = await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);
        opened.Context.Trust.IsRestricted.ShouldBeTrue();

        _store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        var reopened = await _registry.ReopenAsync(opened.Id, TestContext.Current.CancellationToken);

        reopened.Trust.IsRestricted.ShouldBeFalse();
        _registry.Get(opened.Id).ShouldBeSameAs(reopened);
    }

    [Fact]
    public async Task ReopenAsync_ARepositoryClosedMeanwhileStaysClosed()
    {
        _repository.Git("config", "core.fsmonitor", "hook-command");
        var opened = await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);
        _store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await _registry.CloseAsync(opened.Id);
            return true;
        });

        await Should.ThrowAsync<RepositoryNotFoundException>(() => _registry.ReopenAsync(opened.Id, TestContext.Current.CancellationToken));

        _registry.List().ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCurrentAsync_AnUnchangedRepositoryKeepsItsContext()
    {
        var opened = await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);
        _repository.WriteFile("dir/a.txt", "b\n").Commit("Second");
        _repository.Git("switch", "--quiet", "-c", "topic");

        var current = await _registry.GetCurrentAsync(opened.Id, TestContext.Current.CancellationToken);

        current.ShouldBeSameAs(opened.Context);
    }

    [Fact]
    public async Task GetCurrentAsync_ARepositoryCreatedAgainIsReadUnderTheSameId()
    {
        var ct = TestContext.Current.CancellationToken;
        var opened = await _registry.OpenAsync(_repository.Path, ct);
        (await opened.Context.Objects.GetInfoAsync("HEAD:dir/a.txt", ct)).ShouldNotBeNull();

        _repository.Recreate();
        _repository.WriteFile("new.txt", "new\n").Commit("Again");
        var current = await _registry.GetCurrentAsync(opened.Id, ct);

        (await current.Objects.GetInfoAsync("HEAD:new.txt", ct)).ShouldNotBeNull();
        (await current.Objects.GetInfoAsync("HEAD:dir/a.txt", ct)).ShouldBeNull();
        _registry.Get(opened.Id).ShouldBeSameAs(current);
        (await _registry.OpenAsync(_repository.Path, ct)).ShouldBe(new OpenRepository(opened.Id, current));
    }

    [Fact]
    public async Task OpenAsync_ARepositoryCreatedAgainKeepsItsId()
    {
        var ct = TestContext.Current.CancellationToken;
        var opened = await _registry.OpenAsync(_repository.Path, ct);

        _repository.Recreate();
        _repository.Git("config", "core.fsmonitor", "hook-command");
        var again = await _registry.OpenAsync(_repository.Path, ct);

        again.Id.ShouldBe(opened.Id);
        again.Context.Trust.IsRestricted.ShouldBeTrue();
        _registry.List().ShouldHaveSingleItem().ShouldBe(again);
    }

    [Fact]
    public async Task GetCurrentAsync_NoticesAWorktreeCreatedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        using var parent = TestRepository.Create();
        var path = parent.FullPath("linked");
        _repository.Git("worktree", "add", "--quiet", "-b", "topic", path);
        var opened = await _registry.OpenAsync(path, ct);
        (await _registry.GetCurrentAsync(opened.Id, ct)).ShouldBeSameAs(opened.Context);

        _repository.Git("worktree", "remove", path);
        _repository.Git("worktree", "add", "--quiet", path, "topic");
        var current = await _registry.GetCurrentAsync(opened.Id, ct);

        current.ShouldNotBeSameAs(opened.Context);
        (await current.Objects.GetInfoAsync("HEAD:dir/a.txt", ct)).ShouldNotBeNull();
        await _registry.CloseAsync(opened.Id);
    }

    [Theory]
    [InlineData("include.path")]
    [InlineData("includeIf.onbranch:topic.path")]
    public async Task GetCurrentAsync_NoticesAProgramInAnIncludedFile(string key)
    {
        var ct = TestContext.Current.CancellationToken;
        _repository.Git("config", key, "../included");
        var opened = await _registry.OpenAsync(_repository.Path, ct);
        opened.Context.Trust.IsRestricted.ShouldBeFalse();

        _repository.WriteFile("included", "[core]\n\tfsmonitor = hook-command\n");
        _repository.Git("switch", "--quiet", "-c", "topic");
        var current = await _registry.GetCurrentAsync(opened.Id, ct);

        current.Trust.IsRestricted.ShouldBeTrue();
        (await _registry.GetCurrentAsync(opened.Id, ct)).ShouldBeSameAs(current);
    }

    [Fact]
    public async Task GetCurrentAsync_RequestsAtTheSameTimeOpenTheRepositoryOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var opened = await _registry.OpenAsync(_repository.Path, ct);
        var reopened = new List<OpenRepository>();
        _registry.Reopened += (_, e) => reopened.Add(e.Repository);
        _repository.Git("config", "core.fsmonitor", "hook-command");

        var contexts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => _registry.GetCurrentAsync(opened.Id, ct))));

        reopened.ShouldHaveSingleItem().Id.ShouldBe(opened.Id);
        contexts.ShouldAllBe(context => context == reopened[0].Context);
    }

    [Fact]
    public async Task GetCurrentAsync_AfterExpireLocal_OpensEveryRepositoryOnceMore()
    {
        var ct = TestContext.Current.CancellationToken;
        var opened = await _registry.OpenAsync(_repository.Path, ct);

        _registry.ExpireLocal();
        var current = await _registry.GetCurrentAsync(opened.Id, ct);

        current.ShouldNotBeSameAs(opened.Context);
        (await _registry.GetCurrentAsync(opened.Id, ct)).ShouldBeSameAs(current);
    }

    /// <summary>A write may still read with it, and must not stop half way.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatHasBegunCanStillReadAfterTheRepositoryIsOpenedAgainOrClosed(bool closes)
    {
        var ct = TestContext.Current.CancellationToken;
        var opened = await _registry.OpenAsync(_repository.Path, ct);
        (await opened.Context.Objects.ReadAsync("HEAD:dir/a.txt", ct)).ShouldNotBeNull();

        await (closes ? _registry.CloseAsync(opened.Id) : _registry.ReopenAsync(opened.Id, ct));

        Infrastructure.GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
        (await opened.Context.Objects.ReadAsync("HEAD:dir/a.txt", ct)).ShouldNotBeNull();
        (await opened.Context.Objects.GetInfoAsync("HEAD", ct)).ShouldNotBeNull();
        await opened.Context.RetireAsync();
        Infrastructure.GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCurrentAsync_ADeletedRepositoryIsNotReplacedByTheOneAroundIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var inner = _repository.FullPath("inner");
        _repository.Git("init", "--quiet", inner);
        var opened = await _registry.OpenAsync(inner, ct);

        TestDirectory.Delete(Path.Combine(inner, ".git"));

        await Should.ThrowAsync<NotARepositoryException>(() => _registry.GetCurrentAsync(opened.Id, ct));
        _registry.Get(opened.Id).ShouldBeSameAs(opened.Context);
    }

    [Fact]
    public async Task CloseAsync_ForgetsTheRepository()
    {
        var opened = await _registry.OpenAsync(_repository.Path, TestContext.Current.CancellationToken);

        await _registry.CloseAsync(opened.Id);

        Should.Throw<RepositoryNotFoundException>(() => _registry.Get(opened.Id));
    }

    [Fact]
    public async Task List_KeepsTheOpeningOrderAcrossReopenAndClose()
    {
        using var second = TestRepository.Create();
        using var third = TestRepository.Create();
        var ct = TestContext.Current.CancellationToken;
        var a = await _registry.OpenAsync(_repository.Path, ct);
        var b = await _registry.OpenAsync(second.Path, ct);
        var c = await _registry.OpenAsync(third.Path, ct);

        await _registry.ReopenAsync(a.Id, ct);
        await _registry.CloseAsync(b.Id);

        _registry.List().Select(repository => repository.Id).ShouldBe([a.Id, c.Id]);
    }
}
