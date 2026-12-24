namespace Burl.Host.Hosting;

/// <summary>The installation's configuration: the settings files next to the program, then environment variables.</summary>
internal static class BurlConfiguration
{
    /// <summary><c>Development</c> or, when nothing says otherwise, <c>Production</c>.</summary>
    public static string EnvironmentName =>
        Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 } name ? name : Environments.Production;

    /// <summary>Reads the configuration once; later changes of the files take effect at the next start.</summary>
    public static IConfiguration Read() =>
        new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{EnvironmentName}.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
}
