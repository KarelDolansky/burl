using System.Diagnostics;
using Burl.Core.Files;
using Shouldly;

namespace Burl.Core.Tests.Files;

public sealed class DriveLookTests : IDisposable
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private readonly ManualResetEventSlim _answers = new(initialState: false);
    private readonly DriveLook<int> _look;
    private int _started;

    public DriveLookTests() =>
        _look = new DriveLook<int>(
            "/drive/repo",
            () =>
            {
                var number = Interlocked.Increment(ref _started);
                _answers.Wait(Token);
                return number;
            },
            TimeProvider.System);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _answers.Set();
        _answers.Dispose();
    }

    [Fact]
    public async Task RunAsync_ADriveThatDoesNotAnswer_FailsAfterTheLimitAndThenAtOnceWithoutAnotherThread()
    {
        var exception = await Should.ThrowAsync<DriveNotRespondingException>(() => _look.RunAsync(Short, Token));
        exception.Message.ShouldContain("/drive/repo");
        var started = Stopwatch.GetTimestamp();

        for (var i = 0; i < 50; i++)
        {
            await Should.ThrowAsync<DriveNotRespondingException>(() => _look.RunAsync(Short, Token));
        }

        Stopwatch.GetElapsedTime(started).ShouldBeLessThan(Short * 25);
        _started.ShouldBe(1);
    }

    [Fact]
    public async Task RunAsync_OnceTheDriveAnswersAgain_LooksAnew()
    {
        await Should.ThrowAsync<DriveNotRespondingException>(() => _look.RunAsync(Short, Token));

        _answers.Set();

        (await _look.RunAsync(Long, Token)).ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task RunAsync_WhileALookIsRunning_SharesTheNextOne()
    {
        var first = _look.RunAsync(Long, Token);
        var later = Enumerable.Range(0, 20).Select(_ => _look.RunAsync(Long, Token)).ToList();

        _answers.Set();

        (await first).ShouldBe(1);
        (await Task.WhenAll(later)).ShouldAllBe(number => number == 2);
    }

    [Fact]
    public async Task RunAsync_Cancelled_StopsWaiting()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var waiting = _look.RunAsync(Long, cancellation.Token);

        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task RunAsync_AFailedLook_PassesTheFailureOnAndLooksAgain()
    {
        var fails = true;
        var look = new DriveLook<string>("/drive/repo", () => fails ? throw new InvalidDataException("damaged") : "fine", TimeProvider.System);

        (await Should.ThrowAsync<InvalidDataException>(() => look.RunAsync(Long, Token))).Message.ShouldBe("damaged");
        fails = false;

        (await look.RunAsync(Long, Token)).ShouldBe("fine");
    }
}
