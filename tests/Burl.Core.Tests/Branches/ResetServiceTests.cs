using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Branches;

public sealed class ResetServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _first;
    private readonly string _second;
    private readonly string _third;

    public ResetServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.WriteFile("local.txt", "local\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("a.txt", "b\n");
        _second = _repository.Commit("Second");
        _repository.WriteFile("c.txt", "c\n");
        _third = _repository.Commit("Third");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    [Theory]
    [InlineData(ResetMode.KeepStaged, "M  a.txt\nA  c.txt\n M local.txt")]
    [InlineData(ResetMode.KeepUnstaged, " M a.txt\n M local.txt\n?? c.txt")]
    [InlineData(ResetMode.Drop, " M local.txt")]
    public async Task ResetAsync_MovesTheBranchAndKeepsLocalChanges(ResetMode mode, string status)
    {
        _repository.WriteFile("local.txt", "edited\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await ResetService.ResetAsync(Writer, context, "main", _third, _first, mode, evenIfPublished: false, Token);

        _repository.Git("rev-parse", "refs/heads/main").ShouldBe(_first);
        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/main");
        GitCli.Expect(_repository.Path, null, "status", "--porcelain").TrimEnd().ShouldBe(status);
        File.ReadAllText(_repository.FullPath("local.txt")).ShouldBe("edited\n");
    }

    [Fact]
    public async Task ResetAsync_DropRefusesToLoseALocalChange()
    {
        _repository.WriteFile("a.txt", "edited\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _third, _first, ResetMode.Drop, evenIfPublished: false, Token));

        refused.Output.ShouldContain("a.txt");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_third);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("edited\n");
    }

    /// <summary>The index goes back to the commit, so the staged version would be nowhere.</summary>
    [Theory]
    [InlineData(ResetMode.KeepUnstaged, "local.txt", true)]
    [InlineData(ResetMode.KeepUnstaged, "new.txt", false)]
    [InlineData(ResetMode.Drop, "new.txt", true)]
    [InlineData(ResetMode.Drop, "local.txt", false)]
    public async Task ResetAsync_KeepsAStagedVersionThatTheFileDoesNotHaveAnyMore(ResetMode mode, string file, bool isChanged)
    {
        _repository.WriteFile(file, "staged\n").Git("add", file);
        _repository.DeleteFile(file);
        if (isChanged)
        {
            _repository.WriteFile(file, "later\n");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = _repository.Git("status", "--porcelain=v2");

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => ResetAsync(mode));

        refused.Paths.ShouldBe([file]);
        refused.Message.ShouldBe(
            $"Nothing was done: '{file}' changed after it was staged, and git would drop what is staged. It is in no commit. Commit, stash or unstage it first.");
        _repository.Git("status", "--porcelain=v2").ShouldBe(before);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_third);

        await ResetAsync(ResetMode.KeepStaged);
        _repository.Git("show", ":" + file).ShouldBe("staged");

        Task ResetAsync(ResetMode reset) => ResetService.ResetAsync(Writer, context, "main", _third, _second, reset, evenIfPublished: false, Token);
    }

    [Theory]
    [InlineData(ResetMode.KeepUnstaged)]
    [InlineData(ResetMode.Drop)]
    public async Task ResetAsync_LeavesStagedFilesThatDidNotChangeSince(ResetMode mode)
    {
        _repository.WriteFile("new.txt", "staged\n").Git("add", "new.txt");
        File.SetLastWriteTimeUtc(_repository.FullPath("new.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        _repository.Git("rm", "--quiet", "local.txt");
        _repository.WriteFile("a.txt", "edited\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await ResetService.ResetAsync(Writer, context, "main", _third, _second, mode, evenIfPublished: false, Token);

        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("staged\n");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("edited\n");
        File.Exists(_repository.FullPath("local.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task ResetAsync_DropIgnoresFilesOfWhichOnlyTheTimeChanged()
    {
        _repository.WriteFile("local.txt", "edited\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("a.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await ResetService.ResetAsync(Writer, context, "main", _third, _first, ResetMode.Drop, evenIfPublished: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        File.ReadAllText(_repository.FullPath("local.txt")).ShouldBe("edited\n");
    }

    [Fact]
    public async Task ResetAsync_AsksWhenACommitThatLeavesTheBranchIsPublished()
    {
        _repository.Git("update-ref", "refs/remotes/origin/main", _second);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<CommitPublishedException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _third, _first, ResetMode.Drop, evenIfPublished: false, Token))).RemoteBranch.ShouldBe("origin/main");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_third);

        await ResetService.ResetAsync(Writer, context, "main", _third, _second, ResetMode.Drop, evenIfPublished: false, Token);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_second);

        await ResetService.ResetAsync(Writer, context, "main", _second, _first, ResetMode.Drop, evenIfPublished: true, Token);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);

        await ResetService.ResetAsync(Writer, context, "main", _first, _third, ResetMode.Drop, evenIfPublished: false, Token);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_third);
    }

    [Fact]
    public async Task ResetAsync_RefusesAStaleHeadAnUnknownTargetAndAnOperationInProgress()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<HeadMovedException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _second, _first, ResetMode.KeepStaged, evenIfPublished: false, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _third, new string('1', 40), ResetMode.KeepStaged, evenIfPublished: false, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _third, "main~1", ResetMode.KeepStaged, evenIfPublished: false, Token));

        File.WriteAllText(Path.Combine(_repository.GitDirectory, "MERGE_HEAD"), _first + "\n");
        await Should.ThrowAsync<OperationInProgressException>(() =>
            ResetService.ResetAsync(Writer, context, "main", _third, _first, ResetMode.KeepStaged, evenIfPublished: false, Token));
        _repository.Git("rev-parse", "HEAD").ShouldBe(_third);
    }
}
