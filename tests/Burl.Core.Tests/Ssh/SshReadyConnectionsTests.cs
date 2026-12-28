using System.Collections.Concurrent;
using System.Diagnostics;
using Burl.Core.Processes;
using Burl.Core.Ssh;
using Burl.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Core.Tests.Ssh;

/// <summary>Connections of the stand-in for the OpenSSH client that wait for a command.</summary>
public sealed class SshReadyConnectionsTests : IAsyncDisposable
{
    private static readonly SshDestination Destination = new(null, "server.test", null);

    private readonly FakeTimeProvider _time = new();
    private readonly SshConnections _connections;
    private readonly ConcurrentQueue<Started> _started = new();

    public SshReadyConnectionsTests()
    {
        var options = Options.Create(FakeSsh.Options());
        _connections = new SshConnections(new SshProgram(options, new ExecutableLocator(new ProcessSystemEnvironment())), options, _time, NullLogger<SshConnections>.Instance);
    }

    public ValueTask DisposeAsync() => _connections.DisposeAsync();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TryRun_GivesTheCommandItsInputOutputErrorsAndExitCode()
    {
        await using var ready = Ready(count: 1);
        using var process = await RunAsync(ready, "cat; echo 'it'\\''s wrong' >&2; exit 3");

        await process.StandardInput.WriteAsync("first\nsecond");
        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync(Token);
        var errors = await process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);

        output.ShouldBe("first\nsecond");
        errors.ShouldBe("it's wrong\n");
        process.ExitCode.ShouldBe(3);
    }

    [Fact]
    public async Task TryRun_KeepsTheNumberOfWaitingConnections()
    {
        await using var ready = Ready(count: 3);

        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 3);
        using var process = await RunAsync(ready, "true");
        await WaitUntilAsync(() => _started.Count == 4);

        await process.WaitForExitAsync(Token);
        _started.Count.ShouldBe(4);
    }

    [Fact]
    public async Task TryRun_LeavesACommandOfSeveralLinesToAConnectionOfItsOwn()
    {
        await using var ready = Ready(count: 1);
        using var process = await RunAsync(ready, "true");
        await WaitUntilAsync(() => _started.Count == 2);

        ready.TryRun(Destination, "echo 'a\nb'").ShouldBeNull();
    }

    [Fact]
    public async Task TryRun_AsksAServerThatRefusedALoginAgainOnlyAfterAPause()
    {
        var denied = new SshDestination(null, "denied.example", null);
        await using var ready = Ready(count: 3);

        ready.TryRun(denied, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 1 && _started.All(started => started.HasEnded));
        ready.TryRun(denied, "true").ShouldBeNull();
        _started.Count.ShouldBe(1);

        await WaitUntilAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(31));
            ready.TryRun(denied, "true").ShouldBeNull();
            return _started.Count == 2;
        });
    }

    [Fact]
    public async Task TryRun_ReplacesAConnectionThatWasLostWhileItWaited()
    {
        await using var ready = Ready(count: 1, command: _ => "printf 'burl-ready\\n'");

        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.TryPeek(out var first) && first.HasEnded);

        await WaitUntilAsync(() =>
        {
            if (_started.Count == 1)
            {
                ready.TryRun(Destination, "true").ShouldBeNull();
            }

            return _started.Count == 2;
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("sleep 0.6; ")]
    public async Task WaitingConnections_EndAfterTheirLifetime(string login)
    {
        await using var ready = Ready(count: 2, command: wait => login + wait, lifetime: TimeSpan.FromMilliseconds(200), timeProvider: TimeProvider.System);

        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 2 && _started.All(started => started.HasEnded));

        _started.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Renew_ReplacesTheWaitingConnections()
    {
        await using var ready = Ready(count: 2);
        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 2);

        ready.Renew();

        await WaitUntilAsync(() => _started.All(started => started.HasEnded));
        ready.TryRun(Destination, "true").ShouldBeNull();
        using var process = await RunAsync(ready, "true");
        _started.Count.ShouldBeGreaterThan(2);
    }

    [Fact]
    public async Task Renew_EndsAConnectionThatIsReadyOnlyAfterwards()
    {
        await using var ready = Ready(count: 1, command: _ => "sleep 0.3; printf 'burl-ready\\n'; cat");
        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 1);

        ready.Renew();

        await WaitUntilAsync(() => _started.All(started => started.HasEnded));
        _started.Count.ShouldBe(1);
    }

    [Fact]
    public async Task DisposeAsync_EndsTheWaitingConnections()
    {
        await using var ready = Ready(count: 3);
        ready.TryRun(Destination, "true").ShouldBeNull();
        await WaitUntilAsync(() => _started.Count == 3);

        await ready.DisposeAsync();

        _started.ShouldAllBe(started => started.HasEnded);
        ready.TryRun(Destination, "true").ShouldBeNull();
        _started.Count.ShouldBe(3);
    }

    private SshReadyConnections Ready(int count, Func<string, string>? command = null, TimeSpan? lifetime = null, TimeProvider? timeProvider = null) =>
        new(
            (destination, wait) =>
            {
                var process = _connections.Start(destination, command?.Invoke(wait) ?? wait);
                _started.Enqueue(new Started(process.Id, process.StartTime));
                return process;
            },
            count,
            lifetime ?? TimeSpan.FromMinutes(10),
            timeProvider ?? _time);

    private static async Task<Process> RunAsync(SshReadyConnections ready, string command)
    {
        Process? process = null;
        await WaitUntilAsync(() => (process = ready.TryRun(Destination, command)) is not null);
        return process!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25, Token);
        }

        Assert.Fail("The condition was not met in time.");
    }

    private sealed record Started(int Id, DateTime At)
    {
        public bool HasEnded
        {
            get
            {
                try
                {
                    using var process = Process.GetProcessById(Id);
                    return process.HasExited || process.StartTime != At;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    return true;
                }
            }
        }
    }
}
