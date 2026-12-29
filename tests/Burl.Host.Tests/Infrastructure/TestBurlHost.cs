using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Host.Instance;
using Burl.Host.Security;
using Burl.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Infrastructure;

/// <summary>The real composition root on an in-memory TestServer, with a fixed fake port and a temp state directory.</summary>
internal sealed class TestBurlHost : IAsyncDisposable
{
    public const int Port = 47123;

    private readonly WebApplication _app;
    private readonly string _stateDirectory;
    private readonly bool _deleteStateDirectory;

    private TestBurlHost(WebApplication app, string stateDirectory, bool deleteStateDirectory)
    {
        _app = app;
        _stateDirectory = stateDirectory;
        _deleteStateDirectory = deleteStateDirectory;
    }

    public IServiceProvider Services => _app.Services;

    public string Token => Services.GetRequiredService<SessionToken>().Value;

    public string CookieName => Services.GetRequiredService<SessionCookie>().Name;

    /// <param name="configuration">Extra configuration; a state directory given here is used instead of a new temp one.</param>
    /// <param name="deleteStateDirectory">Delete the temp state directory on dispose.</param>
    /// <param name="claimInstance">Claim the single-instance lock before starting, as a real launch does.</param>
    /// <param name="difftool">Starts the host as <c>burl difftool</c> does.</param>
    /// <param name="services">Replaces services after the real registrations.</param>
    public static async Task<TestBurlHost> StartAsync(
        IDictionary<string, string?>? configuration = null,
        bool deleteStateDirectory = true,
        bool claimInstance = false,
        Action<IServiceCollection>? services = null,
        DifftoolCommand? difftool = null)
    {
        var stateDirectory = configuration?.TryGetValue(AppPaths.StateDirectoryKey, out var given) == true && given is not null
            ? given
            : Directory.CreateTempSubdirectory("burl-host-tests-").FullName;
        var options = new LaunchOptions(Browser: true, Port: null, SmokeTest: false, Difftool: difftool);
        var app = BurlApplication.Build(options, configure: builder =>
        {
            builder.WebHost.UseTestServer();
            var settings = new Dictionary<string, string?>(configuration ?? new Dictionary<string, string?>())
            {
                [AppPaths.StateDirectoryKey] = stateDirectory,
            };
            settings.TryAdd(AppPaths.ConfigDirectoryKey, Path.Combine(stateDirectory, "config"));
            builder.Configuration.AddInMemoryCollection(settings);
            builder.Services.AddSingleton<ILocalEndpoint>(new FakeLocalEndpoint(Port));
            services?.Invoke(builder.Services);
        });

        app.Services.GetRequiredService<LaunchRequests>().Add(LaunchRequest.For(options));
        if (claimInstance)
        {
            app.Services.GetRequiredService<SingleInstance>().Claim();
        }

        var host = new TestBurlHost(app, stateDirectory, deleteStateDirectory);
        try
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            return host;
        }
        catch
        {
            await host.DeleteAsync();
            throw;
        }
    }

    /// <summary>A client whose requests carry the expected <c>Host</c> header and no credentials.</summary>
    public HttpClient CreateClient()
    {
        var client = _app.GetTestClient();
        client.BaseAddress = new Uri($"http://127.0.0.1:{Port}/");
        return client;
    }

    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(SessionAuthenticationHandler.HeaderName, Token);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync(CancellationToken.None);
        await DeleteAsync();
    }

    private async Task DeleteAsync()
    {
        await _app.DisposeAsync();
        if (_deleteStateDirectory)
        {
            TestDirectory.Delete(_stateDirectory);
        }
    }
}
