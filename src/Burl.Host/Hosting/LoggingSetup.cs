using System.Globalization;
using Serilog;
using Serilog.Settings.Configuration;

namespace Burl.Host.Hosting;

internal static class LoggingSetup
{
    /// <summary>
    /// Serilog to a rolling file in the state directory; levels and extra sinks from configuration.
    /// The logger is owned by the service provider (not the static <c>Log.Logger</c>), so disposing the app closes the file.
    /// </summary>
    public static IServiceCollection AddFileLogging(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSerilog(
            (provider, logger) => logger
            .ReadFrom.Configuration(configuration, new ConfigurationReaderOptions(typeof(ConsoleLoggerConfigurationExtensions).Assembly))
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(provider.GetRequiredService<AppPaths>().LogDirectory, "burl-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                formatProvider: CultureInfo.InvariantCulture),
            preserveStaticLogger: true);
}
