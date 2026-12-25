using Burl.Core.Files;
using Shouldly;

namespace Burl.Core.Tests.Files;

public sealed class BlockingThreadsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ABlockedTask_KeepsNoOtherWaiting()
    {
        var threads = new BlockingThreads(TimeSpan.FromSeconds(30));
        using var end = new ManualResetEventSlim(initialState: false);
        var blocked = Enumerable.Range(0, 40).Select(_ => threads.RunAsync(() =>
        {
            end.Wait(Token);
            return Environment.CurrentManagedThreadId;
        })).ToList();

        (await threads.RunAsync(() => Thread.CurrentThread.IsThreadPoolThread).WaitAsync(TimeSpan.FromSeconds(30), Token)).ShouldBeFalse();

        end.Set();
        (await Task.WhenAll(blocked)).Distinct().Count().ShouldBe(40);
    }

    [Fact]
    public async Task AThread_WaitsForMoreWorkAndThenEnds()
    {
        var threads = new BlockingThreads(TimeSpan.FromSeconds(1));
        var used = new HashSet<Thread>();
        for (var i = 0; i < 20; i++)
        {
            used.Add(await threads.RunAsync(() => Thread.CurrentThread));
            await Task.Delay(5, Token);
        }

        used.Count.ShouldBeLessThan(20);
        used.ShouldAllBe(thread => thread.Join(TimeSpan.FromSeconds(30)));
        (await threads.RunAsync(() => 1)).ShouldBe(1);
    }
}
