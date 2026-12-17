using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Instance;
using Burl.Host.Shell;

namespace Burl.Host.Hosting;

/// <summary>
/// Runs one launch: forwards it when Burl is already running, otherwise starts the local server, shows the UI and
/// waits until it closes.
/// </summary>
internal static class BurlLauncher
{
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(10);

    public static int Run(LaunchOptions options)
    {
        using var app = BurlApplication.Build(options);

        if (BuildTooling.IsOpenApiDocumentGeneration)
        {
            // The tool reads the document from the running host and then ends the process; no UI.
            app.Run();
            return 0;
        }

        LaunchRequest request;
        try
        {
            request = app.Services.GetRequiredService<LaunchRequestResolver>()
                .ResolveAsync(options, Environment.CurrentDirectory, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
        catch (LaunchValidationException ex)
        {
            Console.Error.WriteLine($"burl: {ex.Message}");
            return 1;
        }

        if (app.Services.GetRequiredService<SingleInstance>().Claim() == InstanceRole.Secondary)
        {
            return Forward(app.Services.GetRequiredService<InstanceEndpoint>(), request);
        }

        app.Services.GetRequiredService<LaunchRequests>().Add(request);

        try
        {
            app.Start();
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"burl: cannot start the local server: {ex.Message}");
            return 1;
        }

        var startUrl = app.Services.GetRequiredService<StartUrlFactory>().Create();
        try
        {
            app.Services.GetRequiredService<IAppShell>().Run(startUrl);
        }
        catch (ShellUnavailableException ex)
        {
            Console.Error.WriteLine($"burl: cannot open the window. {ex.Message}");
            app.StopAsync().GetAwaiter().GetResult();
            return 1;
        }

        app.StopAsync().GetAwaiter().GetResult();
        return app.Services.GetRequiredService<ExitCode>().Value;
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
            Console.Error.WriteLine($"burl: {ex.Message}");
            return 1;
        }
    }
}
