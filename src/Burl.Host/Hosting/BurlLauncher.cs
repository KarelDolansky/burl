using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using Burl.Core.Writing;
using Burl.Host.Cli;
using Burl.Host.Features.App;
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
        using var app = BurlApplication.Build(options);

        if (BuildTooling.IsOpenApiDocumentGeneration)
        {
            // The tool reads the document from the running host and then ends the process; no UI.
            app.Run();
            return 0;
        }

        LaunchRequest? request;
        try
        {
            request = options.Difftool is not null ? null : app.Services.GetRequiredService<LaunchRequestResolver>()
                .ResolveAsync(options, Environment.CurrentDirectory, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
        catch (LaunchValidationException ex)
        {
            LaunchErrors.Report(ex.Message);
            return 1;
        }

        if (app.Services.GetRequiredService<SingleInstance>().Claim() == InstanceRole.Secondary && request is not null)
        {
            return Forward(app.Services.GetRequiredService<InstanceEndpoint>(), request);
        }

        if (OperatingSystem.IsWindows() && !WindowExecutable.IsCurrentProcess && options is { Browser: false, SmokeTest: false })
        {
            ((IDisposable)app).Dispose();
            return HandOverToWindowExecutable(arguments, wait: options.Difftool is not null);
        }

        if (request is not null)
        {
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

    /// <summary>Stops the server and waits for a write it left running, so that no repository stays half changed.</summary>
    private static async Task StopAsync(WebApplication app)
    {
        await app.StopAsync();
        await app.Services.GetRequiredService<RepositoryWriter>().CompleteAsync();
        await app.Services.GetRequiredService<RepositoryCreator>().CompleteAsync();
    }

    /// <summary>Hands the launch to the running instance and returns at once, so the shell is free again.</summary>
    private static int Forward(InstanceEndpoint endpoint, LaunchRequest request)
    {
        try
        {
            InstanceClient.ForwardAsync(endpoint, request, ForwardTimeout, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            return 0;
        }
        catch (InstanceUnavailableException ex)
        {
            LaunchErrors.Report(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// Starts <c>burlw.exe</c> with the same command line and working directory; the instance lock is free again.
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
