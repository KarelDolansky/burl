using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class StatusServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task GetStatusAsync_CountsChangesByGroup()
    {
        _repository.WriteFile("staged.txt", "1\n").WriteFile("both.txt", "1\n").WriteFile("unstaged.txt", "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile("staged.txt", "2\n").WriteFile("both.txt", "2\n").WriteFile("new.txt", "n\n");
        _repository.Git("add", "staged.txt", "both.txt", "new.txt");
        _repository.WriteFile("both.txt", "3\n").WriteFile("unstaged.txt", "2\n").WriteFile("untracked.txt", "u\n");

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var status = await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken);

        status.Changes.ShouldBe(new ChangeCounts(Staged: 3, Unstaged: 2, Untracked: 1, Conflicted: 0));
        status.Branch.Head.ShouldBe("main");
        status.Operation.ShouldBeNull();
    }

    [Fact]
    public async Task GetStatusAsync_ReportsAConflictingMerge()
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
        var status = await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken);

        status.Operation.ShouldBe(OperationInProgress.Merge);
        status.Changes.Conflicted.ShouldBe(1);
    }

    [Fact]
    public async Task GetStatusAsync_ReportsAStoppedRebase()
    {
        _repository.WriteFile("a.txt", "base\n");
        _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        _repository.Git("switch", "--quiet", "topic");
        _repository.TryGit("rebase", "--quiet", "main").ExitCode.ShouldNotBe(0);

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var status = await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken);

        status.Operation.ShouldBe(OperationInProgress.Rebase);
    }

    /// <summary>git prints <c>(null)</c> for the first one, which can also be the name of a branch.</summary>
    [Theory]
    [InlineData("refs/reviews/one", "refs/reviews/one")]
    [InlineData("refs/heads/(null)", "(null)")]
    public async Task GetStatusAsync_NamesAnyRefThatHeadPointsTo(string head, string name)
    {
        _repository.Git("symbolic-ref", "HEAD", head);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken)).Branch.Head.ShouldBe(name);
        var commit = _repository.WriteFile("a.txt", "a\n").Commit("Initial");

        var status = await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken);

        (status.Branch.Head, status.Branch.Commit).ShouldBe((name, commit));
    }

    [Fact]
    public async Task GetStatusAsync_BareRepositoryNamesTheBranch()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            GitCli.Expect(bare.FullName, null, "clone", "--quiet", "--bare", _repository.Path, "repo.git");
            await using var context = await Infrastructure.Repositories.OpenAsync(Path.Combine(bare.FullName, "repo.git"));

            var status = await StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken);

            status.Branch.Head.ShouldBe("main");
            status.Branch.Commit.ShouldBe(_repository.Git("rev-parse", "HEAD").Trim());
            status.Changes.ShouldBe(new ChangeCounts(0, 0, 0, 0));
            status.Entries.ShouldBeEmpty();
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(bare.FullName, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            bare.Delete(recursive: true);
        }
    }
}
