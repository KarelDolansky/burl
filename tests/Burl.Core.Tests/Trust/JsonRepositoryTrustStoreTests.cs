using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Trust;

public sealed class JsonRepositoryTrustStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-trust-");

    public void Dispose() => _directory.Delete(recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string StoreFile => Path.Combine(_directory.FullName, "settings", "trusted-repositories.json");

    [Fact]
    public async Task TrustAsync_PersistsAcrossInstances()
    {
        var repository = Path.Combine(_directory.FullName, "repo");
        using (var store = CreateStore())
        {
            await store.TrustAsync(repository, Token);
        }

        using var reopened = CreateStore();

        (await reopened.IsTrustedAsync(repository, Token)).ShouldBeTrue();
        (await reopened.ListAsync(Token)).ShouldBe([repository]);
    }

    [Fact]
    public async Task RevokeAsync_RemovesTheRepository()
    {
        var repository = Path.Combine(_directory.FullName, "repo");
        using var store = CreateStore();
        await store.TrustAsync(repository, Token);

        await store.RevokeAsync(repository, Token);

        (await store.IsTrustedAsync(repository, Token)).ShouldBeFalse();
        using var reopened = CreateStore();
        (await reopened.ListAsync(Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task TrustAsync_ThatCannotBeSavedTrustsNothing()
    {
        var repository = Path.Combine(_directory.FullName, "repo");
        using var store = CreateStore();
        Directory.CreateDirectory(StoreFile + ".tmp");

        await Should.ThrowAsync<UnauthorizedAccessException>(() => store.TrustAsync(repository, Token));

        (await store.IsTrustedAsync(repository, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task IsTrustedAsync_ComparesNormalisedPaths()
    {
        var repository = Path.Combine(_directory.FullName, "repo");
        using var store = CreateStore();
        await store.TrustAsync(repository + Path.DirectorySeparatorChar, Token);

        (await store.IsTrustedAsync(Path.Combine(_directory.FullName, "other", "..", "repo"), Token)).ShouldBeTrue();
        (await store.IsTrustedAsync(Path.Combine(_directory.FullName, "repo2"), Token)).ShouldBeFalse();
        (await store.IsTrustedAsync(_directory.FullName, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task IsTrustedAsync_FollowsTheFileSystemCaseRules()
    {
        var repository = Path.Combine(_directory.FullName, "Repo");
        using var store = CreateStore();
        await store.TrustAsync(repository, Token);

        (await store.IsTrustedAsync(Path.Combine(_directory.FullName, "repo"), Token)).ShouldBe(OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task IsTrustedAsync_WithoutAFileTrustsNothing()
    {
        using var store = CreateStore();

        (await store.IsTrustedAsync(_directory.FullName, Token)).ShouldBeFalse();
        File.Exists(StoreFile).ShouldBeFalse();
    }

    private JsonRepositoryTrustStore CreateStore() => new(Options.Create(new TrustStoreOptions { FilePath = StoreFile }));
}
