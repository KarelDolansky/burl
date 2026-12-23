using Burl.Core.Repositories;
using Burl.Core.SharedIndexes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.SharedIndexes;

public sealed class SharedIndexServiceTests : IDisposable
{
    private static readonly DateTime LongAgo = new(2024, 1, 15, 9, 0, 0, DateTimeKind.Utc);

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SharedIndexService _service = new();

    public SharedIndexServiceTests()
    {
        _repository.WriteFile("one.txt", "one\n").WriteFile("two.txt", "two\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo);
        File.SetLastWriteTimeUtc(_repository.FullPath("two.txt"), LongAgo);
        _repository.Commit("Initial");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => new(new RepositoryTrust(Runners.Create(), Substitute.For<IRepositoryTrustStore>()));

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task NeedsMinimalCheckAsync_IsFalseForAnIndexOfThisSystemsGit()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await IndexOriginReader.ReadAsync(_repository.GitDirectory, Token)).ShouldBe(OperatingSystem.IsWindows() ? IndexOrigin.Windows : IndexOrigin.Unix);
        (await _service.NeedsMinimalCheckAsync(context, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task NeedsMinimalCheckAsync_IsTrueOnceTheOtherSystemsGitWroteTheIndex()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        ForeignIndex.Write(_repository);

        var written = await _service.NeedsMinimalCheckAsync(context, Token);
        _repository.Git("update-index", "--really-refresh");
        var rewritten = await _service.NeedsMinimalCheckAsync(context, Token);

        (await IndexOriginReader.ReadAsync(_repository.GitDirectory, Token)).ShouldBe(OperatingSystem.IsWindows() ? IndexOrigin.Windows : IndexOrigin.Unix);
        written.ShouldBeTrue();
        rewritten.ShouldBeTrue();
    }

    [Theory]
    [InlineData("minimal")]
    [InlineData("default")]
    public async Task NeedsMinimalCheckAsync_IsFalseWhenTheRepositorySetsTheCheck(string value)
    {
        _repository.Git("config", "core.checkStat", value);
        ForeignIndex.Write(_repository);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await _service.NeedsMinimalCheckAsync(context, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task NeedsMinimalCheckAsync_IsFalseWithoutFilesInTheIndex()
    {
        using var empty = TestRepository.Create();
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);
        var missing = await _service.NeedsMinimalCheckAsync(context, Token);

        empty.WriteFile("a.txt", "a\n").Git("add", "a.txt");
        empty.Git("rm", "--quiet", "--cached", "a.txt");

        File.Exists(ForeignIndex.PathOf(empty)).ShouldBeTrue();
        missing.ShouldBeFalse();
        (await _service.NeedsMinimalCheckAsync(context, Token)).ShouldBeFalse();
    }

    [Fact]
    public async Task SetMinimalCheckAsync_SetsItInTheRepository()
    {
        ForeignIndex.Write(_repository);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await SharedIndexService.SetMinimalCheckAsync(Writer, context, Token);

        _repository.Git("config", "--local", "--get", "core.checkStat").ShouldBe("minimal");
        (await _service.NeedsMinimalCheckAsync(context, Token)).ShouldBeFalse();
        File.GetLastWriteTimeUtc(_repository.FullPath("one.txt")).ShouldBe(LongAgo);
    }

    [Fact]
    public async Task SetMinimalCheckAsync_KeepsAChangeThatOnlyTheOtherDataShows()
    {
        _repository.WriteFile("one.txt", "ONE\n");
        File.SetLastWriteTimeUtc(_repository.FullPath("one.txt"), LongAgo);
        ForeignIndex.Write(_repository);
        _repository.Git("-c", "core.checkStat=minimal", "status", "--porcelain").ShouldBeEmpty();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await SharedIndexService.SetMinimalCheckAsync(Writer, context, Token);

        (await StatusService.GetStatusAsync(context, Token)).Entries.ShouldHaveSingleItem().Path.ShouldBe("one.txt");
        (await File.ReadAllTextAsync(_repository.FullPath("one.txt"), Token)).ShouldBe("ONE\n");
        File.GetLastWriteTimeUtc(_repository.FullPath("two.txt")).ShouldBe(LongAgo);
    }

    [Fact]
    public async Task SetMinimalCheckAsync_ReportsALockedConfig()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await File.WriteAllTextAsync(Path.Combine(_repository.GitDirectory, "config.lock"), string.Empty, Token);

        await Should.ThrowAsync<RepositoryLockedException>(() => SharedIndexService.SetMinimalCheckAsync(Writer, context, Token));
    }

    [Fact]
    public async Task SetMinimalCheckAsync_IsRefusedInAnUntrustedRepositoryWithPrograms()
    {
        using var marker = new MarkerCommand();
        _repository.Git("config", "core.fsmonitor", marker.ShellCommand);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<WritesNotAllowedException>(() => SharedIndexService.SetMinimalCheckAsync(Writer, context, Token));

        marker.WasRun.ShouldBeFalse();
        _repository.TryGit("config", "--local", "--get", "core.checkStat").ExitCode.ShouldBe(1);
    }
}
