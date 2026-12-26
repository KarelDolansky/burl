using System.Diagnostics;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>Another program uses the index several times, and it is free in between.</summary>
public sealed class IndexLockTests : IDisposable
{
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(2);

    /// <summary>For writes that must not wait: longer than a slow computer needs for them.</summary>
    private static readonly TimeSpan LongQuietTime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NoWait = LongQuietTime * 0.75;
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _index;

    public IndexLockTests()
    {
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").Commit("First");
        _repository.WriteFile("a.txt", "changed\n").WriteFile("b.txt", "changed\n");
        _index = Path.Combine(_repository.GitDirectory, "index");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter CreateWriter(TimeSpan? limit = null, TimeSpan? quietTime = null) =>
        Writers.CreateTrusting(new GitOptions { IndexLockWait = limit ?? TimeSpan.FromMinutes(1), IndexQuietTime = quietTime ?? QuietTime });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWrite_WaitsUntilNobodyHasWrittenTheIndexForAWhile(bool isSave)
    {
        WrittenByAnotherProgram(DateTime.UtcNow - LongQuietTime + QuietTime);
        var writer = CreateWriter(quietTime: LongQuietTime);

        (await TimeOfAsync(() => WriteAsync(writer, isSave))).ShouldBeInRange(QuietTime * 0.5, NoWait);
        (await TimeOfAsync(() => WriteAsync(writer, isSave))).ShouldBeLessThan(NoWait);
    }

    [Fact]
    public async Task AWrite_DoesNotWaitForAnIndexThatIsOldOrThatThisApplicationHasWritten()
    {
        WrittenByAnotherProgram(DateTime.UtcNow - LongQuietTime);
        var writer = CreateWriter(quietTime: LongQuietTime);

        (await TimeOfAsync(() => StageAsync(writer, "a.txt"))).ShouldBeLessThan(NoWait);
        (await TimeOfAsync(() => StageAsync(writer, "b.txt"))).ShouldBeLessThan(NoWait);

        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt\nM  b.txt");
    }

    [Fact]
    public async Task AWrite_LooksAtTheRepositoryOnlyAfterTheWait()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        WrittenByAnotherProgram(DateTime.UtcNow);
        var writer = CreateWriter();

        var stash = StashWriteService.PushAsync(writer, context, "both", includeUntracked: true, evenIfFiltered: false, Token);
        await Task.Delay(QuietTime * 0.25, Token);
        _repository.WriteFile("new.txt", "new\n");
        await stash;

        _repository.Git("ls-tree", "--name-only", "stash@{0}^3").ShouldBe("new.txt");
    }

    [Fact]
    public async Task AWriteOfRefs_DoesNotWait()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        WrittenByAnotherProgram(DateTime.UtcNow);
        var writer = CreateWriter(quietTime: LongQuietTime);

        (await TimeOfAsync(async () =>
        {
            await BranchService.CreateAsync(writer, context, "topic", "refs/heads/main", switchTo: false, leftCommit: null, Token);
            await BranchService.RenameAsync(writer, context, "topic", "other", Token);
            await BranchService.DeleteAsync(writer, context, "other", unmergedCommit: null, Token);
        })).ShouldBeLessThan(NoWait);
    }

    [Fact]
    public async Task AWrite_WaitsOnlyOnceWhenTheClockOfTheDriveIsAhead()
    {
        WrittenByAnotherProgram(DateTime.UtcNow + TimeSpan.FromHours(1));

        (await TimeOfAsync(() => WriteAsync(CreateWriter(), isSave: true))).ShouldBeInRange(QuietTime * 0.9, QuietTime * 5);
    }

    [Fact]
    public async Task AWaitThatWasCancelled_IsNotDone()
    {
        WrittenByAnotherProgram(DateTime.UtcNow);
        var writer = CreateWriter();
        using var closed = new CancellationTokenSource(QuietTime * 0.25);

        await Should.ThrowAsync<OperationCanceledException>(() => SaveAsync(writer, closed.Token));

        (await TimeOfAsync(() => SaveAsync(writer, Token))).ShouldBeGreaterThan(QuietTime * 0.4);
    }

    [Fact]
    public async Task AWrite_StartsAfterTheLimitWhenTheIndexIsWrittenAllTheTime()
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var other = WriteAllTheTimeAsync(end.Token);

        var time = await TimeOfAsync(() => WriteAsync(CreateWriter(limit: QuietTime * 1.5), isSave: true));
        await end.CancelAsync();
        await other;

        time.ShouldBeInRange(QuietTime * 1.4, QuietTime * 6);

        async Task WriteAllTheTimeAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                WrittenByAnotherProgram(DateTime.UtcNow);
                await Task.Delay(50, CancellationToken.None);
            }
        }
    }

    private void WrittenByAnotherProgram(DateTime time) => File.SetLastWriteTimeUtc(_index, time);

    private static async Task<TimeSpan> TimeOfAsync(Func<Task> action)
    {
        var started = Stopwatch.GetTimestamp();
        await action();
        return Stopwatch.GetElapsedTime(started);
    }

    private Task WriteAsync(RepositoryWriter writer, bool isSave) => isSave ? SaveAsync(writer, Token) : StageAsync(writer, "a.txt");

    private async Task SaveAsync(RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await writer.RunOnFilesAsync(context, _ => Task.FromResult(true), cancellationToken);
    }

    private async Task StageAsync(RepositoryWriter writer, string path)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await StagingService.StageAsync(writer, context, [path], Token);
    }
}
