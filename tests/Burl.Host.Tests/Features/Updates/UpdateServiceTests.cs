using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Features.Settings;
using Burl.Host.Features.Updates;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Burl.Host.Tests.Features.Updates;

public sealed class UpdateServiceTests : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly string _configDirectory = Directory.CreateTempSubdirectory("burl-update-tests-").FullName;
    private readonly FakeTimeProvider _time = new();
    private readonly AppNotifications _notifications = new();
    private readonly AppNotifications.Subscription _events;
    private readonly IHostApplicationLifetime _lifetime = Substitute.For<IHostApplicationLifetime>();
    private readonly SettingsStore _settings;
    private readonly WarningSignal _warning = new();
    private FakeAppUpdater _updater = new();
    private UpdateService? _service;

    public UpdateServiceTests()
    {
        _events = _notifications.Subscribe();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppPaths.StateDirectoryKey] = _configDirectory,
                [AppPaths.ConfigDirectoryKey] = _configDirectory,
            })
            .Build();
        _settings = new SettingsStore(AppPaths.FromConfiguration(configuration), new RecordedDamagedFiles(), new LaunchOptions(Browser: true, Port: null, SmokeTest: false), NullLogger<SettingsStore>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private UpdateService Service => _service ??= new UpdateService(
        _updater,
        _settings,
        _notifications,
        _lifetime,
        Microsoft.Extensions.Options.Options.Create(new UpdateOptions { CheckInterval = Interval }),
        _time,
        _warning.CreateLogger<UpdateService>());

    public async ValueTask DisposeAsync()
    {
        if (_service is not null)
        {
            await _service.StopAsync(CancellationToken.None);
            _service.Dispose();
        }

        _warning.Dispose();
        _events.Dispose();
        _settings.Dispose();
        Directory.Delete(_configDirectory, recursive: true);
    }

    [Fact]
    public async Task A_development_build_never_checks()
    {
        _updater = new FakeAppUpdater(isInstalled: false) { Available = "2.0.0" };

        await Service.StartAsync(Ct);
        var status = await Service.CheckAsync(Ct);

        status.ShouldBe(new UpdateStatus(Supported: false, CurrentVersion: null, AvailableVersion: null, UpdatePhase.Idle, DownloadProgress: null, Error: null));
        _updater.Checks.ShouldBe(0);
        Service.StartRestartToUpdate().ShouldBeFalse();
    }

    [Fact]
    public async Task Startup_check_finds_a_newer_release_and_announces_it()
    {
        _updater.Available = "1.1.0";

        await Service.StartAsync(Ct);
        var name = await _events.Names.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        name.ShouldBe(AppNotifications.UpdateChanged);
        await WaitForAsync(() => Service.Status is { Phase: UpdatePhase.Idle, AvailableVersion: not null });
        Service.Status.ShouldBe(new UpdateStatus(Supported: true, CurrentVersion: "1.0.0", AvailableVersion: "1.1.0", UpdatePhase.Idle, DownloadProgress: null, Error: null));
    }

    [Fact]
    public async Task Checks_again_after_each_interval()
    {
        await Service.StartAsync(Ct);
        await WaitForAsync(() => _updater.Checks == 1);

        _updater.Available = "1.1.0";
        _time.Advance(Interval);

        await WaitForAsync(() => Service.Status.AvailableVersion == "1.1.0");
        _updater.Checks.ShouldBe(2);
    }

    [Fact]
    public async Task Turned_off_checks_skip_the_schedule_but_not_a_manual_check()
    {
        var settings = await _settings.GetAsync(Ct);
        await _settings.SetPreferencesAsync(settings.Preferences with { CheckForUpdates = false }, Ct);
        _updater.Available = "1.1.0";

        await Service.StartAsync(Ct);
        _time.Advance(Interval);
        _updater.Checks.ShouldBe(0);

        (await Service.CheckAsync(Ct)).AvailableVersion.ShouldBe("1.1.0");
        _updater.Checks.ShouldBe(1);
    }

    [Fact]
    public async Task A_failed_check_reports_the_error_and_the_next_one_clears_it()
    {
        _updater = new FakeAppUpdater(isInstalled: true) { CheckFailure = new HttpRequestException("offline") };
        var settings = await _settings.GetAsync(Ct);
        await _settings.SetPreferencesAsync(settings.Preferences with { CheckForUpdates = false }, Ct);

        var failed = await Service.CheckAsync(Ct);
        _updater.CheckFailure = null;
        var passed = await Service.CheckAsync(Ct);

        failed.Error.ShouldBe("Checking for updates failed: offline");
        failed.Phase.ShouldBe(UpdatePhase.Idle);
        passed.Error.ShouldBeNull();
    }

    [Fact]
    public async Task A_cancelled_check_returns_to_idle()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _updater.CheckFailure = new OperationCanceledException(cancelled.Token);

        await Should.ThrowAsync<OperationCanceledException>(() => Service.CheckAsync(cancelled.Token));

        Service.Status.Phase.ShouldBe(UpdatePhase.Idle);
    }

    [Fact]
    public async Task A_timeout_of_a_scheduled_check_is_only_logged()
    {
        _updater.CheckFailure = new TaskCanceledException("The request timed out.");

        await Service.StartAsync(Ct);
        await _warning.Logged.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await WaitForAsync(() => Service.Status.Phase == UpdatePhase.Idle);

        Service.Status.Error.ShouldBeNull();
        _updater.CheckFailure = null;
        _updater.Available = "1.1.0";
        _time.Advance(Interval);
        await WaitForAsync(() => Service.Status.AvailableVersion == "1.1.0");
    }

    [Fact]
    public async Task A_check_without_an_answer_ends_and_the_next_one_can_start()
    {
        _updater.IsUnreachable = true;

        var check = Service.CheckAsync(Ct);
        Service.Status.Phase.ShouldBe(UpdatePhase.Checking);
        _time.Advance(new UpdateOptions().CheckTimeout);
        var failed = await check.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        failed.Error.ShouldBe("Checking for updates failed: No answer within 30 seconds.");
        failed.Phase.ShouldBe(UpdatePhase.Idle);
        _updater.IsUnreachable = false;
        _updater.Available = "1.1.0";
        (await Service.CheckAsync(Ct)).AvailableVersion.ShouldBe("1.1.0");
    }

    [Fact]
    public async Task A_manual_check_waits_for_the_scheduled_one_and_answers_for_itself()
    {
        _updater.IsUnreachable = true;
        await Service.StartAsync(Ct);
        await WaitForAsync(() => _updater.Checks == 1);
        _updater.IsUnreachable = false;
        _updater.Available = "1.1.0";

        var check = Service.CheckAsync(Ct);
        check.IsCompleted.ShouldBeFalse();
        _time.Advance(new UpdateOptions().CheckTimeout);

        (await check.WaitAsync(TimeSpan.FromSeconds(10), Ct)).AvailableVersion.ShouldBe("1.1.0");
        _updater.Checks.ShouldBe(2);
    }

    [Fact]
    public async Task Unreadable_settings_do_not_end_the_schedule()
    {
        var file = Path.Combine(_configDirectory, "settings.json");
        await File.WriteAllTextAsync(file, "{}", Ct);
        var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await using (hold)
        {
            await Service.StartAsync(Ct);
            await _warning.Logged.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        Service.ExecuteTask.ShouldNotBeNull().IsFaulted.ShouldBeFalse();
        _time.Advance(Interval);
        await WaitForAsync(() => _updater.Checks == 1);
    }

    [Fact]
    public async Task Restart_without_an_available_update_is_refused()
    {
        await Service.CheckAsync(Ct);

        Service.StartRestartToUpdate().ShouldBeFalse();
    }

    [Fact]
    public async Task Restart_downloads_then_stops_the_application_and_applies_as_the_last_step()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lifetime.When(l => l.StopApplication()).Do(_ => stopped.TrySetResult());
        _updater.Available = "1.1.0";
        await Service.CheckAsync(Ct);

        Service.StartRestartToUpdate().ShouldBeTrue();
        await _updater.DownloadStarted.Task.WaitAsync(Ct);
        _updater.Progress!(40);

        Service.Status.Phase.ShouldBe(UpdatePhase.Downloading);
        Service.Status.DownloadProgress.ShouldBe(40);
        Service.StartRestartToUpdate().ShouldBeFalse();
        (await Service.CheckAsync(Ct)).Phase.ShouldBe(UpdatePhase.Downloading);

        _updater.Download.SetResult();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Service.Status.Phase.ShouldBe(UpdatePhase.Restarting);
        _lifetime.Received(1).StopApplication();
        _updater.Applied.ShouldBeEmpty();

        Service.ApplyDownloaded().ShouldBeNull();

        _updater.Applied.ShouldBe(["1.1.0"]);
    }

    [Fact]
    public async Task Restart_ends_a_check_the_user_asked_for()
    {
        _updater.Available = "1.1.0";
        await Service.CheckAsync(Ct);
        _updater.IsUnreachable = true;
        var running = Service.CheckAsync(Ct);
        var waiting = Service.CheckAsync(Ct);

        Service.StartRestartToUpdate().ShouldBeTrue();
        Service.StartRestartToUpdate().ShouldBeFalse();

        (await running.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Phase.ShouldBe(UpdatePhase.Downloading);
        (await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Phase.ShouldBe(UpdatePhase.Downloading);
        await _updater.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _updater.Checks.ShouldBe(2);
        Service.Status.ShouldBe(new UpdateStatus(Supported: true, CurrentVersion: "1.0.0", AvailableVersion: "1.1.0", UpdatePhase.Downloading, DownloadProgress: 0, Error: null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.2.0")]
    public async Task Restart_installs_the_offered_release_whatever_a_running_check_finds(string? found)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lifetime.When(l => l.StopApplication()).Do(_ => stopped.TrySetResult());
        _updater.Available = "1.1.0";
        await Service.CheckAsync(Ct);
        _updater.Available = found;
        _updater.AfterCheck = () => Service.StartRestartToUpdate().ShouldBeTrue();

        (await Service.CheckAsync(Ct)).AvailableVersion.ShouldBe("1.1.0");
        await _updater.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _updater.Download.SetResult();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Service.Status.AvailableVersion.ShouldBe("1.1.0");
        Service.ApplyDownloaded().ShouldBeNull();
        _updater.Applied.ShouldBe(["1.1.0"]);
    }

    [Fact]
    public async Task A_check_that_fails_when_the_update_starts_does_not_fail_the_request()
    {
        _updater.Available = "1.1.0";
        await Service.CheckAsync(Ct);
        _updater.CheckFailure = new HttpRequestException("offline");
        _updater.AfterCheck = () => Service.StartRestartToUpdate().ShouldBeTrue();

        var status = await Service.CheckAsync(Ct);

        status.Phase.ShouldBe(UpdatePhase.Downloading);
        status.Error.ShouldBeNull();
    }

    [Fact]
    public async Task Checks_work_again_after_a_failed_update()
    {
        _updater.Available = "1.1.0";
        _updater.DownloadFailure = new IOException("disk full");
        await Service.CheckAsync(Ct);
        Service.StartRestartToUpdate().ShouldBeTrue();
        _updater.Download.SetResult();
        await WaitForAsync(() => Service.Status.Error is not null);
        _updater.Available = "1.2.0";

        (await Service.CheckAsync(Ct)).ShouldBe(new UpdateStatus(Supported: true, CurrentVersion: "1.0.0", AvailableVersion: "1.2.0", UpdatePhase.Idle, DownloadProgress: null, Error: null));
    }

    [Fact]
    public async Task Closing_without_a_restart_applies_nothing()
    {
        _updater.Available = "1.1.0";
        await Service.CheckAsync(Ct);

        Service.ApplyDownloaded().ShouldBeNull();

        _updater.Applied.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_updater_that_cannot_start_is_reported()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lifetime.When(l => l.StopApplication()).Do(_ => stopped.TrySetResult());
        _updater.Available = "1.1.0";
        _updater.ApplyFailure = new FileNotFoundException("no updater");
        await Service.CheckAsync(Ct);
        Service.StartRestartToUpdate().ShouldBeTrue();
        _updater.Download.SetResult();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Service.ApplyDownloaded().ShouldBe("no updater");
    }

    public static TheoryData<Exception, string> DownloadFailures => new()
    {
        { new IOException("disk full"), "Updating failed: disk full" },
        { new TaskCanceledException("The request timed out."), "Updating failed: The request timed out." },
    };

    [Theory]
    [MemberData(nameof(DownloadFailures))]
    public async Task A_failed_download_reports_the_error_and_allows_a_retry(Exception failure, string error)
    {
        _updater.Available = "1.1.0";
        _updater.DownloadFailure = failure;
        await Service.CheckAsync(Ct);

        Service.StartRestartToUpdate().ShouldBeTrue();
        await _updater.DownloadStarted.Task.WaitAsync(Ct);
        _updater.Download.SetResult();
        await WaitForAsync(() => Service.Status.Error is not null);

        Service.Status.ShouldBe(new UpdateStatus(Supported: true, CurrentVersion: "1.0.0", AvailableVersion: "1.1.0", UpdatePhase.Idle, DownloadProgress: null, Error: error));
        _updater.Applied.ShouldBeEmpty();
        _lifetime.DidNotReceive().StopApplication();
        await WaitForAsync(Service.StartRestartToUpdate);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
