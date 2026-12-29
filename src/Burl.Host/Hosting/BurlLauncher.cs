using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using Burl.Core.GitSettings;
using Burl.Core.Writing;
using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Features.Updates;
using Burl.Host.Instance;
using Burl.Host.Security;
using Burl.Host.Shell;

namespace Burl.Host.Hosting;

/// <summary>
/// Runs one launch: forwards it when Burl is already running, otherwise starts the local server, shows the UI and
/// waits until it closes. On Windows, <c>burl.exe</c> in a terminal hands a window launch to <c>burlw.exe</c> and
/// returns, so the window owns no console. <c>burl difftool</c> opens its own window beside a running Burl and returns
/// when it is closed.
/// </summary>
internal static class BurlLauncher
{
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(10);

    /// <param name="options">The parsed launch.</param>
    /// <param name="arguments">The command line as given, for the hand-over to <c>burlw.exe</c>.</param>
    public static int Run(LaunchOptions options, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (BuildTooling.IsOpenApiDocumentGeneration)
        {
            // The tool reads the document from the running host and then ends the process; no UI.
            using var app = BurlApplication.Build(options);
            app.Run();
            return 0;
        }

        var handsOver = OperatingSystem.IsWindows() && !WindowExecutable.IsCurrentProcess && options is { Browser: false, SmokeTest: false };
        if (options.IsStandalone)
        {
            return handsOver ? HandOverToWindowExecutable(arguments, wait: options.Difftool is not null) : Show(options, launch: null, request: null);
        }

        using var launch = new LaunchServices(options);
        LaunchRequest? request = null;
        if (launch.Instance.Claim() == InstanceRole.Secondary || handsOver)
        {
            try
            {
                request = launch.ResolveAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (launch.TryForwardAsync(request, ForwardTimeout, CancellationToken.None).GetAwaiter().GetResult())
                {
                    ReportDamagedFiles(launch);
                    return 0;
                }
            }
            catch (Exception ex) when (ex is LaunchValidationException or InstanceUnavailableException)
            {
                ReportDamagedFiles(launch);
                LaunchErrors.Report(ex.Message);
                return 1;
            }
        }

        if (handsOver)
        {
            ReportDamagedFiles(launch);
            launch.Instance.Release();
            return HandOverToWindowExecutable(arguments, wait: false);
        }

        return Show(options, launch, request);
    }

    /// <summary>Names the damaged files this launch set aside, when no window of its own can show them.</summary>
    private static void ReportDamagedFiles(LaunchServices launch)
    {
        foreach (var file in launch.DamagedFiles)
        {
            var kept = file.KeptAs is null ? string.Empty : $" It was kept as {file.KeptAs}.";
            LaunchErrors.Report($"the file {file.Path} is damaged; going on with the defaults.{kept} {file.Reason}");
        }
    }

    /// <summary>Starts the local server, shows the UI and waits until it closes.</summary>
    /// <param name="options">The parsed launch.</param>
    /// <param name="launch">The launch so far; <see langword="null"/> when it takes no part in the single instance.</param>
    /// <param name="request">The launch request when it is known already.</param>
    private static int Show(LaunchOptions options, LaunchServices? launch, LaunchRequest? request)
    {
        if (OperatingSystem.IsLinux())
        {
            ControllingTerminal.GiveUp();
        }

        using var app = BurlApplication.Build(options, launch);
        if (options.Difftool is null)
        {
            try
            {
                request ??= app.Services.GetRequiredService<LaunchRequestResolver>()
                    .ResolveAsync(options, LaunchRequest.DirectoryOf(options), CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (LaunchValidationException ex)
            {
                LaunchErrors.Report(ex.Message);
                return 1;
            }

            app.Services.GetRequiredService<LaunchRequests>().Add(request);
        }

        try
        {
            app.Services.GetRequiredService<LoopbackListener>().Open();
        }
        catch (SocketException ex)
        {
            var port = options.Port is { } given ? $" on port {given}" : string.Empty;
            LaunchErrors.Report($"cannot start the local server{port}: {ex.Message}");
            return 1;
        }

        // The window needs its own time to appear, so the server starts beside it.
        var started = Task.Run(() => StartAsync(app));
        var startUrl = app.Services.GetRequiredService<StartUrlFactory>().Create();
        try
        {
            app.Services.GetRequiredService<IAppShell>().Run(startUrl);
        }
        catch (ShellUnavailableException ex)
        {
            LaunchErrors.Report($"cannot open the window. {ex.Message}");
            started.GetAwaiter().GetResult();
            StopAsync(app).GetAwaiter().GetResult();
            return 1;
        }

        started.GetAwaiter().GetResult();
        StopAsync(app).GetAwaiter().GetResult();
        return app.Services.GetRequiredService<ExitCode>().Value;
    }

    /// <summary>Starts the server; when it cannot start, the window closes.</summary>
    private static async Task StartAsync(WebApplication app)
    {
        try
        {
            await app.StartAsync();
        }
        catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // The window was closed, or Burl was interrupted, before the server had started.
        }
        catch
        {
            app.Lifetime.StopApplication();
            throw;
        }
    }

    /// <summary>
    /// Stops the server and waits for a write it left running, so that no repository stays half changed. An update the
    /// user asked for is applied after that.
    /// </summary>
    private static async Task StopAsync(WebApplication app)
    {
        await app.StopAsync();
        await app.Services.GetRequiredService<RepositoryWriter>().CompleteAsync();
        await app.Services.GetRequiredService<RepositoryCreator>().CompleteAsync();
        await app.Services.GetRequiredService<GitSettingsService>().CompleteAsync();
        if (app.Services.GetRequiredService<UpdateService>().ApplyDownloaded() is { } failure)
        {
            LaunchErrors.Report($"cannot apply the update: {failure}");
        }
    }

    /// <summary>
    /// Starts <c>burlw.exe</c> with the same command line and working directory; the instance lock must be free again.
    /// With <paramref name="wait"/>, returns its exit code once it has ended.
    /// </summary>
    private static int HandOverToWindowExecutable(IReadOnlyList<string> arguments, bool wait)
    {
        var startInfo = new ProcessStartInfo(WindowExecutable.PathNextToApp)
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var window = Process.Start(startInfo);
            if (!wait || window is null)
            {
                return 0;
            }

            window.WaitForExit();
            return window.ExitCode;
        }
        catch (Win32Exception ex)
        {
            LaunchErrors.Report($"cannot start {WindowExecutable.FileName}: {ex.Message}");
            return 1;
        }
    }
}
