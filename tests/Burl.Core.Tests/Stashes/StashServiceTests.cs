using Burl.Core.Stashes;
using Burl.Testing;

namespace Burl.Core.Tests.Stashes;

public sealed class StashServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsStashesNewestFirstWithTheirUntrackedPart()
    {
        _repository.WriteFile("app.txt", "one\n");
        var head = _repository.Commit("Add app");
        _repository.WriteFile("app.txt", "two\n").WriteFile("notes/new file.txt", "new\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked", "--message", "Try a new layout");
        _repository.WriteFile("app.txt", "three\n");
        _repository.Git("stash", "push", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var stashes = await StashService.ListAsync(context, Token);

        stashes.Select(stash => (stash.Name, stash.Message, stash.BaseCommit)).ShouldBe(
        [
            ("stash@{0}", "WIP on main: " + head[..7] + " Add app", head),
            ("stash@{1}", "On main: Try a new layout", head),
        ]);
        stashes[0].Commit.Id.ShouldBe(_repository.Git("rev-parse", "stash@{0}"));
        stashes[0].Commit.Parents.Count.ShouldBe(2);
        stashes[0].UntrackedCommit.ShouldBeNull();
        stashes[1].UntrackedCommit.ShouldBe(_repository.Git("rev-parse", "stash@{1}^3"));
        _repository.Git("ls-tree", "-r", "--name-only", stashes[1].UntrackedCommit!).ShouldBe("notes/new file.txt");
    }

    [Fact]
    public async Task ARepositoryWithoutStashesHasNone()
    {
        _repository.WriteFile("app.txt", "one\n");
        _repository.Commit("Add app");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashService.ListAsync(context, Token)).ShouldBeEmpty();
    }
}
