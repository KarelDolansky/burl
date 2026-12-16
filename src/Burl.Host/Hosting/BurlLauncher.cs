using Burl.Host.Cli;
using Burl.Host.Shell;

namespace Burl.Host.Hosting;

/// <summary>Runs one launch: starts the local server, shows the UI and waits until it closes.</summary>
internal static class BurlLauncher
{
    public static int Run(LaunchOptions options)
    {
        using var app = BurlApplication.Build(options);

        if (BuildTooling.IsOpenApiDocumentGeneration)
        {
            // The tool reads the document from the running host and then ends the process; no UI.
            app.Run();
            return 0;
        }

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
        app.Services.GetRequiredService<IAppShell>().Run(startUrl);

        app.StopAsync().GetAwaiter().GetResult();
        return app.Services.GetRequiredService<ExitCode>().Value;
    }
}
