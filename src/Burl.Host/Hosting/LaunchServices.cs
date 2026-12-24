using Burl.Core.Storage;
using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Instance;

namespace Burl.Host.Hosting;

/// <summary>
/// What a launch needs before there is a server. A launch that a running Burl takes ends with it, so the server, which
/// takes longer to put together than such a launch takes in all, is not built for it.
/// </summary>
internal sealed class LaunchServices : IDisposable
{
    private readonly LaunchOptions _options;

    public LaunchServices(LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        Configuration = BurlConfiguration.Read();
        Paths = AppPaths.FromConfiguration(Configuration);
        Instance = new SingleInstance(Paths, options);
    }

    public IConfiguration Configuration { get; }

    public AppPaths Paths { get; }

    /// <summary>Holds the instance lock, if this process has it, until this object is disposed.</summary>
    public SingleInstance Instance { get; }

    /// <summary>The launch request; git checks it when the command line names revisions or files.</summary>
    /// <exception cref="LaunchValidationException">The command line names something git does not know, or the current directory is gone.</exception>
    public async Task<LaunchRequest> ResolveAsync(CancellationToken cancellationToken)
    {
        if (!_options.NeedsGit)
        {
            return LaunchRequest.For(_options);
        }

        var directory = LaunchRequest.DirectoryOf(_options);
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(Configuration)
            .AddSingleton(Paths)
            .AddSingleton(TimeProvider.System)
            .AddSingleton<AppNotifications>()
            .AddSingleton<IDamagedFiles, DamagedFiles>()
            .AddSingleton<LaunchRequestResolver>()
            .AddGit()
            .BuildServiceProvider();
        await using (services)
        {
            return await services.GetRequiredService<LaunchRequestResolver>().ResolveAsync(_options, directory, cancellationToken);
        }
    }

    /// <returns>Whether a running Burl took the launch; if not, this process is the running instance or works on its own.</returns>
    /// <exception cref="InstanceUnavailableException">Burl is running, but does not answer or refused the launch.</exception>
    public Task<bool> TryForwardAsync(LaunchRequest request, TimeSpan timeout, CancellationToken cancellationToken) =>
        new LaunchForwarder(Instance, InstanceEndpoint.For(Paths.InstanceDirectory)).TryForwardAsync(request, timeout, cancellationToken);

    public void Dispose() => Instance.Dispose();
}
