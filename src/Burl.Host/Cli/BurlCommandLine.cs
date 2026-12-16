using System.CommandLine;
using System.Globalization;
using System.Net;

namespace Burl.Host.Cli;

/// <summary>Command-line definition. Parsing and validation only; the launch itself is delegated.</summary>
public static class BurlCommandLine
{
    public static RootCommand Create(Func<LaunchOptions, int> launch)
    {
        ArgumentNullException.ThrowIfNull(launch);

        var browser = new Option<bool>("--browser")
        {
            Description = "Open in the default browser instead of a window",
        };

        var port = new Option<int?>("--port")
        {
            Description = "Listen on a fixed port (default: a random free port)",
            HelpName = "n",
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    && value is > IPEndPoint.MinPort and <= IPEndPoint.MaxPort)
                {
                    return value;
                }

                result.AddError($"--port must be a number between 1 and {IPEndPoint.MaxPort}, got '{text}'.");
                return null;
            },
        };

        var smokeTest = new Option<bool>("--smoke-test")
        {
            Description = "Open the UI, wait for the frontend to report ready, then exit",
            Hidden = true,
        };

        // .NET build tooling (OpenAPI document generation via HostFactoryResolver) starts the entry point with
        // --applicationName=<assembly>; it then stops the app when the host is built. Accepted and ignored.
        var applicationName = new Option<string>("--applicationName")
        {
            Hidden = true,
        };

        var root = new RootCommand("Burl – fast Git repository viewer")
        {
            browser,
            port,
            smokeTest,
            applicationName,
        };

        root.SetAction(parseResult => launch(new LaunchOptions(
            Browser: parseResult.GetValue(browser),
            Port: parseResult.GetValue(port),
            SmokeTest: parseResult.GetValue(smokeTest))));

        return root;
    }
}
