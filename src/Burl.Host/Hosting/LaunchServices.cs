using System.Collections.Concurrent;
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
    private readonly FoundDamagedFiles _damagedFiles = new();

    /// <param name="options">The parsed launch.</param>
    /// <param name="configuration">Used instead of the installation's configuration.</param>
    public LaunchServices(LaunchOptions options, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        Configuration = configuration ?? BurlConfiguration.Read();
        Paths = AppPaths.FromConfiguration(Configuration);
        Instance = new SingleInstance(Paths, options);
    }

    public IConfiguration Configuration { get; }

    public AppPaths Paths { get; }

    /// <summary>Holds the instance lock, if this process has it, until this object is disposed.</summary>
    public SingleInstance Instance { get; }

    /// <summary>The damaged files found so far. They are set aside when they are found, so nobody after this launch finds them again.</summary>
    public IReadOnlyCollection<DamagedFile> DamagedFiles => _damagedFiles.Files;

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
            .AddSingleton<IDamagedFiles>(_damagedFiles)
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

    private sealed class FoundDamagedFiles : IDamagedFiles
    {
        public ConcurrentQueue<DamagedFile> Files { get; } = new();

        public void Report(DamagedFile file) => Files.Enqueue(file);
    }
}
