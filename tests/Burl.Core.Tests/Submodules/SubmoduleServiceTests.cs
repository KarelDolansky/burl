using Burl.Core.Submodules;
using Burl.Testing;

namespace Burl.Core.Tests.Submodules;

public sealed class SubmoduleServiceTests : IDisposable
{
    private readonly TestRepository _library = TestRepository.Create();
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose()
    {
        _repository.Dispose();
        _library.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsSubmodulesWithTheirStateAndDescription()
    {
        _library.WriteFile("lib.txt", "1\n");
        var recorded = _library.Commit("Library");
        _library.Git("tag", "v1.0");
        _repository.WriteFile("app.txt", "app\n");
        _repository.Commit("App");
        AddSubmodule("libs/my library");
        AddSubmodule("libs/pinned");
        AddSubmodule("vendor/unused");
        _repository.Commit("Add submodules");
        GitCli.Expect(Path.Combine(_repository.Path, "libs", "my library"), null, "commit", "--quiet", "--allow-empty", "--message", "Inside");
        var inside = GitCli.Expect(Path.Combine(_repository.Path, "libs", "my library"), null, "rev-parse", "HEAD");
        _repository.Git("submodule", "deinit", "--quiet", "--force", "vendor/unused");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var submodules = await SubmoduleService.ListAsync(context, Token);

        submodules.ShouldBe(
        [
            new Submodule("libs/my library", inside, SubmoduleCheckoutState.CommitChanged, "v1.0-1-g" + inside[..7]),
            new Submodule("libs/pinned", recorded, SubmoduleCheckoutState.UpToDate, "v1.0"),
            new Submodule("vendor/unused", recorded, SubmoduleCheckoutState.NotInitialized, null),
        ]);
    }

    [Fact]
    public async Task ReadsPathsAndDescriptionsWithParentheses()
    {
        _library.WriteFile("lib.txt", "1\n");
        var recorded = _library.Commit("Library");
        _library.Git("tag", "v1(beta)");
        AddSubmodule("libs/new (2)");
        AddSubmodule("libs/old (1)");
        _repository.Commit("Add submodules");
        _repository.Git("submodule", "deinit", "--quiet", "--force", "libs/old (1)");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var submodules = await SubmoduleService.ListAsync(context, Token);

        submodules.ShouldBe(
        [
            new Submodule("libs/new (2)", recorded, SubmoduleCheckoutState.UpToDate, "v1(beta)"),
            new Submodule("libs/old (1)", recorded, SubmoduleCheckoutState.NotInitialized, null),
        ]);
    }

    [Fact]
    public async Task ARepositoryAddedWithoutGitmodulesDoesNotHideTheSubmodules()
    {
        _library.WriteFile("lib.txt", "1\n");
        var recorded = _library.Commit("Library");
        _library.Git("tag", "v1.0");
        AddSubmodule("libs/[good]");
        GitCli.Expect(_repository.Path, null, "clone", "--quiet", _library.Path, "embedded copy");
        _repository.Git("-c", "advice.addEmbeddedRepo=false", "add", "embedded copy");
        _repository.Commit("Add both");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var submodules = await SubmoduleService.ListAsync(context, Token);

        submodules.Count.ShouldBe(2);
        submodules[0].ShouldBe(new Submodule("embedded copy", recorded, SubmoduleCheckoutState.Unreadable, null, submodules[0].Problem));
        submodules[0].Problem.ShouldNotBeNull().ShouldContain(".gitmodules");
        submodules[1].ShouldBe(new Submodule("libs/[good]", recorded, SubmoduleCheckoutState.UpToDate, "v1.0"));
    }

    [Fact]
    public async Task SubmodulesAreListedWhileGitmodulesHasConflicts()
    {
        _library.WriteFile("lib.txt", "1\n");
        var recorded = _library.Commit("Library");
        AddSubmodule("libs/one");
        AddSubmodule("libs/two");
        _repository.Commit("Add submodules");
        _repository.WriteFile(".gitmodules", "<<<<<<< HEAD\n[submodule \"libs/one\"]\n=======\n>>>>>>> topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var submodules = await SubmoduleService.ListAsync(context, Token);

        submodules.Select(submodule => (submodule.Path, submodule.Commit, submodule.State)).ShouldBe(
        [
            ("libs/one", recorded, SubmoduleCheckoutState.Unreadable),
            ("libs/two", recorded, SubmoduleCheckoutState.Unreadable),
        ]);
    }

    [Fact]
    public async Task ARepositoryWithoutSubmodulesHasNone()
    {
        _repository.WriteFile("app.txt", "app\n");
        _repository.Commit("App");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await SubmoduleService.ListAsync(context, Token)).ShouldBeEmpty();
    }

    private void AddSubmodule(string path) =>
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", _library.Path, path);
}
