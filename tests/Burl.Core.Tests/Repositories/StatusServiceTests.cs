using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

public sealed class StatusServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task GetSummaryAsync_CountsChangesByGroup()
    {
        _repository.WriteFile("staged.txt", "1\n").WriteFile("both.txt", "1\n").WriteFile("unstaged.txt", "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile("staged.txt", "2\n").WriteFile("both.txt", "2\n").WriteFile("new.txt", "n\n");
        _repository.Git("add", "staged.txt", "both.txt", "new.txt");
        _repository.WriteFile("both.txt", "3\n").WriteFile("unstaged.txt", "2\n").WriteFile("untracked.txt", "u\n");

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var summary = await StatusService.GetSummaryAsync(context, TestContext.Current.CancellationToken);

        summary.Changes.ShouldBe(new ChangeCounts(Staged: 3, Unstaged: 2, Untracked: 1, Conflicted: 0));
        summary.Branch.Head.ShouldBe("main");
        summary.Operation.ShouldBeNull();
    }

    [Fact]
    public async Task GetSummaryAsync_ReportsAConflictingMerge()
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
        var summary = await StatusService.GetSummaryAsync(context, TestContext.Current.CancellationToken);

        summary.Operation.ShouldBe(OperationInProgress.Merge);
        summary.Changes.Conflicted.ShouldBe(1);
    }

    [Fact]
    public async Task GetSummaryAsync_ReportsAStoppedRebase()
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
        var summary = await StatusService.GetSummaryAsync(context, TestContext.Current.CancellationToken);

        summary.Operation.ShouldBe(OperationInProgress.Rebase);
    }

    [Fact]
    public async Task GetSummaryAsync_BareRepositoryNamesTheBranch()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var bare = Directory.CreateTempSubdirectory("burl-bare-");
        try
        {
            GitCli.Expect(bare.FullName, null, "clone", "--quiet", "--bare", _repository.Path, "repo.git");
            await using var context = await Infrastructure.Repositories.OpenAsync(Path.Combine(bare.FullName, "repo.git"));

            var summary = await StatusService.GetSummaryAsync(context, TestContext.Current.CancellationToken);

            summary.Branch.Head.ShouldBe("main");
            summary.Branch.Commit.ShouldBe(_repository.Git("rev-parse", "HEAD").Trim());
            summary.Changes.ShouldBe(new ChangeCounts(0, 0, 0, 0));
            await Should.ThrowAsync<ArgumentException>(() => StatusService.GetStatusAsync(context, TestContext.Current.CancellationToken));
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
