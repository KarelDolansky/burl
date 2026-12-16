using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Host.Hosting;

internal static class GitServiceRegistration
{
    /// <summary>The git layer: runner, object cache, trust, repository registry and content reading.</summary>
    public static IServiceCollection AddGit(this IServiceCollection services)
    {
        services.AddOptions<GitOptions>()
            .BindConfiguration(GitOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<ContentOptions>()
            .BindConfiguration(ContentOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<TrustStoreOptions>()
            .Configure<AppPaths>((options, paths) => options.FilePath = paths.TrustStoreFile)
            .ValidateDataAnnotations();

        services.AddSingleton<IGitRunner, LocalGitRunner>();
        services.AddSingleton<GitEnvironment>();
        services.AddSingleton<GitObjectCache>();
        services.AddSingleton<IRepositoryTrustStore, JsonRepositoryTrustStore>();
        services.AddSingleton<RepositoryTrust>();
        services.AddSingleton<RepositoryOpener>();
        services.AddSingleton<RepositoryRegistry>();
        services.AddSingleton<FileContentReader>();
        services.AddSingleton<IValidateOptions<ContentOptions>, ContentOptionsValidator>();
        return services;
    }
}
