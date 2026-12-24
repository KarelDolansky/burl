using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Processes;
using Burl.Core.Repositories;
using Burl.Core.SharedIndexes;
using Burl.Core.Ssh;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Trust;
using Burl.Core.Watching;
using Burl.Core.Writing;
using Burl.Host.Features.Remotes;
using Burl.Host.Features.Repositories;
using Microsoft.Extensions.Options;

namespace Burl.Host.Hosting;

internal static class GitServiceRegistration
{
    /// <summary>The git layer: runner, object cache, trust, repository registry, watchers, writer, content reading and buffer diffs.</summary>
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
        services.AddOptions<HistoryOptions>()
            .BindConfiguration(HistoryOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<SshOptions>()
            .BindConfiguration(SshOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<WatcherOptions>()
            .BindConfiguration(WatcherOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<DiscardBackupOptions>()
            .BindConfiguration("Burl:DiscardBackups")
            .Configure<AppPaths>((options, paths) => options.Directory = paths.DiscardBackupDirectory)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<BackgroundFetchOptions>()
            .BindConfiguration(BackgroundFetchOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<TrustStoreOptions>()
            .Configure<AppPaths>((options, paths) => options.FilePath = paths.TrustStoreFile)
            .ValidateDataAnnotations();

        services.AddSingleton<ISystemEnvironment, ProcessSystemEnvironment>();
        services.AddSingleton<ExecutableLocator>();
        services.AddSingleton<GitProgram>();
        services.AddSingleton<SshProgram>();
        services.AddSingleton<IGitRunner, LocalGitRunner>();
        services.AddSingleton<GitEnvironment>();
        services.AddSingleton<SshConnections>();
        services.AddSingleton<SshGitRunners>();
        services.AddSingleton<GitObjectCache>();
        services.AddSingleton<IRepositoryTrustStore, JsonRepositoryTrustStore>();
        services.AddSingleton<RepositoryTrust>();
        services.AddSingleton<RepositoryOpener>();
        services.AddSingleton<RepositoryRegistry>();
        services.AddSingleton<RepositoryWatchers>();
        services.AddSingleton<RepositoryWriter>();
        services.AddSingleton<RepositoryCreator>();
        services.AddSingleton<SharedIndexService>();
        services.AddSingleton<OperationProgressHub>();
        services.AddHostedService<BackgroundFetchService>();
        services.AddSingleton<DiscardBackupStore>();
        services.AddHostedService<DiscardBackupCleanup>();
        services.AddSingleton<FileContentReader>();
        services.AddSingleton<SessionTempDirectory>();
        services.AddSingleton<BufferDiffService>();
        services.AddSingleton<FilePairService>();
        services.AddSingleton<HistoryCache>();
        services.AddSingleton<IValidateOptions<ContentOptions>, ContentOptionsValidator>();
        return services;
    }
}
