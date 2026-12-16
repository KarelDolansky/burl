using Burl.Host.Frontend;
using Burl.Host.Hosting;
using Burl.Host.Shell;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Burl.Host.Tests.Shell;

public sealed class SmokeTestServiceTests : IDisposable
{
    private readonly FrontendReadySignal _signal = new();
    private readonly ExitCode _exitCode = new();
    private readonly FakeTimeProvider _time = new();
    private readonly IHostApplicationLifetime _lifetime = Substitute.For<IHostApplicationLifetime>();
    private readonly CancellationTokenSource _stopping = new();
    private readonly SmokeTestService _service;

    public SmokeTestServiceTests()
    {
        _service = new SmokeTestService(_signal, _exitCode, _time, _lifetime, NullLogger<SmokeTestService>.Instance);
    }

    public void Dispose()
    {
        _service.Dispose();
        _stopping.Dispose();
    }

    [Fact]
    public async Task Ready_signal_passes_and_stops_the_application()
    {
        var run = _service.RunAsync(_stopping.Token);

        _signal.SignalReady();
        await run;

        _exitCode.Value.ShouldBe(0);
        _lifetime.Received(1).StopApplication();
    }

    [Fact]
    public async Task Ready_signal_just_before_the_timeout_passes()
    {
        var run = _service.RunAsync(_stopping.Token);

        _time.Advance(SmokeTestService.Timeout - TimeSpan.FromMilliseconds(1));
        _signal.SignalReady();
        await run;

        _exitCode.Value.ShouldBe(0);
    }

    [Fact]
    public async Task No_ready_signal_within_the_timeout_fails_and_stops_the_application()
    {
        var run = _service.RunAsync(_stopping.Token);

        _time.Advance(SmokeTestService.Timeout);
        await run;

        _exitCode.Value.ShouldBe(1);
        _lifetime.Received(1).StopApplication();
    }

    [Fact]
    public async Task Stopping_before_the_ready_signal_fails()
    {
        var run = _service.RunAsync(_stopping.Token);

        await _stopping.CancelAsync();
        await run;

        _exitCode.Value.ShouldBe(1);
    }
}
