using Burl.Host.Frontend;
using Burl.Host.Hosting;

namespace Burl.Host.Shell;

/// <summary>
/// <c>--smoke-test</c>: succeeds when the frontend reports ready within <see cref="Timeout"/>, then stops the
/// application. A timeout or a window closed too early fails the launch (exit code 1).
/// </summary>
internal sealed partial class SmokeTestService(
    FrontendReadySignal signal,
    ExitCode exitCode,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<SmokeTestService> logger) : BackgroundService
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    /// <summary>The check itself; starts its timeout synchronously, before the first await.</summary>
    internal async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await signal.WaitAsync(Timeout, timeProvider, stoppingToken);
            LogPassed(logger);
        }
        catch (TimeoutException)
        {
            Fail($"the frontend did not report ready within {Timeout.TotalSeconds:0} s.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            Fail("the application stopped before the frontend reported ready.");
        }
        finally
        {
            lifetime.StopApplication();
        }
    }

    private void Fail(string reason)
    {
        exitCode.Fail();
        LogFailed(logger, reason);
        Console.Error.WriteLine($"burl: smoke test failed: {reason}");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Smoke test passed: the frontend reported ready")]
    private static partial void LogPassed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Smoke test failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, string reason);
}
