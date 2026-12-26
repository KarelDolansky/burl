using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

public sealed class StateFilesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public StateFilesTests()
    {
        _repository.WriteFile("a.txt", "base\n").Commit("Base");
        _repository.Git("switch", "-c", "side");
        _repository.WriteFile("a.txt", "side\n").Commit("Side");
        _repository.Git("switch", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
    }

    public void Dispose() => _repository.Dispose();

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private static async Task<IReadOnlyList<string>> ChangedAsync(RepositoryContext context, Action command)
    {
        var files = StateFiles.Before(context);
        command();
        var changed = files.Changed();
        await files.FlushChangedAsync();
        return [.. changed.Select(file => Path.GetRelativePath(context.CommonDirectory, file).Replace('\\', '/'))];
    }

    private static void ShouldHave(IReadOnlyList<string> changed, params string[] expected) =>
        expected.Except(changed).ShouldBeEmpty($"Changed: {string.Join(", ", changed)}");

    [Fact]
    public async Task Changed_IsWhatNoSettingLetsGitWaitFor()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        await using var context = await OpenAsync();

        (await ChangedAsync(context, () => { })).ShouldBeEmpty();
        var changed = await ChangedAsync(context, () => _repository.Git("switch", "side"));

        ShouldHave(changed, "HEAD", "logs/HEAD");
        changed.ShouldNotContain("config");
    }

    [Fact]
    public async Task Changed_HasTheReflogsOfTheBranchAndOfTheStashes()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        await using var context = await OpenAsync();

        ShouldHave(await ChangedAsync(context, () => _repository.WriteFile("b.txt", "b\n").Commit("Next")), "logs/HEAD", "logs/refs/heads/main", "refs/heads/main");
        _repository.WriteFile("b.txt", "mine\n");
        ShouldHave(await ChangedAsync(context, () => _repository.Git("stash")), "logs/refs/stash", "refs/stash");
    }

    [Fact]
    public async Task Changed_HasTheStateOfAnOperation()
    {
        await using var context = await OpenAsync();

        ShouldHave(await ChangedAsync(context, () => _repository.TryGit("merge", "side").ExitCode.ShouldBe(1)), "MERGE_HEAD", "MERGE_MSG");
        (await ChangedAsync(context, () => _repository.Git("merge", "--abort"))).ShouldNotContain("MERGE_HEAD");
        ShouldHave(await ChangedAsync(context, () => _repository.TryGit("rebase", "side").ExitCode.ShouldBe(1)), "rebase-merge/git-rebase-todo", "rebase-merge/head-name", "rebase-merge/orig-head");
    }

    [Fact]
    public async Task Changed_OfALinkedWorktree_IsInBothDirectories()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        var linked = Path.Combine(_repository.GitDirectory, "linked");
        _repository.Git("worktree", "add", linked, "side");
        await using var context = await Infrastructure.Repositories.OpenAsync(linked);

        ShouldHave(await ChangedAsync(context, () => GitCli.Expect(linked, null, ["commit", "--allow-empty", "--message", "Linked"])), "worktrees/linked/logs/HEAD", "logs/refs/heads/side", "refs/heads/side");
    }
}
