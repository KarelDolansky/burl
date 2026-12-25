using Microsoft.Extensions.Options;

namespace Burl.Host.GitHub;

internal static class GitHubServiceRegistration
{
    /// <summary>
    /// Enough for the next click. A connection that is open when the computer sleeps is lost, and the next request on it
    /// would wait for the whole <see cref="GitHubOptions.RequestTimeout"/>.
    /// </summary>
    private static readonly TimeSpan ConnectionIdleTimeout = TimeSpan.FromSeconds(15);

    public static IServiceCollection AddGitHub(this IServiceCollection services)
    {
        services.AddOptions<GitHubOptions>()
            .BindConfiguration(GitHubOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GitHubOptions>, GitHubOptionsValidator>();
        services.AddHttpClient(GitHubAuthClient.HttpClientName, (provider, http) =>
                GitHubAuthClient.Configure(http, provider.GetRequiredService<IOptions<GitHubOptions>>().Value.RequestTimeout))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionIdleTimeout = ConnectionIdleTimeout });
        services.AddSingleton<GitHubAuthClient>();
        services.AddSingleton<IToolRunner, ToolRunner>();
        services.AddSingleton<IGitHubCliToken, GitHubCliToken>();
        services.AddSingleton(CreateTokenStore);
        services.AddSingleton<GitHubAccount>();
        services.AddSingleton<GitHubGraphQlClient>();
        services.AddSingleton<GitHubReader>();
        return services;
    }

    /// <summary>The Windows Credential Manager, the Secret Service on Linux, else memory for this run only.</summary>
    private static ITokenStore CreateTokenStore(IServiceProvider provider)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsTokenStore();
        }

        var tools = provider.GetRequiredService<IToolRunner>();
        return tools.IsAvailable(SecretToolTokenStore.Program) ? new SecretToolTokenStore(tools) : new MemoryTokenStore();
    }
}
