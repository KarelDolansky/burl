using Microsoft.Extensions.Options;

namespace Burl.Host.GitHub;

internal static class GitHubServiceRegistration
{
    public static IServiceCollection AddGitHub(this IServiceCollection services)
    {
        services.AddOptions<GitHubOptions>()
            .BindConfiguration(GitHubOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GitHubOptions>, GitHubOptionsValidator>();
        services.AddHttpClient(GitHubAuthClient.HttpClientName, (provider, http) =>
            GitHubAuthClient.Configure(http, provider.GetRequiredService<IOptions<GitHubOptions>>().Value.RequestTimeout));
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
