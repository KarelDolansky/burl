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
